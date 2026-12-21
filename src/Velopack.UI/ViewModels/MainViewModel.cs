// <copyright file="MainViewModel.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Windows;
using CrissCross;
using Microsoft.Win32;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.SourceGenerators;
using Velopack.UI.Helpers;

namespace Velopack.UI;

/// <summary>
/// MainViewModel.
/// </summary>
/// <seealso cref="CrissCross.RxObject" />
[SupportedOSPlatform("windows10.0.19041.0")]
public partial class MainViewModel : RxObject
{
    private readonly JsonSerializerOptions saveOptions;
    private BackgroundWorker? activeBackgroungWorker;
    private bool abortPackageFlag;
    [Reactive]
    private string? currentPackageCreationStage;
    [Reactive]
    private bool isBusy;
    [Reactive]
    private VelopackModel? model;
    private bool isSaved;
    private string? projectFileName;
    private int publishMode;
    private Process? exeProcess;
    private CancellationTokenSource? signingCancellation;
    private string? filePath;
    private IDisposable? dirtySubscription;
    private bool hasUnsavedNonTreeChanges;

    /// <summary>
    /// Initializes a new instance of the <see cref="MainViewModel"/> class.
    /// </summary>
    public MainViewModel()
    {
        this.saveOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver
            {
                Modifiers =
                {
                    static ti =>
                    {
                        if (ti.Type == typeof(VelopackModel))
                        {
                            var namesToRemove = new HashSet<string>
                            {
                                nameof(VelopackModel.IconSource),
                                nameof(VelopackModel.SplashSource),
                                nameof(VelopackModel.SelectSplashCmd),
                                nameof(VelopackModel.SelectedLink),
                                nameof(VelopackModel.UploadQueue),
                                nameof(VelopackModel.SelectedConnection),
                                nameof(VelopackModel.SelectedUploadItem),
                                nameof(VelopackModel.HasUnsavedTreeChanges),
                            };
                            foreach (var prop in new List<JsonPropertyInfo>(ti.Properties))
                            {
                                if (namesToRemove.Contains(prop.Name))
                                {
                                    ti.Properties.Remove(prop);
                                }
                            }
                        }
                        else if (ti.Type == typeof(ItemLink))
                        {
                            var namesToRemove = new HashSet<string>
                            {
                                nameof(ItemLink.FileIcon),
                                nameof(ItemLink.HasDummyChild),
                            };
                            foreach (var prop in new List<JsonPropertyInfo>(ti.Properties))
                            {
                                if (namesToRemove.Contains(prop.Name))
                                {
                                    ti.Properties.Remove(prop);
                                }
                            }
                        }
                        else if (ti.Type == typeof(WebConnectionBase))
                        {
                            ti.PolymorphismOptions = new JsonPolymorphismOptions
                            {
                                TypeDiscriminatorPropertyName = "$type",
                                DerivedTypes =
                                {
                                    new JsonDerivedType(typeof(GitHubReleasesConnection), "GitHubReleasesConnection"),
                                    new JsonDerivedType(typeof(AmazonS3Connection), "AmazonS3Connection"),
                                    new JsonDerivedType(typeof(FileSystemConnection), "FileSystemConnection"),
                                },
                            };
                        }
                    },
                },
            },
        };

        this.Model = new VelopackModel();
        this.SetupDirtyTracking();

        this.UserPreference = PathFolderHelper.LoadUserPreference();

        var startupProject = App.StartupProjectFilePath;
        var last = string.IsNullOrWhiteSpace(startupProject)
            ? (this.UserPreference.LastOpenedProject.Count == 0 ? null : this.UserPreference.LastOpenedProject[^1])
            : startupProject;

        if (!string.IsNullOrEmpty(last) && File.Exists(last))
        {
            this.OpenProject(last);
        }

        this.AbortPackageCreationCmd = ReactiveCommand.Create(this.AbortPackageCreation);
    }

    /// <summary>
    /// Gets a value indicating whether this instance has unsaved changes.
    /// </summary>
    /// <value>
    ///   <c>true</c> if this instance has unsaved changes; otherwise, <c>false</c>.
    /// </value>
    public bool HasUnsavedChanges => (this.Model?.HasUnsavedTreeChanges ?? false) || this.hasUnsavedNonTreeChanges || string.IsNullOrWhiteSpace(this.FilePath);

    /// <summary>
    /// Gets the abort package creation command.
    /// </summary>
    /// <value>The abort package creation command.</value>
    public ReactiveCommand<RxVoid, RxVoid> AbortPackageCreationCmd { get; }

    /// <summary>
    /// Gets or sets the file path.
    /// </summary>
    /// <value>The file path.</value>
    public string? FilePath
    {
        get => this.filePath;

        set
        {
            this.Model?.CurrentFilePath = value;

            this.RaiseAndSetIfChanged(ref this.filePath, value);
        }
    }

    /// <summary>
    /// Gets the user preference.
    /// </summary>
    public Preference UserPreference { get; }

    /// <summary>
    /// Gets the window title.
    /// </summary>
    /// <value>The window title.</value>
    public string WindowTitle => $"Velopack UI V{PathFolderHelper.GetProgramVersion()} - {this.projectFileName ?? "New Project*"}";

    /// <summary>
    /// Aborts the package creation.
    /// </summary>
    public void AbortPackageCreation()
    {
        this.activeBackgroungWorker?.CancelAsync();
        this.abortPackageFlag = this.activeBackgroungWorker != null;
        this.signingCancellation?.Cancel();
    }

    /// <summary>Signs a separate copy of a file using the project's SafeSign settings.</summary>
    [ReactiveCommand]
    private async Task SignSafeSignCopyAsync()
    {
        if (this.IsBusy || this.Model is not { } model)
        {
            return;
        }

        if (SimplySignSigning.GetValidationError(model) is { } validationError)
        {
            MessageBox.Show(validationError, "SafeSign settings", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var source = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a file to sign with SafeSign",
            CheckFileExists = true,
            Filter = "SafeSign files|*.exe;*.dll;*.sys;*.ocx;*.scr;*.cpl;*.efi;*.msi;*.msp;*.mst;*.cab;*.cat;*.appx;*.msix;*.appxbundle;*.msixbundle;*.navx;*.nupkg;*.snupkg;*.vsix;*.rpm;*.ps1;*.psm1;*.psd1;*.ps1xml;*.cdxml;*.psc1;*.vbs;*.vbe;*.js;*.wsf",
        };
        if (source.ShowDialog() != true)
        {
            return;
        }

        var extension = Path.GetExtension(source.FileName);
        var destination = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Save signed copy",
            DefaultExt = extension,
            FileName = Path.GetFileNameWithoutExtension(source.FileName) + ".signed" + extension,
        };
        if (destination.ShowDialog() != true)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        this.signingCancellation = cancellation;
        this.CurrentPackageCreationStage = "Signing with SafeSign";
        this.IsBusy = true;
        try
        {
            var certumAccessToken = await PrepareCertumSigningAsync(model, cancellation.Token);
            var settings = new ProcessStartInfo();
            SimplySignSigning.ConfigureEnvironment(settings, model, certumAccessToken: certumAccessToken);
            await SimplySignSigning.SignCopyAsync(source.FileName, destination.FileName, settings, cancellation.Token);
            MessageBox.Show($"Signed copy saved to {destination.FileName}", "SafeSign", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (OperationCanceledException)
        {
            this.CurrentPackageCreationStage = "Signing canceled";
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "SafeSign signing error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            this.signingCancellation = null;
            this.CurrentPackageCreationStage = string.Empty;
            this.IsBusy = false;
        }
    }

    /// <summary>
    /// Creates the new project.
    /// </summary>
    [ReactiveCommand]
    public void CreateNewProject()
    {
        var rslt = MessageBox.Show("Save current project?", "New Project", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

        if (rslt == MessageBoxResult.Cancel)
        {
            return;
        }

        if (rslt == MessageBoxResult.Yes)
        {
            this.Save();
            if (this.HasUnsavedChanges)
            {
                return;
            }
        }

        this.Model = new VelopackModel();
        this.FilePath = null;
        this.projectFileName = null;
        this.isSaved = false;
        this.SetupDirtyTracking();
        this.hasUnsavedNonTreeChanges = false;
        this.Model.HasUnsavedTreeChanges = false;
        this.RaisePropertyChanged(nameof(this.HasUnsavedChanges));
        this.RaisePropertyChanged(nameof(this.WindowTitle));
    }

    /// <summary>
    /// Opens the project.
    /// </summary>
    [ReactiveCommand]
    public void OpenProject()
    {
        try
        {
            var ofd = new OpenFileDialog
            {
                AddExtension = true,
                DefaultExt = PathFolderHelper.ProjectFileExtension,
                Filter = PathFolderHelper.FileDialogName,
                Multiselect = false,
            };

            var iniDir = PathFolderHelper.GetMyDirectory(MyDirectory.Project);
            if (!string.IsNullOrWhiteSpace(iniDir))
            {
                ofd.InitialDirectory = iniDir;
            }

            if (ofd.ShowDialog() != true || !File.Exists(ofd.FileName))
            {
                return;
            }

            if (this.HasUnsavedChanges)
            {
                var result = MessageBox.Show("Save current project?", "Open Project", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                if (result == MessageBoxResult.Cancel)
                {
                    return;
                }

                if (result == MessageBoxResult.Yes)
                {
                    this.Save();
                    if (this.HasUnsavedChanges)
                    {
                        return;
                    }
                }
            }

            this.OpenProject(ofd.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Loading File Error: {ex}", "Error", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.None);
        }
    }

    /// <summary>
    /// Opens the project.
    /// </summary>
    /// <param name="filepath">The filepath.</param>
    public void OpenProject(string filepath)
    {
        try
        {
            if (string.IsNullOrEmpty(filepath) || !File.Exists(filepath))
            {
                MessageBox.Show("This file doesn't exist : " + filepath, "Error", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.None);
                return;
            }

            var m = JsonSerializer.Deserialize<VelopackModel>(File.ReadAllText(filepath), this.saveOptions);

            if (m == null)
            {
                return;
            }

            // Resync connection instances and mirror saved FileSystemBasePath into the active FileSystemConnection
            m.ResyncAfterLoad();
            if (m.SelectedConnection is not FileSystemConnection)
            {
                var projectDir = Path.GetDirectoryName(filepath);
                if (!string.IsNullOrWhiteSpace(projectDir))
                {
                    m.SetOutputBasePath(projectDir);
                }
            }

            m.PackageFiles = VelopackModel.OrderFileList(m.PackageFiles);
            m.RefreshPackageVersion();
            this.Model = m;
            this.FilePath = filepath;
            this.projectFileName = Path.GetFileNameWithoutExtension(filepath);
            this.isSaved = true;
            this.SetupDirtyTracking();
            this.AddLastProject(filepath);
            this.RaisePropertyChanged(nameof(this.WindowTitle));

            // opened from disk -> clean dirty flags
            this.hasUnsavedNonTreeChanges = false;
            this.Model.HasUnsavedTreeChanges = false;
            this.RaisePropertyChanged(nameof(this.HasUnsavedChanges));
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Loading File Error: {ex}", "Error", MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.None);
        }
    }

    /// <summary>
    /// Publishes the package.
    /// </summary>
    public void PublishPackage()
    {
        try
        {
            if (this.IsBusy || this.Model is not { } model)
            {
                return;
            }

            model.RefreshPackageVersion();
            var validation = model.ValidateForPublish();
            if (!validation.IsValid)
            {
                MessageBox.Show(WebConnectionBase.GetError(validation).TrimEnd(), "Check publish settings", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            this.Save();

            // I proceed only if i created the project .velo file and directory I need existing
            // directory to create the packages.
            if (!this.isSaved)
            {
                return;
            }

            model.UploadQueue.Clear();
            this.IsBusy = true;

            this.activeBackgroungWorker = new BackgroundWorker() { WorkerReportsProgress = true, WorkerSupportsCancellation = true };

            this.activeBackgroungWorker.DoWork += this.ActiveBackgroungWorker_DoWork;
            this.activeBackgroungWorker.RunWorkerCompleted += this.PackageCreationCompleted;
            this.activeBackgroungWorker.ProgressChanged += this.ActiveBackgroungWorker_ProgressChanged;

            this.signingCancellation = new CancellationTokenSource();
            this.activeBackgroungWorker.RunWorkerAsync(this);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Error on publishing", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>
    /// 1) Check field validity
    /// 2) Create Nuget package
    /// 3) Squirrel relasify
    /// 4) Publish to amazon the updated file ( to get the update file , search the timedate &gt;
    ///    of building time ) /// - Possibly in async way..
    /// - Must be callable from command line, so i can optionally start this process from at the
    ///   end of visual studio release build.
    /// </summary>
    [ReactiveCommand]
    public void PublishPackageComplete()
    {
        this.publishMode = 0;
        this.PublishPackage();
    }

    /// <summary>
    /// Publishes the package only update.
    /// </summary>
    [ReactiveCommand]
    public void PublishPackageOnlyUpdate()
    {
        this.publishMode = 1;
        this.PublishPackage();
    }

    /// <summary>
    /// Saves this instance.
    /// </summary>
    [ReactiveCommand]
    public void Save()
    {
        if (this.Model == null)
        {
            return;
        }

        var fileSystemPath = this.Model.SelectedConnection is FileSystemConnection fsc && !string.IsNullOrWhiteSpace(fsc.FileSystemPath)
            ? fsc.FileSystemPath
            : null;

        if (string.IsNullOrWhiteSpace(this.FilePath))
        {
            if (!string.IsNullOrWhiteSpace(fileSystemPath))
            {
                this.FilePath = fileSystemPath;
            }
            else
            {
                this.SaveAs();
                return;
            }
        }

        if (this.FilePath.Contains(PathFolderHelper.ProjectFileExtension))
        {
            this.FilePath = Path.GetDirectoryName(this.FilePath);
        }

        var baseDir = !string.IsNullOrWhiteSpace(fileSystemPath) ? fileSystemPath : this.FilePath!;
        this.FilePath = baseDir;

        // Persist the single local output root so all upload targets reuse the same staging layout.
        this.Model.FileSystemBasePath = baseDir;

        // Build output directories
        this.Model.PackageFilesOutputPath = Path.Combine(baseDir, PathFolderHelper.PackageFilesDirectory);
        this.Model.VelopackOutputPath = Path.Combine(baseDir, PathFolderHelper.ReleasesDirectory);

        Directory.CreateDirectory(this.FilePath!);
        Directory.CreateDirectory(this.Model.PackageFilesOutputPath);
        Directory.CreateDirectory(this.Model.VelopackOutputPath);
        this.CleanLegacyReleaseArtifactsFromRoot(baseDir);

        var asProj = Path.Combine(this.FilePath!, $"{this.Model.AppId}{PathFolderHelper.ProjectFileExtension}");

        // Serialize with a resolver that ignores non-persistable/runtime properties
        File.WriteAllText(asProj, JsonSerializer.Serialize(this.Model, this.saveOptions));
        this.projectFileName = Path.GetFileNameWithoutExtension(asProj);
        Trace.WriteLine("FILE SAVED ! : " + this.FilePath);

        this.isSaved = true;

        // reset dirty flags
        this.hasUnsavedNonTreeChanges = false;
        this.Model.HasUnsavedTreeChanges = false;
        this.RaisePropertyChanged(nameof(this.HasUnsavedChanges));

        this.AddLastProject(asProj);
        this.RaisePropertyChanged(nameof(this.WindowTitle));
    }

    /// <summary>
    /// Saves as.
    /// </summary>
    [ReactiveCommand]
    public void SaveAs()
    {
        var previousFilePath = this.FilePath;

        try
        {
            var saveFileDialog = new System.Windows.Forms.FolderBrowserDialog
            {
                SelectedPath = PathFolderHelper.GetMyDirectory(MyDirectory.Project),
                ShowNewFolderButton = true,
            };

            if (saveFileDialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
            {
                return;
            }

            this.FilePath = saveFileDialog.SelectedPath;

            this.Save();
        }
        catch (Exception)
        {
            MessageBox.Show("Error on saving");

            this.FilePath = previousFilePath;
        }
    }

    /// <summary>
    /// Releases unmanaged and - optionally - managed resources.
    /// </summary>
    /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only
    /// unmanaged resources.</param>
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }

        this.activeBackgroungWorker?.Dispose();
        this.exeProcess?.Dispose();
        this.signingCancellation?.Dispose();
        this.dirtySubscription?.Dispose();
    }

    private void SetupDirtyTracking()
    {
        this.dirtySubscription?.Dispose();
        if (this.Model == null)
        {
            return;
        }

        var dirtyStreams = new IObservable<RxVoid>[]
        {
            this.Model.WhenAnyValue(static m => m.Title).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.Authors).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.Description).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.Version).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.AppId).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.MainExeName).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.IconFilepath).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SplashFilepath).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SelectedConnectionString).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.PackageFilesOutputPath).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.VelopackOutputPath).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.FileSystemBasePath).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.Channel).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.AdditionalChannels).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.Runtime).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.ReleaseNotesPath).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.DeltaMode).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.ExcludeRegex).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.NoPortable).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.NoInstaller).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.Frameworks).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SkipVeloAppCheck).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.Shortcuts).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SignParams).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SignTemplate).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.UseSimplySign).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SimplySignExecutablePath).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SimplySignEmail).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SafeSignProvider).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SafeSignTimestampUrl).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SafeSignHash).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SafeSignTimestampHash).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SafeSignDescription).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SafeSignDescriptionUrl).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SafeSignSkipPackageContents).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SignExclude).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.SignParallel).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.AzureTrustedSignFile).Select(static _ => RxVoid.Default),
            this.Model.WhenAnyValue(static m => m.GenerateMsi).Select(static _ => RxVoid.Default),
        };
        this.dirtySubscription = dirtyStreams.Merge()
            .Subscribe(_ => this.hasUnsavedNonTreeChanges = true);
    }

    private void ActiveBackgroungWorker_DoWork(object? sender, DoWorkEventArgs e)
    {
        try
        {
            this.activeBackgroungWorker?.ReportProgress(20, "VELOPACK PACKAGE CREATING");

            if (this.activeBackgroungWorker?.CancellationPending == true)
            {
                return;
            }

            if (this.Model?.PackageFilesOutputPath == null)
            {
                throw new InvalidOperationException("PackageFilesOutputPath is null");
            }

            // Recreate the staging directory from the original source paths every time.
            this.Model.ClearPackageFilesDirectory();

            // Copy all selected items preserving folder structure
            void CopyNode(ItemLink node, List<string> parents)
            {
                if (this.activeBackgroungWorker?.CancellationPending == true)
                {
                    return;
                }

                if (node.IsDirectory)
                {
                    var dirName = string.IsNullOrWhiteSpace(node.Filename) ? "Folder" : node.Filename;
                    var newParents = new List<string>(parents) { dirName };
                    foreach (var child in node.Children)
                    {
                        CopyNode(child, newParents);
                    }
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(node.SourceFilepath) || !File.Exists(node.SourceFilepath))
                    {
                        return;
                    }

                    var relDir = Path.Combine([.. parents]);
                    var targetDir = string.IsNullOrEmpty(relDir) ? this.Model!.PackageFilesOutputPath : Path.Combine(this.Model!.PackageFilesOutputPath, relDir);
                    Directory.CreateDirectory(targetDir);
                    var targetFile = Path.Combine(targetDir, node.Filename);
                    File.Copy(node.SourceFilepath, targetFile, true);
                }
            }

            this.activeBackgroungWorker?.ReportProgress(40, "COPYING CONTENT");
            foreach (var node in new List<ItemLink>(this.Model!.PackageFiles))
            {
                CopyNode(node, []);
            }

            this.activeBackgroungWorker?.ReportProgress(60, "VELOPACK RELEASIFY");
        }
        catch (Exception ex)
        {
            e.Result = ex;
        }
    }

    private void ActiveBackgroungWorker_ProgressChanged(object? sender, ProgressChangedEventArgs e)
    {
        // TODO : Update busy indicator information.
        if (e.UserState is not string message)
        {
            return;
        }

        this.CurrentPackageCreationStage = message;
    }

    private void AddLastProject(string filePath)
    {
        for (var index = this.UserPreference.LastOpenedProject.Count - 1; index >= 0; index--)
        {
            if (string.Equals(this.UserPreference.LastOpenedProject[index], filePath, StringComparison.CurrentCultureIgnoreCase))
            {
                this.UserPreference.LastOpenedProject.RemoveAt(index);
            }
        }

        this.UserPreference.LastOpenedProject.Add(filePath);

        PathFolderHelper.SavePreference(this.UserPreference);
    }

    /// <summary>
    /// Called on package created. Start the upload.
    /// </summary>
    /// <param name="sender">The sender.</param>
    /// <param name="e">The <see cref="RunWorkerCompletedEventArgs"/> instance containing the event data.</param>
    private async void PackageCreationCompleted(object? sender, RunWorkerCompletedEventArgs e)
    {
        var error = e.Error ?? (e.Cancelled ? null : e.Result as Exception);
        if (error == null && !e.Cancelled && !this.abortPackageFlag)
        {
            try
            {
                await this.VelopackPackAsync();
                Trace.WriteLine("CREATED VELOPACK PACKAGE to : " + this.Model?.VelopackOutputPath);
            }
            catch (OperationCanceledException)
            {
                this.abortPackageFlag = true;
            }
            catch (Exception packagingError)
            {
                error = packagingError;
            }
        }

        this.IsBusy = false;

        this.CurrentPackageCreationStage = string.Empty;

        this.activeBackgroungWorker?.Dispose();

        this.activeBackgroungWorker = null;
        this.signingCancellation?.Dispose();
        this.signingCancellation = null;

        if (this.abortPackageFlag)
        {
            this.Model?.UploadQueue?.Clear();

            this.abortPackageFlag = false;

            return;
        }

        if (error is Exception ex)
        {
            MessageBox.Show(ex.Message, "Package creation error", MessageBoxButton.OK, MessageBoxImage.Error);

            // TODO : Manage generated error
            return;
        }

        if (e.Cancelled)
        {
            return;
        }

        try
        {
            this.Model?.BeginUpdatedFiles(this.publishMode);
        }
        catch (Exception uploadError)
        {
            MessageBox.Show(uploadError.Message, "Unable to queue release files", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task VelopackPackAsync()
    {
        var model = this.Model ?? throw new InvalidOperationException("Model is null");
        var packDir = Path.GetFullPath(model.PackageFilesOutputPath!);
        var outDir = Path.GetFullPath(model.VelopackOutputPath!);
        var channels = model.GetReleaseChannels();
        var cancellationToken = this.signingCancellation?.Token ?? CancellationToken.None;
        if (model.SelectedConnection is GitHubReleasesConnection { UseGitHubCliAuthentication: true })
        {
            this.CurrentPackageCreationStage = "Checking GitHub CLI sign-in";
            await GitHubCliReleasePublisher.EnsureGitHubCliReadyAsync(cancellationToken);
        }

        await VelopackToolUpdater.Shared.EnsureReadyAsync().WaitAsync(cancellationToken);

        if (model.SelectedConnection is GitHubReleasesConnection github)
        {
            var githubWorkspace = Directory.CreateTempSubdirectory("velopack-github-");
            try
            {
                this.CurrentPackageCreationStage = "Downloading previous GitHub release";
                await GitHubReleaseBaseline.DownloadAsync(github, model.AppId!, model.Version!, channels, githubWorkspace.FullName, cancellationToken);
                await PackChannelsAsync(githubWorkspace.FullName);
                await GitHubReleaseArtifacts.PrepareAsync(githubWorkspace.FullName, channels, cancellationToken);

                // Preserve the project directory and any unrelated local artifacts. Only the current
                // build's files and indexes move out of the isolated GitHub workspace.
                foreach (var artifact in model.GetPublishArtifacts(githubWorkspace.FullName))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (File.Exists(artifact))
                    {
                        File.Copy(artifact, Path.Combine(outDir, Path.GetFileName(artifact)), overwrite: true);
                    }
                }
            }
            finally
            {
                githubWorkspace.Delete(recursive: true);
            }

            return;
        }

        // Velopack refuses to overwrite a release version. Build multiple channels in a copy so
        // a failure on a later channel leaves the current feeds intact and the batch retryable.
        if (channels.Count == 1 && !model.UseSimplySign)
        {
            await PackChannelsAsync(outDir);
            return;
        }

        var workspace = Path.Combine(Path.GetDirectoryName(outDir)!, $".velopack-{Guid.NewGuid():N}");
        var pending = Path.Combine(workspace, "pending");
        var backup = Path.Combine(workspace, "previous");
        Directory.CreateDirectory(workspace);
        try
        {
            await Task.Run(() => Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(outDir, pending), cancellationToken);
            await PackChannelsAsync(pending);
            cancellationToken.ThrowIfCancellationRequested();

            Directory.Move(outDir, backup);
            try
            {
                Directory.Move(pending, outDir);
            }
            catch
            {
                Directory.Move(backup, outDir);
                throw;
            }

            Directory.Delete(backup, recursive: true);
        }
        finally
        {
            // Preserve the backup if restoring the original directory failed.
            if (!Directory.Exists(backup))
            {
                Directory.Delete(workspace, recursive: true);
            }
        }

        async Task PackChannelsAsync(string outputDirectory)
        {
            var certumAccessToken = model.UseSimplySign ? await PrepareCertumSigningAsync(model, cancellationToken) : null;
            for (var index = 0; index < channels.Count; index++)
            {
                var channel = channels[index];
                this.CurrentPackageCreationStage = $"Packaging {channel} ({index + 1} of {channels.Count})";
                var startInfo = this.CreateVelopackPackStartInfo(packDir, outputDirectory, channel, certumAccessToken);
                if (index == 0 && model.UseSimplySign)
                {
                    await SimplySignSigning.SignAdditionalPayloadAsync(packDir, model, startInfo, cancellationToken);
                }

                await this.RunVelopackPackAsync(startInfo, channel, cancellationToken);
                if (model.UseSimplySign)
                {
                    this.CurrentPackageCreationStage = $"Verifying signatures for {channel}";
                    await Task.Run(() => SimplySignSigning.VerifyPackedPayloadAsync(packDir, outputDirectory, channel, model, cancellationToken), cancellationToken);
                }
            }
        }
    }

    private static Task<string?> PrepareCertumSigningAsync(VelopackModel model, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (string Account, string Code)? credentials = SimplySignSigning.NeedsCertumCode(model)
            ? CertumCodeDialog.Prompt(Application.Current?.MainWindow, SimplySignSigning.GetCertumAccount(model)) ?? throw new OperationCanceledException()
            : null;
        return SimplySignSigning.PrepareCertumAccessTokenAsync(model, credentials?.Code, cancellationToken, credentials?.Account);
    }

    private async Task RunVelopackPackAsync(ProcessStartInfo startInfo, string channel, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using (this.exeProcess = Process.Start(startInfo))
        {
            var stdoutTask = this.exeProcess!.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var stderrTask = this.exeProcess!.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await this.exeProcess.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (!this.exeProcess.HasExited)
                {
                    this.exeProcess.Kill(entireProcessTree: true);
                }

                await this.exeProcess.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);
            Trace.WriteLine(stdout);
            if (!string.IsNullOrWhiteSpace(stderr))
            {
                Trace.TraceError(stderr);
            }

            if (this.exeProcess!.ExitCode != 0)
            {
                throw new InvalidOperationException($"Packaging channel '{channel}' failed with exit code {this.exeProcess.ExitCode}.\n{stderr}\n{stdout}");
            }
        }
    }

    private void CleanLegacyReleaseArtifactsFromRoot(string baseDir)
    {
        if (this.Model == null || string.IsNullOrWhiteSpace(this.Model.AppId) || string.IsNullOrWhiteSpace(baseDir) || !Directory.Exists(baseDir))
        {
            return;
        }

        var patterns = new[]
        {
            "assets.*.json",
            "releases.*.json",
            "RELEASES",
            $"{this.Model.AppId}-*.nupkg",
            $"{this.Model.AppId}-*.zip",
            $"{this.Model.AppId}-*.exe",
            $"{this.Model.AppId}-*.msi",
        };

        foreach (var pattern in patterns)
        {
            foreach (var file in Directory.EnumerateFiles(baseDir, pattern, SearchOption.TopDirectoryOnly))
            {
                TryDeleteFile(file);
            }
        }

        static void TryDeleteFile(string file)
        {
            try
            {
                File.SetAttributes(file, FileAttributes.Normal);
                File.Delete(file);
            }
            catch
            {
                // Ignore cleanup failures; vpk will still write the correct Releases output.
            }
        }
    }

    private ProcessStartInfo CreateVelopackPackStartInfo(string packDir, string outDir, string channel, string? certumAccessToken)
    {
        if (this.Model == null)
        {
            throw new InvalidOperationException("Model is null");
        }

        var startInfo = new ProcessStartInfo
        {
            WindowStyle = ProcessWindowStyle.Hidden,
            FileName = "vpk",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        var args = startInfo.ArgumentList;
        args.Add("pack");

        AddOption(args, "--packId", this.Model.AppId);
        AddOption(args, "--packVersion", this.Model.Version);
        AddOption(args, "--packDir", packDir);
        AddOption(args, "--outputDir", outDir);
        AddOption(args, "--channel", channel);
        AddOption(args, "--runtime", this.Model.Runtime);
        AddOption(args, "--packAuthors", this.Model.Authors);
        AddOption(args, "--packTitle", this.Model.Title);
        AddOption(args, "--releaseNotes", this.Model.ReleaseNotesPath);
        AddOption(args, "--delta", this.Model.GetResolvedDeltaMode());

        if (File.Exists(this.Model.IconFilepath))
        {
            AddOption(args, "--icon", Path.GetFullPath(this.Model.IconFilepath));
        }

        var mainExe = this.Model.MainExeName;
        if (string.IsNullOrWhiteSpace(mainExe) && !string.IsNullOrWhiteSpace(this.Model.MainExePath))
        {
            mainExe = Path.GetFileName(this.Model.MainExePath);
        }

        AddOption(args, "--mainExe", mainExe);
        AddOption(args, "--exclude", this.Model.ExcludeRegex);
        AddFlag(args, "--noPortable", this.Model.NoPortable);
        AddFlag(args, "--noInst", this.Model.NoInstaller);
        AddOption(args, "--framework", this.Model.Frameworks);

        if (File.Exists(this.Model.SplashFilepath))
        {
            AddOption(args, "--splashImage", Path.GetFullPath(this.Model.SplashFilepath));
        }

        AddFlag(args, "--skipVeloAppCheck", this.Model.SkipVeloAppCheck);
        AddOption(args, "--signTemplate", this.Model.UseSimplySign ? SimplySignSigning.Configure(startInfo, this.Model, certumAccessToken) : this.Model.SignTemplate);
        AddOption(args, "--signExclude", this.Model.SignExclude);

        if (this.Model.UseSimplySign || this.Model.SignParallel != 10)
        {
            AddOption(args, "--signParallel", this.Model.UseSimplySign ? "1" : this.Model.SignParallel.ToString(CultureInfo.InvariantCulture));
        }

        AddOption(args, "--shortcuts", this.Model.Shortcuts);
        AddOption(args, "--signParams", this.Model.SignParams);
        AddOption(args, "--azureTrustedSignFile", this.Model.AzureTrustedSignFile);
        AddFlag(args, "--msi", this.Model.GenerateMsi);

        var traceArguments = new List<string>(args.Count);
        foreach (var argument in args)
        {
            traceArguments.Add(FormatArgumentForTrace(argument));
        }

        Trace.WriteLine("vpk " + string.Join(" ", traceArguments));
        return startInfo;

        static void AddFlag(ICollection<string> args, string option, bool enabled)
        {
            if (!enabled)
            {
                return;
            }

            args.Add(option);
        }

        static void AddOption(ICollection<string> args, string option, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            args.Add(option);
            args.Add(value);
        }

        static string FormatArgumentForTrace(string argument) =>
            argument.Contains(' ', StringComparison.Ordinal) ? '"' + argument + '"' : argument;
    }
}

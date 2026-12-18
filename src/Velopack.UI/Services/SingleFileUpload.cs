// <copyright file="SingleFileUpload.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Versioning;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;
using Amazon.S3.Util;
using CrissCross;
using Octokit;
using ReactiveUI;
using ReactiveUI.SourceGenerators;
using Velopack.UI.Models;

namespace Velopack.UI;

/// <summary>
/// Used in Upload queue list.
/// </summary>
[DataContract]
[SupportedOSPlatform("windows10.0.19041.0")]
public partial class SingleFileUpload : RxObject
{
    /// <summary>
    /// Cache resolved GitHub release IDs to prevent duplicate release creation across assets.
    /// </summary>
    private static readonly SemaphoreSlim ReleaseLock = new(1, 1);
    private static readonly ConcurrentDictionary<string, long> ReleaseIdCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ShownUploadErrors = new(StringComparer.Ordinal);
    private static readonly object ShownUploadErrorsLock = new();

    private FileUploadStatus uploadStatus;
    private TransferUtility? fileTransferUtility;

    /// <summary>
    /// Occurs when [on upload completed].
    /// </summary>
    public event EventHandler<UploadCompleteEventArgs>? OnUploadCompleted;

    /// <summary>
    /// Gets the connection.
    /// </summary>
    /// <value>The connection.</value>
    public WebConnectionBase? Connection { get; internal set; }

    /// <summary>
    /// Gets the absolute target path where the file will be placed (if applicable).
    /// </summary>
    public string? DestinationPath
    {
        get
        {
            if (this.Connection is FileSystemConnection)
            {
                // Files are already in the Releases folder produced by vpk; FullPath is the destination
                return this.FullPath;
            }

            if (this.Connection is AmazonS3Connection s3 && !string.IsNullOrWhiteSpace(s3.BucketName) && !string.IsNullOrWhiteSpace(this.FullPath))
            {
                return $"s3://{s3.BucketName}/{Path.GetFileName(this.FullPath)}";
            }

            if (this.Connection is not GitHubReleasesConnection gh || string.IsNullOrWhiteSpace(gh.Owner) || string.IsNullOrWhiteSpace(gh.Repository) || string.IsNullOrWhiteSpace(gh.TagName) || string.IsNullOrWhiteSpace(this.FullPath))
            {
                return null;
            }

            return $"github://{gh.Owner}/{gh.Repository}/releases/{gh.TagName}/{Path.GetFileName(this.FullPath)}";
        }
    }

    /// <summary>
    /// Gets or sets the name of the connection.
    /// </summary>
    /// <value>The name of the connection.</value>
    [DataMember]
    [Reactive]
    public partial string? ConnectionName { get; set; }

    /// <summary>
    /// Gets or sets the filename.
    /// </summary>
    /// <value>The filename.</value>
    [DataMember]
    [Reactive]
    public partial string? Filename { get; set; }

    /// <summary>
    /// Gets or sets the size of the file.
    /// </summary>
    /// <value>The size of the file.</value>
    [DataMember]
    [Reactive]
    public partial string? FileSize { get; set; }

    /// <summary>
    /// Gets the formatted status.
    /// </summary>
    /// <value>The formatted status.</value>
    public string FormattedStatus => this.UploadStatus.ToString();

    /// <summary>
    /// Gets the full path.
    /// </summary>
    /// <value>The full path.</value>
    public string? FullPath { get; internal set; }

    /// <summary>
    /// Gets or sets the progress percentage.
    /// </summary>
    /// <value>The progress percentage.</value>
    [DataMember]
    [Reactive]
    public partial double ProgressPercentage { get; set; }

    /// <summary>
    /// Gets or sets the upload status.
    /// </summary>
    /// <value>The upload status.</value>
    public FileUploadStatus UploadStatus
    {
        get => this.uploadStatus;

        set
        {
            this.RaiseAndSetIfChanged(ref this.uploadStatus, value);
            this.RaisePropertyChanged(nameof(this.FormattedStatus));
        }
    }

    /// <summary>Allows upload error notifications to be shown for a new upload batch.</summary>
    internal static void ResetErrorNotifications()
    {
        lock (ShownUploadErrorsLock)
        {
            ShownUploadErrors.Clear();
        }
    }

    /// <summary>Uploads the selected file through its configured connection.</summary>
    /// <returns>A task that completes when the upload finishes.</returns>
    internal async Task StartUploadAsync()
    {
        if (this.Connection is AmazonS3Connection amazonCon)
        {
            if (!CheckInternetConnection.IsConnectedToInternet())
            {
                throw new InvalidOperationException("Internet Connection not available");
            }

            this.UploadStatus = FileUploadStatus.InProgress;

            var amazonClient = new AmazonS3Client(amazonCon.AccessKey, amazonCon.SecretAccessKey, amazonCon.GetRegion());

            this.fileTransferUtility = new TransferUtility(amazonClient);

            if (!await AmazonS3Util.DoesS3BucketExistV2Async(amazonClient, amazonCon.BucketName))
            {
                await CreateABucketAsync(amazonClient, amazonCon.BucketName);
            }

            var uploadRequest =
                new TransferUtilityUploadRequest
                {
                    BucketName = amazonCon.BucketName,
                    FilePath = this.FullPath,
                    CannedACL = S3CannedACL.PublicRead,
                    Key = Path.GetFileName(this.FullPath),
                };

            uploadRequest.UploadProgressEvent += this.UploadRequest_UploadPartProgressEvent;

            await this.fileTransferUtility.UploadAsync(uploadRequest);

            Trace.WriteLine("Start Upload : " + this.FullPath);
        }
        else if (this.Connection is FileSystemConnection)
        {
            // For File System destination, vpk already wrote artifacts to the Releases folder.
            // No copy is required; mark as completed so the queue reflects final state.
            this.UploadStatus = FileUploadStatus.InProgress;
            this.UploadRequest_UploadPartProgressEvent(this, new UploadProgressArgs(100, 100, 100));
        }
        else if (this.Connection is GitHubReleasesConnection ghCon)
        {
            try
            {
                if (!CheckInternetConnection.IsConnectedToInternet())
                {
                    throw new InvalidOperationException("Internet Connection not available");
                }

                if (string.IsNullOrWhiteSpace(ghCon.Token) || string.IsNullOrWhiteSpace(ghCon.Owner) || string.IsNullOrWhiteSpace(ghCon.Repository) || string.IsNullOrWhiteSpace(ghCon.TagName) || string.IsNullOrWhiteSpace(this.FullPath))
                {
                    throw new InvalidOperationException("Missing GitHub configuration");
                }

                this.UploadStatus = FileUploadStatus.InProgress;
                System.Windows.Application.Current.Dispatcher.Invoke(() => this.ProgressPercentage = 5); // coarse update

                var client = new GitHubClient(new ProductHeaderValue("Velopack.UI"))
                {
                    Credentials = new Credentials(ghCon.Token),
                };

                var owner = ghCon.Owner!.Trim();
                var repo = ghCon.Repository!.Trim();
                var tag = ghCon.TagName!.Trim();
                var cacheKey = $"{owner}/{repo}@{tag}";

                // Resolve or create release ID only once per (owner,repo,tag)
                long releaseId;
                await ReleaseLock.WaitAsync();
                try
                {
                    if (!ReleaseIdCache.TryGetValue(cacheKey, out releaseId))
                    {
                        // Fetch repo for default branch
                        var repoInfo = await client.Repository.Get(owner, repo);
                        var defaultBranch = string.IsNullOrWhiteSpace(repoInfo.DefaultBranch) ? "main" : repoInfo.DefaultBranch;

                        // Find or create the release by tag, then re-fetch by ID to ensure upload URL is usable
                        try
                        {
                            var byTag = await client.Repository.Release.Get(owner, repo, tag);
                            releaseId = byTag.Id;
                        }
                        catch (Octokit.NotFoundException)
                        {
                            try
                            {
                                var newRelease = new NewRelease(tag)
                                {
                                    Name = string.IsNullOrWhiteSpace(ghCon.ReleaseName) ? tag : ghCon.ReleaseName,
                                    Prerelease = ghCon.Prerelease,
                                    Draft = ghCon.Draft,
                                    TargetCommitish = defaultBranch,
                                };
                                var created = await client.Repository.Release.Create(owner, repo, newRelease);
                                releaseId = created.Id;
                            }
                            catch (ApiValidationException)
                            {
                                // Create lightweight tag at default branch head, then create release
                                var head = await client.Git.Reference.Get(owner, repo, $"heads/{defaultBranch}");
                                var newRef = new NewReference($"refs/tags/{tag}", head.Object.Sha);
                                try
                                {
                                    await client.Git.Reference.Create(owner, repo, newRef);
                                }
                                catch
                                {
                                }

                                var created = await client.Repository.Release.Create(owner, repo, new NewRelease(tag)
                                {
                                    Name = string.IsNullOrWhiteSpace(ghCon.ReleaseName) ? tag : ghCon.ReleaseName,
                                    Prerelease = ghCon.Prerelease,
                                    Draft = ghCon.Draft,
                                    TargetCommitish = defaultBranch,
                                });
                                releaseId = created.Id;
                            }
                        }

                        ReleaseIdCache.TryAdd(cacheKey, releaseId);
                    }
                }
                finally
                {
                    ReleaseLock.Release();
                }

                // Work against the resolved release
                var release = await client.Repository.Release.Get(owner, repo, releaseId);

                System.Windows.Application.Current.Dispatcher.Invoke(() => this.ProgressPercentage = 25);

                var fileName = Path.GetFileName(this.FullPath);

                // Ensure we have up-to-date assets, delete existing if name matches
                try
                {
                    var assets = await client.Repository.Release.GetAllAssets(owner, repo, release.Id);
                    ReleaseAsset? existing = null;
                    foreach (var asset in assets)
                    {
                        if (string.Equals(asset.Name, fileName, StringComparison.OrdinalIgnoreCase))
                        {
                            existing = asset;
                            break;
                        }
                    }
                    if (existing != null)
                    {
                        try
                        {
                            await client.Repository.Release.DeleteAsset(owner, repo, existing.Id);
                        }
                        catch
                        {
                        }
                    }
                }
                catch
                { /* ignore */
                }

                // Upload asset with one retry on NotFound or ApiValidationException
                async Task UploadOnceAsync()
                {
                    await using var fs = File.OpenRead(this.FullPath);
                    var upload = new ReleaseAssetUpload
                    {
                        FileName = fileName,
                        ContentType = "application/octet-stream",
                        RawData = fs,
                    };
                    _ = await client.Repository.Release.UploadAsset(release, upload);
                }

                try
                {
                    await UploadOnceAsync();
                }
                catch (Octokit.NotFoundException)
                {
                    await Task.Delay(1000);
                    release = await client.Repository.Release.Get(owner, repo, release.Id);
                    await UploadOnceAsync();
                }
                catch (ApiValidationException)
                {
                    await Task.Delay(1000);
                    release = await client.Repository.Release.Get(owner, repo, release.Id);
                    await UploadOnceAsync();
                }

                System.Windows.Application.Current.Dispatcher.Invoke(() => this.RequesteUploadComplete(new UploadCompleteEventArgs(this)));
            }
            catch (Exception ex)
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() => this.UploadStatus = FileUploadStatus.Failed);
                var message = ex is AuthorizationException || ex.Message.Contains("Bad credentials", StringComparison.OrdinalIgnoreCase)
                    ? "Authentication failed: Bad credentials. Please verify your GitHub token."
                    : $"GitHub upload failed: {ex.Message}";

                ShowUploadErrorOnce(message);
            }
        }
    }

    /// <summary>
    /// Releases unmanaged and - optionally - managed resources.
    /// </summary>
    /// <param name="disposing"><c>true</c> to release both managed and unmanaged resources; <c>false</c> to release only
    /// unmanaged resources.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            this.fileTransferUtility?.Dispose();
        }

        base.Dispose(disposing);
    }

    private static async Task CreateABucketAsync(AmazonS3Client client, string? bucketName)
    {
        var putRequest1 = new PutBucketRequest
        {
            BucketName = bucketName,
            UseClientRegion = true,
        };
        _ = await client.PutBucketAsync(putRequest1);

        Trace.WriteLine("Creating a bucket " + bucketName);
    }

    private static void ShowUploadErrorOnce(string message)
    {
        lock (ShownUploadErrorsLock)
        {
            if (!ShownUploadErrors.Add(message))
            {
                return;
            }
        }

        System.Windows.Application.Current.Dispatcher.Invoke(() =>
            System.Windows.MessageBox.Show(message));
    }

    private void RequesteUploadComplete(UploadCompleteEventArgs uploadEvent)
    {
        this.UploadStatus = FileUploadStatus.Completed;
        this.ProgressPercentage = 100;

        this.OnUploadCompleted?.Invoke(null, uploadEvent);
    }

    private void UploadRequest_UploadPartProgressEvent(object? sender, UploadProgressArgs e)
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() => this.ProgressPercentage = e.PercentDone);

        if (e.PercentDone != 100)
        {
            return;
        }

        if (System.Windows.Application.Current.Dispatcher.CheckAccess())
        {
            this.RequesteUploadComplete(new UploadCompleteEventArgs(this));
        }
        else
        {
            System.Windows.Application.Current.Dispatcher.BeginInvoke(
              DispatcherPriority.Background,
              new Action(() => this.RequesteUploadComplete(new UploadCompleteEventArgs(this))));
        }
    }
}

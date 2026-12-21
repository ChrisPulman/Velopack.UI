// <copyright file="VelopackModelTests.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.IO;
using System.Collections.ObjectModel;

namespace Velopack.UI.Tests;

/// <summary>Verifies local package staging and legacy project settings.</summary>
public sealed class VelopackModelTests
{
    /// <summary>Verifies package and destination failures are reported together with their field names.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task ValidateForPublish_InvalidPackageAndGitHubConnection_ReportsBothFields()
    {
        var model = CreateValidPublishModel();
        model.AppId = string.Empty;
        model.SelectedConnection = new GitHubReleasesConnection { Repository = "application", TagName = "v1" };

        var result = model.ValidateForPublish();

        await Assert.That(result.IsValid).IsFalse();
        await Assert.That(result.Errors.Exists(static error => error.PropertyName == nameof(VelopackModel.AppId) && !string.IsNullOrWhiteSpace(error.ErrorMessage))).IsTrue();
        await Assert.That(result.Errors.Exists(static error => error.PropertyName == nameof(GitHubReleasesConnection.Owner) && !string.IsNullOrWhiteSpace(error.ErrorMessage))).IsTrue();
    }

    /// <summary>Verifies a valid GitHub CLI connection does not require a stored token.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task ValidateForPublish_ValidGitHubCliConnection_Succeeds()
    {
        var model = CreateValidPublishModel();
        model.SelectedConnection = new GitHubReleasesConnection { Owner = "owner", Repository = "application", TagName = "v1" };

        await Assert.That(model.ValidateForPublish().IsValid).IsTrue();
    }

    /// <summary>Verifies a missing selected destination cannot pass preflight.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task ValidateForPublish_MissingConnection_ReportsSelection()
    {
        var model = CreateValidPublishModel();
        model.SelectedConnection = null;

        var result = model.ValidateForPublish();

        await Assert.That(result.IsValid).IsFalse();
        await Assert.That(result.Errors.Exists(static error => error.PropertyName == nameof(VelopackModel.SelectedConnection) && !string.IsNullOrWhiteSpace(error.ErrorMessage))).IsTrue();
    }

    /// <summary>Verifies preflight accepts an omitted Certum code for the publish-time prompt and rejects malformed codes.</summary>
    /// <returns>A task representing the asynchronous test.</returns>
    [Test]
    public async Task ValidateForPublish_CertumCode_AllowsPromptButRejectsMalformedCode()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var executable = Path.Combine(directory.FullName, "safesign.exe");
            await File.WriteAllTextAsync(executable, string.Empty);
            var model = CreateValidPublishModel();
            model.UseSimplySign = true;
            model.SimplySignExecutablePath = executable;
            model.SimplySignEmail = "test@example.com";
            model.SimplySignToken = null;

            await Assert.That(model.ValidateForPublish().IsValid).IsTrue();

            model.SimplySignToken = "12345";
            var result = model.ValidateForPublish();
            await Assert.That(result.IsValid).IsFalse();
            await Assert.That(result.Errors.Exists(static error => error.ErrorMessage == "The SimplySign authenticator code must contain exactly six digits.")).IsTrue();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static VelopackModel CreateValidPublishModel()
    {
        var model = new VelopackModel
        {
            AppId = "Sample",
            Title = "Sample",
            Description = "Sample application",
            Authors = "Example",
            Version = "1.0.0",
            SelectedConnection = new FileSystemConnection { FileSystemPath = Path.GetTempPath() },
        };
        model.PackageFiles.Add(new ItemLink { Filename = "sample.exe" });
        return model;
    }

    /// <summary>Verifies existing projects still build the default channel.</summary>
    /// <returns>A task that completes after the assertion.</returns>
    [Test]
    public async Task GetReleaseChannels_ProjectWithoutAdditionalChannels_UsesWindowsDefault()
    {
        var model = new VelopackModel { Channel = null };

        await Assert.That(string.Join(',', model.GetReleaseChannels())).IsEqualTo("win");
    }

    /// <summary>Verifies selected feeds are distinct and keep their build order.</summary>
    /// <returns>A task that completes after the assertion.</returns>
    [Test]
    public async Task GetReleaseChannels_DuplicateAndCustomChannels_UseVelopackNames()
    {
        var model = new VelopackModel
        {
            Channel = " win-x64 ",
            AdditionalChannels = ["WIN-X64", " Beta ", " ", "win-x64-preview", "BETA"],
        };

        await Assert.That(string.Join(',', model.GetReleaseChannels())).IsEqualTo("win-x64,beta,win-x64-preview");
    }

    /// <summary>Verifies a publish uses the selected channels' manifests and files.</summary>
    /// <returns>A task that completes after the assertions.</returns>
    [Test]
    public async Task GetPublishArtifacts_PreviousUnselectedChannel_QueuesOnlySelectedChannels()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var model = new VelopackModel { Channel = "win", AdditionalChannels = ["beta"] };
            foreach (var channel in new[] { "win", "beta", "preview" })
            {
                var assets = """
                    [{"RelativeFileName":"Sample-CHANNEL-Setup.exe"},{"RelativeFileName":"Sample-CHANNEL-full.nupkg"}]
                    """.Replace("CHANNEL", channel, StringComparison.Ordinal);
                await File.WriteAllTextAsync(Path.Combine(directory.FullName, $"assets.{channel}.json"), assets);
                await File.WriteAllTextAsync(Path.Combine(directory.FullName, $"releases.{channel}.json"), """{"Assets":[]}""");
            }

            var files = model.GetPublishArtifacts(directory.FullName).ConvertAll(static file => Path.GetFileName(file));
            await Assert.That(files).Contains("Sample-win-Setup.exe");
            await Assert.That(files).Contains("Sample-beta-full.nupkg");
            await Assert.That(files).Contains("releases.beta.json");
            await Assert.That(files.Exists(static file => file.Contains("preview", StringComparison.Ordinal))).IsFalse();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Verifies directories sort first and equal names retain their original order.</summary>
    /// <returns>A task that completes after the assertions.</returns>
    [Test]
    public async Task OrderFileList_PreservesStableOrder()
    {
        var first = new ItemLink { Filename = "same.txt" };
        var second = new ItemLink { Filename = "same.txt" };
        var folder = new ItemLink { Filename = "folder", IsDirectory = true };
        var result = VelopackModel.OrderFileList(new ObservableCollection<ItemLink> { first, folder, second });

        await Assert.That(ReferenceEquals(result[0], folder)).IsTrue();
        await Assert.That(ReferenceEquals(result[1], first)).IsTrue();
        await Assert.That(ReferenceEquals(result[2], second)).IsTrue();
    }

    /// <summary>Verifies rebuilding staging preserves release artifacts required for subsequent delta builds.</summary>
    /// <returns>A task that completes after the assertions.</returns>
    [Test]
    public async Task ClearPackageFilesDirectory_RemovesStagingAndPreservesReleases()
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var model = new VelopackModel();
            model.SetOutputBasePath(directory);
            var staging = Path.Combine(directory, "PackageFiles");
            var releases = Path.Combine(directory, "Releases");
            Directory.CreateDirectory(Path.Combine(staging, "nested"));
            Directory.CreateDirectory(releases);
            await File.WriteAllTextAsync(Path.Combine(staging, "nested", "stale.dll"), "old build");
            var release = Path.Combine(releases, "Sample-1.0.0-full.nupkg");
            await File.WriteAllTextAsync(release, "previous release");

            model.ClearPackageFilesDirectory();

            await Assert.That(model.PackageFilesOutputPath).IsEqualTo(staging);
            await Assert.That(model.VelopackOutputPath).IsEqualTo(releases);
            await Assert.That(Directory.Exists(staging)).IsTrue();
            using var stagedEntries = Directory.EnumerateFileSystemEntries(staging).GetEnumerator();
            await Assert.That(stagedEntries.MoveNext()).IsFalse();
            await Assert.That(await File.ReadAllTextAsync(release)).IsEqualTo("previous release");
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    /// <summary>Verifies old projects disabling delta generation retain that choice when loaded.</summary>
    /// <param name="savedMode">The stored delta mode.</param>
    /// <param name="expectedMode">The restored effective mode.</param>
    /// <returns>A task that completes after the assertion.</returns>
    [Test]
    [Arguments(null, "None")]
    [Arguments("BestSpeed", "None")]
    [Arguments("BestSize", "BestSize")]
    public async Task ResyncAfterLoad_LegacyDeltaSettings_PreservesEffectiveMode(string? savedMode, string expectedMode)
    {
        var model = new VelopackModel
        {
            GenerateDeltaPackages = false,
            DeltaMode = savedMode,
        };

        model.ResyncAfterLoad();

        await Assert.That(model.GetResolvedDeltaMode()).IsEqualTo(expectedMode);
    }
}

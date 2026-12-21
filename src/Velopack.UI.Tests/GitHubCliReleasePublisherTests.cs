// <copyright file="GitHubCliReleasePublisherTests.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.IO;

namespace Velopack.UI.Tests;

/// <summary>
/// Verifies application behavior and input validation.
/// </summary>
public sealed class GitHubCliReleasePublisherTests
{
    /// <summary>Checks the active account and distinguishes authentication errors from a missing sign-in.</summary>
    /// <param name="status">The JSON response from GitHub CLI.</param>
    /// <param name="expected">The state Velopack UI should report.</param>
    /// <returns>A task that completes after the assertion.</returns>
    [Test]
    [Arguments("""{"hosts":{"github.com":[{"active":false,"state":"error"},{"active":true,"state":"success"}]}}""", "SignedIn")]
    [Arguments("""{"hosts":{}}""", "SignInRequired")]
    [Arguments("""{"hosts":{"github.com":[{"active":true,"state":"refresh_expired"}]}}""", "SignInRequired")]
    [Arguments("""{"hosts":{"github.com":[{"active":true,"state":"error","error":"HTTP 401: Bad credentials"}]}}""", "SignInRequired")]
    [Arguments("""{"hosts":{"github.com":[{"active":true,"state":"timeout"}]}}""", "CheckFailed")]
    [Arguments("unexpected output", "CheckFailed")]
    public async Task ReadAuthenticationState_UsesTheActiveGitHubAccount(string status, string expected)
    {
        await Assert.That(GitHubCliReleasePublisher.ReadAuthenticationState(status).ToString()).IsEqualTo(expected);
    }

    /// <summary>Verifies the prior full package stays off the new GitHub release's feed.</summary>
    /// <returns>A task that completes after the assertions.</returns>
    [Test]
    public async Task PrepareRelease_WithRemoteBaseline_OnlyIndexesNewFullAndDelta()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var feed = Path.Combine(directory.FullName, "releases.win.json");
            var legacy = Path.Combine(directory.FullName, "RELEASES");
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "assets.win.json"), """
                [{"RelativeFileName":"app-2.0.1-full.nupkg"},{"RelativeFileName":"app-2.0.1-delta.nupkg"},{"RelativeFileName":"app-win-Setup.exe"}]
                """);
            await File.WriteAllTextAsync(feed, """
                {"Assets":[{"Type":"Full","FileName":"app-1.1.1-full.nupkg"},{"Type":"Full","FileName":"app-2.0.1-full.nupkg"},{"Type":"Delta","FileName":"app-2.0.1-delta.nupkg"}]}
                """);
            await File.WriteAllLinesAsync(legacy, ["hash app-1.1.1-full.nupkg 100", "hash app-2.0.1-full.nupkg 110", "hash app-2.0.1-delta.nupkg 10"]);

            await GitHubReleaseArtifacts.PrepareAsync(directory.FullName, ["win"], CancellationToken.None);

            var json = await File.ReadAllTextAsync(feed);
            await Assert.That(json).DoesNotContain("app-1.1.1-full.nupkg");
            await Assert.That(json).Contains("app-2.0.1-full.nupkg");
            await Assert.That(json).Contains("app-2.0.1-delta.nupkg");
            await Assert.That(await File.ReadAllTextAsync(legacy)).DoesNotContain("app-1.1.1-full.nupkg");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Verifies an empty upload is rejected before invoking GitHub CLI.
    /// </summary>
    /// <returns>A task that completes after the assertions.</returns>
    [Test]
    public async Task PublishAsync_NoAssets_RejectsBeforeStartingGitHubCli()
    {
        var connection = new GitHubReleasesConnection();

        var exception = await Assert.That(() => GitHubCliReleasePublisher.PublishAsync(connection, []))
            .Throws<InvalidOperationException>();

        await Assert.That(exception?.Message).IsEqualTo("No release files were found to upload.");
    }

    /// <summary>
    /// Verifies incomplete release identity is rejected before invoking GitHub CLI.
    /// </summary>
    /// <param name="owner">The repository owner.</param>
    /// <param name="repository">The repository name.</param>
    /// <param name="tag">The release tag.</param>
    /// <param name="expected">The expected error message.</param>
    /// <returns>A task that completes after the assertions.</returns>
    [Test]
    [Arguments(null, "repository", "v1", "GitHub owner is required.")]
    [Arguments("owner", " ", "v1", "GitHub repository is required.")]
    [Arguments("owner", "repository", "", "GitHub release tag is required.")]
    public async Task PublishAsync_MissingReleaseIdentity_RejectsBeforeStartingGitHubCli(string? owner, string? repository, string? tag, string expected)
    {
        var connection = new GitHubReleasesConnection { Owner = owner, Repository = repository, TagName = tag };

        var exception = await Assert.That(() => GitHubCliReleasePublisher.PublishAsync(connection, ["release.nupkg"]))
            .Throws<InvalidOperationException>();

        await Assert.That(exception?.Message).IsEqualTo(expected);
    }
}

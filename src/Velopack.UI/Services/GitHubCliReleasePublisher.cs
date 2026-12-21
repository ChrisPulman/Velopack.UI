// <copyright file="GitHubCliReleasePublisher.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace Velopack.UI;

/// <summary>
/// Publishes release assets by delegating authentication and release operations to GitHub CLI.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal static class GitHubCliReleasePublisher
{
    private static readonly SemaphoreSlim SignInGate = new(1, 1);
    private static readonly TimeSpan AuthTimeout = TimeSpan.FromMinutes(3);

    private const string SignInInProgress = "GitHub CLI sign-in is running. Finish the terminal prompts, including pressing Enter when requested, and wait for sign-in to finish.";
    private const string SignInRequired = "GitHub CLI needs a sign-in for github.com. Use 'Sign in with GitHub CLI' in Edit Connection and finish the terminal prompts.";
    private const string AuthCheckFailed = "GitHub CLI could not verify its active account. Check the GitHub connection or run 'gh auth status --active --hostname github.com' for details.";

    internal enum AuthenticationState
    {
        SignedIn,
        SignInRequired,
        CheckFailed,
    }

    /// <summary>Creates a release or uploads assets to its existing GitHub release.</summary>
    /// <param name="connection">The repository and release configuration.</param>
    /// <param name="files">The release assets to upload.</param>
    /// <param name="cancellationToken">Cancels GitHub CLI operations.</param>
    /// <returns>A task that completes when publishing finishes.</returns>
    internal static async Task PublishAsync(GitHubReleasesConnection connection, IReadOnlyCollection<string> files, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (files.Count == 0)
        {
            throw new InvalidOperationException("No release files were found to upload.");
        }

        var owner = Require(connection.Owner, "GitHub owner is required.");
        var repository = Require(connection.Repository, "GitHub repository is required.");
        var tagName = Require(connection.TagName, "GitHub release tag is required.");
        var repositorySelector = $"{owner}/{repository}";

        await EnsureGitHubCliReadyAsync(cancellationToken).ConfigureAwait(false);

        var releaseExists = await ReleaseExistsAsync(repositorySelector, tagName, cancellationToken).ConfigureAwait(false);
        if (releaseExists)
        {
            var payloads = new List<string>();
            var indexes = new List<string>();
            foreach (var file in files)
            {
                var name = Path.GetFileName(file);
                var isIndex = name.Equals("RELEASES", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("RELEASES-", StringComparison.OrdinalIgnoreCase) ||
                    (name.StartsWith("releases.", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
                (isIndex ? indexes : payloads).Add(file);
            }

            if (payloads.Count > 0)
            {
                await UploadAssetsAsync(repositorySelector, tagName, payloads, cancellationToken).ConfigureAwait(false);
            }

            if (indexes.Count > 0)
            {
                await UploadAssetsAsync(repositorySelector, tagName, indexes, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        await CreateReleaseAsync(repositorySelector, connection, files, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reuses an active account or waits for GitHub CLI to complete a new sign-in.</summary>
    internal static async Task SignInAsync()
    {
        if (!await SignInGate.WaitAsync(0).ConfigureAwait(false))
        {
            throw new InvalidOperationException(SignInInProgress);
        }

        try
        {
            var state = await CheckAuthenticationAsync(CancellationToken.None).ConfigureAwait(false);
            if (state == AuthenticationState.SignedIn)
            {
                return;
            }

            if (state == AuthenticationState.CheckFailed)
            {
                throw new InvalidOperationException(AuthCheckFailed);
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = GetGitHubCliExecutable(),
                ArgumentList = { "auth", "login", "--web", "--hostname", "github.com", "--scopes", "repo" },
                UseShellExecute = false,
                WindowStyle = ProcessWindowStyle.Normal,
            };

            using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start GitHub CLI sign-in.");
            await process.WaitForExitAsync().ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                throw new InvalidOperationException("GitHub CLI sign-in did not complete. Check the terminal prompts and try again.");
            }

            await VerifyAuthenticationAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            SignInGate.Release();
        }
    }

    internal static async Task EnsureGitHubCliReadyAsync(CancellationToken cancellationToken)
    {
        if (SignInGate.CurrentCount == 0)
        {
            throw new InvalidOperationException(SignInInProgress);
        }

        await VerifyAuthenticationAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyAuthenticationAsync(CancellationToken cancellationToken)
    {
        var state = await CheckAuthenticationAsync(cancellationToken).ConfigureAwait(false);
        switch (state)
        {
            case AuthenticationState.SignInRequired:
                throw new InvalidOperationException(SignInRequired);
            case AuthenticationState.CheckFailed:
                throw new InvalidOperationException(AuthCheckFailed);
        }
    }

    private static async Task<AuthenticationState> CheckAuthenticationAsync(CancellationToken cancellationToken)
    {
        var version = await RunGhAsync(["--version"], TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);
        if (version.ExitCode != 0)
        {
            throw new InvalidOperationException("GitHub CLI was not found. Install GitHub CLI, then sign in with: gh auth login --web --hostname github.com --scopes repo");
        }

        var result = await RunGhAsync(["auth", "status", "--active", "--hostname", "github.com", "--json", "hosts"], AuthTimeout, cancellationToken, terminateOnTimeout: false).ConfigureAwait(false);
        return result.ExitCode == 0 ? ReadAuthenticationState(result.StandardOutput) : AuthenticationState.CheckFailed;
    }

    /// <summary>Interprets the active account reported by GitHub CLI without exposing credentials.</summary>
    internal static AuthenticationState ReadAuthenticationState(string output)
    {
        try
        {
            using var document = JsonDocument.Parse(output);
            var hosts = document.RootElement.GetProperty("hosts");
            if (!hosts.TryGetProperty("github.com", out var accounts))
            {
                return AuthenticationState.SignInRequired;
            }

            foreach (var account in accounts.EnumerateArray())
            {
                if (!account.GetProperty("active").GetBoolean())
                {
                    continue;
                }

                return account.GetProperty("state").GetString() switch
                {
                    "success" => AuthenticationState.SignedIn,
                    "refresh_expired" => AuthenticationState.SignInRequired,
                    "error" when account.TryGetProperty("error", out var error) && error.GetString()?.Contains("HTTP 401", StringComparison.Ordinal) == true
                        => AuthenticationState.SignInRequired,
                    _ => AuthenticationState.CheckFailed,
                };
            }

            return AuthenticationState.SignInRequired;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return AuthenticationState.CheckFailed;
        }
    }

    internal static async Task<string> GetAuthenticationTokenAsync(CancellationToken cancellationToken)
    {
        var result = await RunGhAsync(["auth", "token", "--hostname", "github.com"], AuthTimeout, cancellationToken, terminateOnTimeout: false).ConfigureAwait(false);
        return result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StandardOutput)
            ? result.StandardOutput.Trim()
            : throw new InvalidOperationException("GitHub CLI could not provide a session for GitHub Releases. Sign in with GitHub CLI in Edit Connection.");
    }

    private static async Task<bool> ReleaseExistsAsync(string repositorySelector, string tagName, CancellationToken cancellationToken)
    {
        var result = await RunGhAsync(
            ["release", "view", tagName, "--repo", repositorySelector],
            TimeSpan.FromSeconds(30),
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode == 0)
        {
            return true;
        }

        var output = result.CombinedOutput;
        if (output.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("could not resolve", StringComparison.OrdinalIgnoreCase) ||
            output.Contains("HTTP 404", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        throw new InvalidOperationException("Unable to inspect GitHub release: " + output);
    }

    private static Task CreateReleaseAsync(string repositorySelector, GitHubReleasesConnection connection, IReadOnlyCollection<string> files, CancellationToken cancellationToken)
    {
        var tagName = Require(connection.TagName, "GitHub release tag is required.");
        var releaseName = string.IsNullOrWhiteSpace(connection.ReleaseName) ? tagName : connection.ReleaseName.Trim();
        var args = new List<string>
        {
            "release",
            "create",
            tagName,
        };

        foreach (var file in files)
        {
            args.Add(Path.GetFullPath(file));
        }
        args.AddRange(["--repo", repositorySelector, "--title", releaseName, "--notes", $"Velopack release {tagName}."]);

        if (connection.Draft)
        {
            args.Add("--draft");
        }

        if (connection.Prerelease)
        {
            args.Add("--prerelease");
        }

        return RunGhCheckedAsync(args, TimeSpan.FromMinutes(30), "GitHub release creation failed", cancellationToken);
    }

    private static Task UploadAssetsAsync(string repositorySelector, string tagName, IReadOnlyCollection<string> files, CancellationToken cancellationToken)
    {
        var args = new List<string>
        {
            "release",
            "upload",
            tagName,
        };

        foreach (var file in files)
        {
            args.Add(Path.GetFullPath(file));
        }
        args.AddRange(["--repo", repositorySelector, "--clobber"]);

        return RunGhCheckedAsync(args, TimeSpan.FromMinutes(30), "GitHub release upload failed", cancellationToken);
    }

    private static async Task RunGhCheckedAsync(IReadOnlyCollection<string> args, TimeSpan timeout, string failurePrefix, CancellationToken cancellationToken)
    {
        var result = await RunGhAsync(args, timeout, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode == 0)
        {
            return;
        }

        throw new InvalidOperationException($"{failurePrefix}: {result.CombinedOutput}");
    }

    private static async Task<ProcessResult> RunGhAsync(IReadOnlyCollection<string> args, TimeSpan timeout, CancellationToken cancellationToken, bool terminateOnTimeout = true)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = GetGitHubCliExecutable(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            },
        };

        foreach (var arg in args)
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        try
        {
            if (!process.Start())
            {
                return new ProcessResult(-1, string.Empty, "Failed to start GitHub CLI.");
            }
        }
        catch (Win32Exception ex)
        {
            return new ProcessResult(-1, string.Empty, $"Failed to start GitHub CLI: {ex.Message}");
        }

        var standardOutput = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var standardError = process.StandardError.ReadToEndAsync(cancellationToken);

        try
        {
            using var timeoutToken = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutToken.CancelAfter(timeout);
            await process.WaitForExitAsync(timeoutToken.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (terminateOnTimeout)
            {
                TryKill(process);
            }

            return new ProcessResult(-1, string.Empty, $"GitHub CLI timed out after {timeout}.");
        }

        return new ProcessResult(
            process.ExitCode,
            await standardOutput.ConfigureAwait(false),
            await standardError.ConfigureAwait(false));
    }

    private static string Require(string? value, string message) =>
        string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException(message) : value.Trim();

    private static string GetGitHubCliExecutable()
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI", "gh.exe");
        return File.Exists(installed) ? installed : "gh.exe";
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Process may already have exited.
        }
    }

    private readonly record struct ProcessResult(int ExitCode, string StandardOutput, string StandardError)
    {
        public string CombinedOutput => string.IsNullOrWhiteSpace(this.StandardError)
            ? this.StandardOutput.Trim()
            : string.IsNullOrWhiteSpace(this.StandardOutput)
                ? this.StandardError.Trim()
                : string.Concat(this.StandardError, Environment.NewLine, this.StandardOutput).Trim();
    }
}

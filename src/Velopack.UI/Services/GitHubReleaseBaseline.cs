// <copyright file="GitHubReleaseBaseline.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace Velopack.UI;

/// <summary>Retrieves verified delta baselines exclusively from published GitHub releases.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal static class GitHubReleaseBaseline
{
    private static readonly HttpClient Client = new();

    /// <summary>Downloads the newest published full package for each requested channel.</summary>
    internal static async Task DownloadAsync(GitHubReleasesConnection connection, string appId, string version, IReadOnlyList<string> channels, string outputDirectory, CancellationToken cancellationToken)
    {
        var target = SemanticVersion.Parse(version);
        var token = connection.UseGitHubCliAuthentication
            ? await GitHubCliReleasePublisher.GetAuthenticationTokenAsync(cancellationToken).ConfigureAwait(false)
            : connection.Token;
        var owner = Uri.EscapeDataString(connection.Owner!.Trim());
        var repository = Uri.EscapeDataString(connection.Repository!.Trim());
        var remaining = new HashSet<string>(channels, StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(outputDirectory);
        for (var page = 1; remaining.Count > 0; page++)
        {
            var uri = new Uri($"https://api.github.com/repos/{owner}/{repository}/releases?per_page=100&page={page}");
            using var request = CreateRequest(uri, token);
            using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"Unable to read GitHub Releases for {owner}/{repository} (HTTP {(int)response.StatusCode}). Check the repository and account access in Edit Connection.");
            }

            using var releases = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            foreach (var release in releases.RootElement.EnumerateArray())
            {
                if (release.GetProperty("draft").GetBoolean() || (!connection.Prerelease && release.GetProperty("prerelease").GetBoolean()))
                {
                    continue;
                }

                var assets = release.GetProperty("assets");
                foreach (var channel in channels)
                {
                    if (!remaining.Contains(channel))
                    {
                        continue;
                    }

                    if (await TryDownloadChannelAsync(token, assets, appId, target, channel, outputDirectory, cancellationToken).ConfigureAwait(false))
                    {
                        remaining.Remove(channel);
                    }
                }
            }

            if (releases.RootElement.GetArrayLength() < 100)
            {
                return;
            }
        }
    }

    private static async Task<bool> TryDownloadChannelAsync(string? token, JsonElement assets, string appId, SemanticVersion target, string channel, string directory, CancellationToken cancellationToken)
    {
        var feedName = $"releases.{channel}.json";
        if (FindAsset(assets, feedName) is not { } remoteFeed)
        {
            return false;
        }

        using var feedResponse = await OpenAssetAsync(token, remoteFeed, cancellationToken).ConfigureAwait(false);
        var feed = VelopackAssetFeed.FromJson(await feedResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        VelopackAsset? previous = null;
        var foundApplication = false;
        foreach (var item in feed.Assets)
        {
            if (!string.Equals(item.PackageId, appId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            foundApplication = true;
            if (item.Version >= target)
            {
                throw new InvalidOperationException($"GitHub already contains {appId} {item.Version} in channel '{channel}'. Choose a higher package version.");
            }

            if (item.Type == VelopackAssetType.Full && (previous is null || item.Version > previous.Version))
            {
                previous = item;
            }
        }

        if (!foundApplication)
        {
            return false;
        }

        if (previous is null)
        {
            throw new InvalidDataException($"The previous GitHub release for channel '{channel}' does not list a full package for {appId}.");
        }

        var name = previous.FileName;
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || !name.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"The previous GitHub release for channel '{channel}' contains an invalid package name.");
        }

        var remotePackage = FindAsset(assets, name) ?? throw new InvalidDataException($"The previous GitHub release for channel '{channel}' is missing '{name}'.");
        await DownloadPackageAsync(token, remotePackage, previous, Path.Combine(directory, name), cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static JsonElement? FindAsset(JsonElement assets, string name)
    {
        foreach (var asset in assets.EnumerateArray())
        {
            if (string.Equals(asset.GetProperty("name").GetString(), name, StringComparison.Ordinal))
            {
                return asset;
            }
        }

        return null;
    }

    private static async Task DownloadPackageAsync(string? token, JsonElement asset, VelopackAsset previous, string path, CancellationToken cancellationToken)
    {
        if (previous.Size <= 0 || previous.Size != asset.GetProperty("size").GetInt64())
        {
            throw new InvalidDataException($"GitHub reports an unexpected size for '{previous.FileName}'.");
        }

        var sha256 = previous.SHA256;
        if (string.IsNullOrWhiteSpace(sha256) && asset.TryGetProperty("digest", out var digest) &&
            digest.GetString() is { } remoteDigest && remoteDigest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            sha256 = remoteDigest[7..];
        }

        if (string.IsNullOrWhiteSpace(sha256))
        {
            throw new InvalidDataException($"GitHub and the previous release feed do not provide a SHA-256 checksum for '{previous.FileName}'.");
        }

        using var response = await OpenAssetAsync(token, asset, cancellationToken).ConfigureAwait(false);
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous);
        await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        if (output.Length != previous.Size)
        {
            throw new InvalidDataException($"The downloaded package '{previous.FileName}' has an unexpected size.");
        }

        output.Position = 0;
        var actual = await SHA256.HashDataAsync(output, cancellationToken).ConfigureAwait(false);
        if (string.Equals(Convert.ToHexString(actual), sha256, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        throw new InvalidDataException($"The downloaded package '{previous.FileName}' failed checksum verification.");
    }

    private static async Task<HttpResponseMessage> OpenAssetAsync(string? token, JsonElement asset, CancellationToken cancellationToken)
    {
        var url = asset.GetProperty("url").GetString();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps || uri.Host != "api.github.com")
        {
            throw new InvalidDataException("Invalid GitHub asset API URL.");
        }

        using var request = CreateRequest(uri, token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
        var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw new InvalidOperationException($"Could not download GitHub release asset '{asset.GetProperty("name").GetString()}' (HTTP {(int)status}).");
    }

    private static HttpRequestMessage CreateRequest(Uri uri, string? token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("Velopack.UI");
        if (!string.IsNullOrWhiteSpace(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return request;
    }
}

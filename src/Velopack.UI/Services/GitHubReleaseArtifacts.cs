// <copyright file="GitHubReleaseArtifacts.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Velopack.UI;

/// <summary>Prepares the feeds attached to a single GitHub release.</summary>
internal static class GitHubReleaseArtifacts
{
    /// <summary>Removes historical index entries because GitHub resolves files against the release containing the feed.</summary>
    internal static async Task PrepareAsync(string releaseDirectory, IReadOnlyList<string> channels, CancellationToken cancellationToken)
    {
        foreach (var channel in channels)
        {
            var buildAssetsPath = Path.Combine(releaseDirectory, $"assets.{channel}.json");
            using var buildAssets = JsonDocument.Parse(await File.ReadAllTextAsync(buildAssetsPath, cancellationToken).ConfigureAwait(false));
            var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var asset in buildAssets.RootElement.EnumerateArray())
            {
                var fileName = asset.GetProperty("RelativeFileName").GetString();
                if (fileName?.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) == true)
                {
                    packages.Add(fileName);
                }
            }

            var feedPath = Path.Combine(releaseDirectory, $"releases.{channel}.json");
            var feed = JsonNode.Parse(await File.ReadAllTextAsync(feedPath, cancellationToken).ConfigureAwait(false))?.AsObject();
            var entries = feed?["Assets"]?.AsArray() ?? throw new InvalidDataException($"The {channel} release feed has no asset list.");
            var fullPackagePresent = false;
            for (var index = entries.Count - 1; index >= 0; index--)
            {
                var entry = entries[index];
                if (entry?["FileName"]?.GetValue<string>() is not { } name || !packages.Contains(name))
                {
                    entries.RemoveAt(index);
                    continue;
                }

                fullPackagePresent |= entry["Type"]?.GetValue<string>() == "Full";
            }

            if (!fullPackagePresent)
            {
                throw new InvalidDataException($"The {channel} release feed has no full package from the current build.");
            }

            await File.WriteAllTextAsync(feedPath, feed!.ToJsonString(), cancellationToken).ConfigureAwait(false);

            var legacyPath = Path.Combine(releaseDirectory, channel == "win" ? "RELEASES" : $"RELEASES-{channel}");
            if (!File.Exists(legacyPath))
            {
                continue;
            }

            var legacyEntries = await File.ReadAllLinesAsync(legacyPath, cancellationToken).ConfigureAwait(false);
            var currentEntries = Array.FindAll(legacyEntries, line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [_, var name, _] && packages.Contains(name));
            await File.WriteAllLinesAsync(legacyPath, currentEntries, cancellationToken).ConfigureAwait(false);
        }
    }
}

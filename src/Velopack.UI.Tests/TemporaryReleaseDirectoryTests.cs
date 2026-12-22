// <copyright file="TemporaryReleaseDirectoryTests.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.IO;
using Velopack.UI.Helpers;

namespace Velopack.UI.Tests;

/// <summary>Verifies cleanup of temporary release artifacts.</summary>
public sealed class TemporaryReleaseDirectoryTests
{
    /// <summary>Verifies read-only previous artifacts can be deleted after promotion.</summary>
    /// <returns>A task that completes after the assertion.</returns>
    [Test]
    public async Task Delete_ReadOnlyPreviousRelease_RemovesWorkspace()
    {
        var workspace = Directory.CreateTempSubdirectory("velopack-cleanup-test-");
        var previous = Directory.CreateDirectory(Path.Combine(workspace.FullName, "previous"));
        var nested = previous.CreateSubdirectory("nested");
        var artifact = Path.Combine(nested.FullName, "app.nupkg");
        try
        {
            await File.WriteAllTextAsync(artifact, "previous release");
            File.SetAttributes(artifact, File.GetAttributes(artifact) | FileAttributes.ReadOnly);
            previous.Attributes |= FileAttributes.ReadOnly;
            TemporaryReleaseDirectory.Delete(workspace.FullName);
            await Assert.That(Directory.Exists(workspace.FullName)).IsFalse();
        }
        finally
        {
            if (Directory.Exists(workspace.FullName))
            {
                if (File.Exists(artifact))
                {
                    File.SetAttributes(artifact, FileAttributes.Normal);
                }

                if (previous.Exists)
                {
                    previous.Attributes &= ~FileAttributes.ReadOnly;
                }

                workspace.Delete(recursive: true);
            }
        }
    }
}

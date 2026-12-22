// <copyright file="TemporaryReleaseDirectory.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Chris Pulman and contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.
// </copyright>

using System.IO;

namespace Velopack.UI.Helpers;

/// <summary>Removes disposable release workspaces containing read-only artifacts.</summary>
internal static class TemporaryReleaseDirectory
{
    /// <summary>Deletes a temporary directory without following directory links.</summary>
    /// <param name="path">The disposable directory to remove.</param>
    internal static void Delete(string path)
    {
        var directory = new DirectoryInfo(path);
        if ((directory.Attributes & FileAttributes.ReparsePoint) == 0)
        {
            foreach (var entry in directory.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo)
                {
                    Delete(entry.FullName);
                }
                else
                {
                    entry.Attributes &= ~FileAttributes.ReadOnly;
                    entry.Delete();
                }
            }
        }

        directory.Attributes &= ~FileAttributes.ReadOnly;
        directory.Delete();
    }
}

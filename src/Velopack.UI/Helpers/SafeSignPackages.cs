// <copyright file="SafeSignPackages.cs" company="Chris Pulman">
// Copyright (c) 2019-2026 Chris Pulman and contributors. All rights reserved.
// Licensed under the MIT license. See LICENSE in the project root.
// </copyright>

using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

namespace Velopack.UI.Helpers;

/// <summary>Conservatively detects existing package signatures before signing.</summary>
internal static class SafeSignPackages
{
    /// <summary>Determines whether a path uses a SafeSign package format.</summary>
    internal static bool IsPackage(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".nupkg" or ".snupkg" or ".vsix" or ".appx" or ".msix" or ".appxbundle" or ".msixbundle" or ".navx" or ".rpm";

    /// <summary>Returns whether a signature marker exists; malformed or unsupported packages fail closed.</summary>
    internal static bool PreserveExistingSignature(string path)
    {
        try
        {
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension == ".rpm")
            {
                return InspectRpm(path);
            }

            if (extension == ".navx")
            {
                return InspectNavx(path);
            }

            if (!IsPackage(path))
            {
                throw new InvalidDataException("Unsupported package format.");
            }

            using var archive = ZipFile.OpenRead(path);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var signed = false;
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (!names.Add(name))
                {
                    throw new InvalidDataException("The package contains ambiguous duplicate entry names.");
                }

                signed |= extension switch
                {
                    ".nupkg" or ".snupkg" => name.Equals(".signature.p7s", StringComparison.OrdinalIgnoreCase),
                    ".vsix" => name.StartsWith("package/services/digital-signature/", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("_xmlsignatures/", StringComparison.OrdinalIgnoreCase),
                    _ => name.Equals("AppxSignature.p7x", StringComparison.OrdinalIgnoreCase),
                };
            }

            return signed;
        }
        catch (Exception exception) when (exception is InvalidDataException or EndOfStreamException or OverflowException)
        {
            throw new InvalidOperationException($"Could not safely inspect the existing package signature of '{path}'. Signing was stopped to preserve the original file.", exception);
        }
    }

    private static bool InspectNavx(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[40];
        stream.ReadExactly(header);
        var size = BinaryPrimitives.ReadInt32LittleEndian(header[28..32]);
        if (!header[..4].SequenceEqual("NAVX"u8) || !header[36..40].SequenceEqual("NAVX"u8) || size < 0 || 40L + size > stream.Length)
        {
            throw new InvalidDataException("Invalid NAVX header or content extent.");
        }

        // Any trailing material must be preserved, including unrecognized or damaged signature blocks.
        return stream.Length > 40L + size;
    }

    private static bool InspectRpm(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> lead = stackalloc byte[96];
        stream.ReadExactly(lead);
        if (BinaryPrimitives.ReadUInt32BigEndian(lead) != 0xEDABEEDB || lead[4] != 3 ||
            BinaryPrimitives.ReadUInt16BigEndian(lead[78..80]) != 5)
        {
            throw new InvalidDataException("Unsupported RPM lead or signature version.");
        }

        var signed = ReadRpmHeader(stream, true);
        stream.Position = checked((stream.Position + 7) & ~7L);
        return ReadRpmHeader(stream, false) || signed;
    }

    private static bool ReadRpmHeader(Stream stream, bool signatureHeader)
    {
        Span<byte> header = stackalloc byte[16];
        stream.ReadExactly(header);
        if (BinaryPrimitives.ReadUInt32BigEndian(header) != 0x8EADE801)
        {
            throw new InvalidDataException("Unsupported RPM header.");
        }

        var count = BinaryPrimitives.ReadUInt32BigEndian(header[8..12]);
        var size = BinaryPrimitives.ReadUInt32BigEndian(header[12..16]);
        if (count > 1000000 || checked(stream.Position + (count * 16L) + size) > stream.Length)
        {
            throw new InvalidDataException("Invalid RPM header bounds.");
        }

        var signed = false;
        Span<byte> entry = stackalloc byte[16];
        for (var i = 0U; i < count; i++)
        {
            stream.ReadExactly(entry);
            var tag = BinaryPrimitives.ReadUInt32BigEndian(entry[..4]);
            var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[8..12]);
            if (offset > size)
            {
                throw new InvalidDataException("Invalid RPM entry offset.");
            }

            // Includes legacy OpenPGP, RSA/DSA and file/IMA signatures.
            signed |= signatureHeader ? tag is 1002 or 1005 or 267 or 268 or 274 or 275 or 278 : tag is 5090 or 5091;
        }

        stream.Position = checked(stream.Position + size);
        return signed;
    }
}

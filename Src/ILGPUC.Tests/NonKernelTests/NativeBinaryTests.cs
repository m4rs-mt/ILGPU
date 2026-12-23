// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NativeBinaryTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.IO;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Guards the header-based classification that decides whether a reference the managed
/// loader refused is a native binary to skip, or a file that must fail the build.
/// </summary>
public sealed class NativeBinaryTests
{
    [Fact]
    public void ThinMachO64LittleEndianIsNative() =>
        Assert.True(Classify([0xCF, 0xFA, 0xED, 0xFE, 0, 0, 0, 0]));

    [Fact]
    public void ThinMachO32BigEndianIsNative() =>
        Assert.True(Classify([0xFE, 0xED, 0xFA, 0xCE, 0, 0, 0, 0]));

    [Fact]
    public void UniversalMachOIsNative() =>
        Assert.True(Classify([0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 2]));

    [Fact]
    public void ElfIsNative() =>
        Assert.True(Classify([0x7F, 0x45, 0x4C, 0x46, 2, 1, 1, 0]));

    [Fact]
    public void PeImageWithoutClrHeaderIsNative() =>
        Assert.True(Classify(NoClrHeaderPe()));

    [Fact]
    public void JavaClassFileIsNotMistakenForUniversalMachO() =>
        Assert.False(Classify([0xCA, 0xFE, 0xBA, 0xBE, 0, 0, 0, 0x34]));

    [Fact]
    public void IntactManagedAssemblyIsNotNative()
    {
        var managed = typeof(NativeBinaryTests).Assembly.Location;

        Assert.False(NativeBinary.IsPositivelyNative(managed));
    }

    [Fact]
    public void TruncatedManagedAssemblyIsNotNative()
    {
        // A truncated copy keeps the DOS and PE headers, so it looks like a PE image at a
        // glance. The CLR header is cut off, and the file must stay fatal rather than be
        // skipped as native.
        var managed = File.ReadAllBytes(typeof(ILGPU.Index1D).Assembly.Location);

        Assert.False(Classify(managed[..1024]));
    }

    [Fact]
    public void UnknownMagicIsNotNative() =>
        Assert.False(Classify("!<arch>\n"u8.ToArray()));

    [Fact]
    public void EmptyFileIsNotNative() =>
        Assert.False(Classify([]));

    [Fact]
    public void MissingFileIsNotNative()
    {
        var missing = Path.Combine(
            Path.GetTempPath(),
            Guid.NewGuid().ToString("N"),
            "Missing.dll");

        Assert.False(NativeBinary.IsPositivelyNative(missing));
    }

    /// <summary>
    /// Writes <paramref name="content"/> to a fresh file and classifies it.
    /// </summary>
    private static bool Classify(byte[] content)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = Path.Combine(root, "candidate.bin");
            File.WriteAllBytes(path, content);
            return NativeBinary.IsPositivelyNative(path);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Builds the smallest PE32+ image with a valid header and an empty CLR directory.
    /// </summary>
    private static byte[] NoClrHeaderPe()
    {
        const int peOffset = 0x40;
        const int optionalHeaderSize = 240;
        const int optionalHeader = peOffset + 4 + 20;

        var image = new byte[0x200];
        image[0] = (byte)'M';
        image[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x3C), peOffset);
        image[peOffset] = (byte)'P';
        image[peOffset + 1] = (byte)'E';

        var coff = peOffset + 4;
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(coff), 0x8664);
        BinaryPrimitives.WriteUInt16LittleEndian(
            image.AsSpan(coff + 16),
            optionalHeaderSize);
        BinaryPrimitives.WriteUInt16LittleEndian(image.AsSpan(coff + 18), 0x0022);

        BinaryPrimitives.WriteUInt16LittleEndian(
            image.AsSpan(optionalHeader),
            0x20B);
        BinaryPrimitives.WriteUInt32LittleEndian(
            image.AsSpan(optionalHeader + 32),
            0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(
            image.AsSpan(optionalHeader + 36),
            0x200);
        BinaryPrimitives.WriteUInt32LittleEndian(
            image.AsSpan(optionalHeader + 56),
            0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(
            image.AsSpan(optionalHeader + 60),
            0x200);
        BinaryPrimitives.WriteUInt32LittleEndian(
            image.AsSpan(optionalHeader + 108),
            16);
        return image;
    }
}

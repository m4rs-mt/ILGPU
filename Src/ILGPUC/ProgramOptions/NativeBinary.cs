// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NativeBinary.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Buffers.Binary;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Security;

namespace ILGPUC;

/// <summary>
/// Recognizes native (non-managed) binaries from their header bytes.
/// </summary>
/// <remarks>
/// Consulted only after <c>AssemblyName.GetAssemblyName</c> has rejected a file with
/// <see cref="BadImageFormatException"/>. A file counts as native only when its header
/// positively identifies a native format: Mach-O, ELF, or a PE image with no CLR header.
/// Everything else is not native, including a truncated managed assembly that keeps its
/// PE header, so the caller can fail on it. The file is never loaded into the runtime.
/// </remarks>
internal static class NativeBinary
{
    private const uint MachOThin32 = 0xFEEDFACE;
    private const uint MachOThin64 = 0xFEEDFACF;
    private const uint MachOFat32 = 0xCAFEBABE;
    private const uint MachOFat64 = 0xCAFEBABF;

    /// <summary>
    /// The largest slice count a universal Mach-O file plausibly carries. A Java class
    /// file shares the 0xCAFEBABE magic but stores its major version in this position,
    /// which is 45 or more, so the bound must stay below 45. Universal binaries with well
    /// over twenty slices exist, so the bound sits just below that floor.
    /// </summary>
    private const uint MaxFatSlices = 44;

    /// <summary>
    /// Determines whether the file at <paramref name="path"/> is a native binary.
    /// </summary>
    /// <param name="path">The file to examine.</param>
    /// <returns>
    /// <see langword="true"/> if the header identifies a Mach-O, ELF, or CLR-less PE
    /// file. Otherwise <see langword="false"/>, including when the file cannot be read.
    /// </returns>
    public static bool IsPositivelyNative(string path)
    {
        try
        {
            var header = new byte[8];
            int read;
            using (var stream = File.OpenRead(path))
            {
                read = ReadHeader(stream, header);
            }

            if (read < 4)
                return false;
            if (HasMachOOrElfMagic(header, read))
                return true;
            return IsMzImage(header) && HasNoClrHeader(path);
        }
        catch (Exception ex) when (ex is IOException
                                       or UnauthorizedAccessException
                                       or SecurityException
                                       or BadImageFormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads up to <paramref name="buffer"/>.Length bytes from the start of the stream.
    /// </summary>
    /// <param name="stream">The stream to read from.</param>
    /// <param name="buffer">The destination buffer.</param>
    /// <returns>The number of bytes read, which is fewer at end of file.</returns>
    private static int ReadHeader(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int count = stream.Read(buffer, total, buffer.Length - total);
            if (count == 0)
                break;
            total += count;
        }
        return total;
    }

    /// <summary>
    /// Checks the leading bytes for a thin or universal Mach-O magic, or the ELF magic.
    /// </summary>
    /// <param name="header">The leading bytes of the file.</param>
    /// <param name="read">The number of valid bytes in <paramref name="header"/>.</param>
    /// <returns>
    /// <see langword="true"/> if the magic identifies a Mach-O or ELF file.
    /// </returns>
    private static bool HasMachOOrElfMagic(byte[] header, int read)
    {
        // ELF: 0x7F followed by 'E', 'L', 'F'.
        if (header[0] == 0x7F &&
            header[1] == 0x45 &&
            header[2] == 0x4C &&
            header[3] == 0x46)
        {
            return true;
        }

        // Thin Mach-O is stored in the byte order of the machine that wrote it, so both
        // readings are checked.
        uint bigEndian = BinaryPrimitives.ReadUInt32BigEndian(header);
        uint littleEndian = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (bigEndian is MachOThin32 or MachOThin64 ||
            littleEndian is MachOThin32 or MachOThin64)
        {
            return true;
        }

        // A universal Mach-O is always big-endian, and its slice count follows the magic.
        if (bigEndian is not (MachOFat32 or MachOFat64) || read < 8)
            return false;

        uint slices = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
        return slices is >= 1 and <= MaxFatSlices;
    }

    /// <summary>
    /// Checks whether the leading bytes carry the DOS 'MZ' signature that begins every
    /// PE image.
    /// </summary>
    /// <param name="header">The leading bytes of the file.</param>
    /// <returns><see langword="true"/> if the bytes start with 'MZ'.</returns>
    private static bool IsMzImage(byte[] header) =>
        header[0] == 0x4D && header[1] == 0x5A;

    /// <summary>
    /// Parses the PE headers and reports whether the image has an empty CLI directory.
    /// </summary>
    /// <param name="path">The PE image to examine.</param>
    /// <returns>
    /// <see langword="true"/> if the image has no CLI directory, which means it cannot
    /// be a managed assembly. A corrupt image makes the parser throw, which the caller
    /// treats as not native.
    /// </returns>
    /// <remarks>
    /// The directory entry decides, not the parsed header. A CLI directory that points
    /// outside every section leaves <c>CorHeader</c> null without throwing, so testing
    /// the header would call a damaged managed image native.
    /// </remarks>
    private static bool HasNoClrHeader(string path)
    {
        using var stream = File.OpenRead(path);
        using var image = new PEReader(stream, PEStreamOptions.LeaveOpen);
        var cli = image.PEHeaders.PEHeader?.CorHeaderTableDirectory ?? default;
        return cli.RelativeVirtualAddress == 0 && cli.Size == 0;
    }
}

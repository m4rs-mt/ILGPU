// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallIntCollectiveResultSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the results of broadcasts, shuffles, reductions and scans of byte
/// and ushort values, which are computed in 32 bits, extend with zeros when they
/// are widened, and that those of sbyte and short values extend with their signs.
/// </summary>
public sealed class SmallIntCollectiveResultSourceTests
{
    internal static void GroupBroadcastByteKernel(ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Group.Broadcast((byte)(0x80 + Group.Index), 0);

    internal static void WarpBroadcastByteKernel(ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Warp.Broadcast((byte)(0x80 + Group.Index));

    internal static void WarpShuffleByteKernel(ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Warp.Shuffle((byte)(0x80 + Group.Index), 1);

    internal static void WarpShuffleUpByteKernel(ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Warp.ShuffleUp((byte)(0x80 + Group.Index), 1);

    internal static void WarpAllReduceByteKernel(ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Warp.AllReduce((byte)(0x80 + Group.Index), Math.Max);

    internal static void GroupBroadcastUShortKernel(
        ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Group.Broadcast((ushort)(0x8000 + Group.Index), 0);

    internal static void WarpShuffleDownUShortKernel(
        ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Warp.ShuffleDown((ushort)(0x8000 + Group.Index), 1);

    internal static void WarpShuffleXorUShortKernel(
        ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Warp.ShuffleXor((ushort)(0x8000 + Group.Index), 1);

    internal static void GroupScanUShortKernel(ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Group.ExclusiveScan(
            (ushort)(0x8000 + Group.Index),
            ushort.MinValue,
            Math.Max);

    internal static void GroupBroadcastSByteKernel(
        ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Group.Broadcast((sbyte)(-128 + Group.Index), 0);

    internal static void WarpShuffleShortKernel(ArrayView1D<long, Stride1D.Dense> o) =>
        o[Group.Index] = Warp.Shuffle((short)(-32768 + Group.Index), 1);

    private static MethodInfo GetKernel(string name) =>
        typeof(SmallIntCollectiveResultSourceTests).GetMethod(
            name,
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Returns the cast that widens a result of the given type to long, and the
    /// cast of the same width with the other signedness.
    /// </summary>
    private static (string Extension, string Other) GetCasts(
        BackendType backend,
        string type)
    {
        bool isC = backend is BackendType.Cuda or BackendType.ROCm;
        string unsignedLong = isC ? "(unsigned long long)" : "(ulong)";
        string signedLong = isC ? "(long long)" : "(long)";
        string unsignedByte = isC ? "(unsigned char)" : "(uchar)";
        string signedByte = isC ? "(signed char)" : "(char)";
        string unsignedShort = isC ? "(unsigned short)" : "(ushort)";
        return type switch
        {
            "byte" => (unsignedLong + unsignedByte, signedByte + "tmp_"),
            "ushort" => (unsignedLong + unsignedShort, "(short)tmp_"),
            "sbyte" => (signedLong + signedByte + "tmp_", unsignedByte + "tmp_"),
            _ => (signedLong + "(short)tmp_", unsignedShort + "tmp_"),
        };
    }

    /// <summary>
    /// The 32-bit result of a collective is narrowed back to the type of its
    /// values with the signedness of that type, so that widening it to long
    /// extends a byte or ushort value with zeros and an sbyte or short value with
    /// its sign.
    /// </summary>
    [Theory]
    [InlineData(nameof(GroupBroadcastByteKernel), "byte")]
    [InlineData(nameof(WarpBroadcastByteKernel), "byte")]
    [InlineData(nameof(WarpShuffleByteKernel), "byte")]
    [InlineData(nameof(WarpShuffleUpByteKernel), "byte")]
    [InlineData(nameof(WarpAllReduceByteKernel), "byte")]
    [InlineData(nameof(GroupBroadcastUShortKernel), "ushort")]
    [InlineData(nameof(WarpShuffleDownUShortKernel), "ushort")]
    [InlineData(nameof(WarpShuffleXorUShortKernel), "ushort")]
    [InlineData(nameof(GroupScanUShortKernel), "ushort")]
    [InlineData(nameof(GroupBroadcastSByteKernel), "sbyte")]
    [InlineData(nameof(WarpShuffleShortKernel), "short")]
    public void Result_ExtendsWithTheSignednessOfItsType(string kernel, string type)
    {
        foreach (var backend in new[]
        {
            BackendType.Cuda,
            BackendType.ROCm,
            BackendType.Metal,
            BackendType.OpenCL,
        })
        {
            using var helper = new CompilationHelper(backend);
            var source = helper.GenerateBackendCode(GetKernel(kernel), backend)
                .SourceCode;
            var (extension, other) = GetCasts(backend, type);
            Assert.Contains(extension, source, StringComparison.Ordinal);
            Assert.DoesNotContain(other, source, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The IR of the CPU backend widens the narrowed byte and ushort results of
    /// collectives with zeros, and those of sbyte and short values with their
    /// signs.
    /// </summary>
    [Theory]
    [InlineData(nameof(GroupBroadcastByteKernel), "zext i8", "sext i8")]
    [InlineData(nameof(WarpShuffleUpByteKernel), "zext i8", "sext i8")]
    [InlineData(nameof(WarpAllReduceByteKernel), "zext i8", "sext i8")]
    [InlineData(nameof(WarpShuffleXorUShortKernel), "zext i16", "sext i16")]
    [InlineData(nameof(GroupScanUShortKernel), "zext i16", "sext i16")]
    [InlineData(nameof(GroupBroadcastSByteKernel), "sext i8", "zext i8")]
    [InlineData(nameof(WarpShuffleShortKernel), "sext i16", "zext i16")]
    public void Result_IsExtendedInTheIR(
        string kernel,
        string extension,
        string other)
    {
        using var helper = new CompilationHelper();
        var ir = helper.GetNormalizedIR(
            GetKernel(kernel),
            IRDumpPoint.AfterBackendTransforms);
        Assert.Contains(extension, ir, StringComparison.Ordinal);
        Assert.DoesNotContain(other, ir, StringComparison.Ordinal);
    }
}

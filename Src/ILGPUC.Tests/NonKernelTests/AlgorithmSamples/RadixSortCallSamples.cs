// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortCallSamples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Tests.Framework;
using System.Collections.Generic;

namespace ILGPUC.Tests.NonKernelTests.AlgorithmSamples;

/// <summary>
/// Sample calls of RadixSort and RadixSortPairs, with every overload, the radix sort
/// operations of ILGPU and a user operation, and the planners.
/// </summary>
public sealed class RadixSortCallSamples : IAlgorithmCallSamples
{
    /// <inheritdoc/>
    public string Declarations => """
        internal readonly struct UserDescendingUInt32 : IRadixSortOperation<uint>
        {
            public static int NumBits => 32;
            public static uint DefaultValue => 0u;
            public static int ExtractRadixBits(uint value, int shift, int bitMask) =>
                (int)(~value >> shift) & bitMask;
        }
        """;

    /// <inheritdoc/>
    public IEnumerable<AlgorithmCallSample> Samples =>
    [
        new("RadixSort", "stream.RadixSort<int, AscendingInt32>(intView);"),
        new(
            "RadixSort user operation",
            "stream.RadixSort<uint, UserDescendingUInt32>(uintView);"),
        new(
            "RadixSort specialization",
            "stream.RadixSort<byte, DescendingUInt8, " +
                "RadixSortSpecializations.Specialization4>(byteView);"),
        new(
            "RadixSort general",
            "stream.RadixSort<int, Stride1D.General, AscendingInt32>(intGeneralView);"),
        new(
            "RadixSort general specialization",
            "stream.RadixSort<float, Stride1D.General, DescendingFloat, " +
                "RadixSortSpecializations.Specialization4>(floatGeneralView);"),
        new(
            "RadixSortPairs",
            "stream.RadixSortPairs<long, UserStruct, AscendingInt64>(" +
                "longView, structView);"),
        new(
            "RadixSortPairs specialization",
            "stream.RadixSortPairs<uint, int, UserDescendingUInt32, " +
                "RadixSortSpecializations.Specialization4>(uintView, intView);"),
        new(
            "RadixSortPairs general",
            "stream.RadixSortPairs<int, float, Stride1D.General, Stride1D.General, " +
                "AscendingInt32>(intGeneralView, floatGeneralView);"),
        new(
            "RadixSortPairs general specialization",
            "stream.RadixSortPairs<float, int, Stride1D.Dense, Stride1D.General, " +
                "AscendingFloat, RadixSortSpecializations.Specialization4>(" +
                "floatView.AsDense(), intGeneralView);"),
        new(
            "RadixSort planners",
            "builder.AddRadixSortBuffer<" +
                "RadixSortSpecializations.Specialization4>(4, 10);\n" +
                "builder.AddRadixSortBuffer<int, " +
                "RadixSortSpecializations.Specialization4>(10);\n" +
                "builder.AddRadixSortPairsBuffer<int, float, " +
                "RadixSortSpecializations.Specialization4>(10);"),
    ];
}

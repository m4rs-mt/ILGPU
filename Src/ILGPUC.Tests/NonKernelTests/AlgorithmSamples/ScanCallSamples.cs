// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanCallSamples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Tests.Framework;
using System.Collections.Generic;

namespace ILGPUC.Tests.NonKernelTests.AlgorithmSamples;

/// <summary>
/// Sample calls of the scans: InclusiveScan and ExclusiveScan with every overload, and
/// the planners of their temporary buffers.
/// </summary>
public sealed class ScanCallSamples : IAlgorithmCallSamples
{
    /// <inheritdoc/>
    public string Declarations => """
        internal static class ScanOperations
        {
            public static long Min(long a, long b) => Math.Min(a, b);
        }
        """;

    /// <inheritdoc/>
    public IEnumerable<AlgorithmCallSample> Samples =>
    [
        new(
            "InclusiveScan",
            "stream.InclusiveScan(intView, intView, 0, (a, b) => a + b);"),
        new(
            "InclusiveScan general",
            "stream.InclusiveScan(intGeneralView, intGeneralView, 0, (a, b) => a + b);"),
        new(
            "InclusiveScan max",
            "stream.InclusiveScan(uintView, uintView, 0u, (a, b) => Math.Max(a, b));"),
        new(
            "ExclusiveScan",
            "stream.ExclusiveScan(floatView, floatView, 0f, (a, b) => a + b);"),
        new(
            "ExclusiveScan method group",
            "stream.ExclusiveScan(longView, longView, long.MaxValue, " +
                "ScanOperations.Min);"),
        new(
            "ExclusiveScan general",
            "stream.ExclusiveScan(floatGeneralView, floatGeneralView, 0f, " +
                "(a, b) => a + b);"),
        new(
            "Scan planners",
            "builder.AddScanBuffer<int>(intView.Length);\n" +
                "builder.AddScanBuffer(sizeof(long), longView.Length);"),
    ];
}

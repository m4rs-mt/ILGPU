// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReduceCallSamples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Tests.Framework;
using System.Collections.Generic;

namespace ILGPUC.Tests.NonKernelTests.AlgorithmSamples;

/// <summary>
/// Sample calls of Reduce with every overload, with lambdas and static method groups,
/// and of its planner.
/// </summary>
public sealed class ReduceCallSamples : IAlgorithmCallSamples
{
    /// <inheritdoc/>
    public string Declarations => """
        internal static class ReduceOperations
        {
            public static int Add(int a, int b) => a + b;
            public static void AtomicAdd(ref int target, int value) =>
                Atomic.Add(ref target, value);
        }
        """;

    /// <inheritdoc/>
    public IEnumerable<AlgorithmCallSample> Samples =>
    [
        new(
            "Reduce value",
            "int sum = stream.Reduce(intView, 0, (a, b) => a + b, " +
                "(ref int t, int v) => Atomic.Add(ref t, v));"),
        new(
            "Reduce value general",
            "float max = stream.Reduce(floatGeneralView, float.MinValue, " +
                "(a, b) => Math.Max(a, b), " +
                "(ref float t, float v) => Atomic.Max(ref t, v));"),
        new(
            "Reduce output",
            "var uintInput = uintView.SubView(1L);\n" +
                "var uintOutput = uintView.SubView(0L, 1L);\n" +
                "stream.Reduce(uintInput, uintOutput, 0u, (a, b) => a ^ b, " +
                "(ref uint t, uint v) => Atomic.Xor(ref t, v));"),
        new(
            "Reduce output general",
            "stream.Reduce(intGeneralView, intView, 0, ReduceOperations.Add, " +
                "ReduceOperations.AtomicAdd);"),
        new(
            "Reduce long min",
            "long min = stream.Reduce(longView, long.MaxValue, " +
                "(a, b) => Math.Min(a, b), " +
                "(ref long t, long v) => Atomic.Min(ref t, v));"),
        new(
            "Static Reduce",
            "int bits = Reduction.Reduce(stream, intView, -1, (a, b) => a & b, " +
                "(ref int t, int v) => Atomic.And(ref t, v));"),
        new("AddReduceBuffer", "builder.AddReduceBuffer<int>();"),
    ];
}

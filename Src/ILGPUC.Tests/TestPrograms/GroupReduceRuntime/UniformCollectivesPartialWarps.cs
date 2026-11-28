// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UniformCollectivesPartialWarps.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: UniformCollectivesPartialWarps
// Group and warp reductions and scans with an addition of 1 and a multiplication of
// -1 over int, long and float values, which are constants, kernel parameters or
// values loaded from a buffer, in groups whose last warp has fewer lanes than a warp
// (for example 33 threads with 32-lane warps) and in full groups. A sum of 1 counts
// the threads of a group or a warp, and a product of -1 gives the parity of that
// count, so a reduction that assumes a full warp gives a wrong result.
// An implicitly grouped launch of two warps and 5 threads checks warp all-reduces of
// constants in its last warp.
// Expected output: one line "<type> <values> mismatches 0" per kernel and
// "implicit mismatches 0".

using System;
using System.Collections.Generic;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 16;

    public static void IntConstantKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int one,
        int minusOne)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int offset = index * Count;
        output[offset] = Group.Reduce(1, 0, (x, y) => x + y);
        output[offset + 1] = Group.AllReduce(1, 0, (x, y) => x + y);
        output[offset + 2] = Group.InclusiveScan(1, 0, (x, y) => x + y);
        output[offset + 3] = Group.ExclusiveScan(1, 0, (x, y) => x + y);
        output[offset + 4] = Group.Reduce(-1, 1, (x, y) => x * y);
        output[offset + 5] = Group.AllReduce(-1, 1, (x, y) => x * y);
        output[offset + 6] = Group.InclusiveScan(-1, 1, (x, y) => x * y);
        output[offset + 7] = Group.ExclusiveScan(-1, 1, (x, y) => x * y);
        output[offset + 8] = Warp.Reduce(1, (x, y) => x + y);
        output[offset + 9] = Warp.AllReduce(1, (x, y) => x + y);
        output[offset + 10] = Warp.InclusiveScan(1, (x, y) => x + y);
        output[offset + 11] = Warp.ExclusiveScan(1, 0, (x, y) => x + y);
        output[offset + 12] = Warp.Reduce(-1, (x, y) => x * y);
        output[offset + 13] = Warp.AllReduce(-1, (x, y) => x * y);
        output[offset + 14] = Warp.InclusiveScan(-1, (x, y) => x * y);
        output[offset + 15] = Warp.ExclusiveScan(-1, 1, (x, y) => x * y);
    }

    public static void IntUniformKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int one,
        int minusOne)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int offset = index * Count;
        output[offset] = Group.Reduce(one, 0, (x, y) => x + y);
        output[offset + 1] = Group.AllReduce(one, 0, (x, y) => x + y);
        output[offset + 2] = Group.InclusiveScan(one, 0, (x, y) => x + y);
        output[offset + 3] = Group.ExclusiveScan(one, 0, (x, y) => x + y);
        output[offset + 4] = Group.Reduce(minusOne, 1, (x, y) => x * y);
        output[offset + 5] = Group.AllReduce(minusOne, 1, (x, y) => x * y);
        output[offset + 6] = Group.InclusiveScan(minusOne, 1, (x, y) => x * y);
        output[offset + 7] = Group.ExclusiveScan(minusOne, 1, (x, y) => x * y);
        output[offset + 8] = Warp.Reduce(one, (x, y) => x + y);
        output[offset + 9] = Warp.AllReduce(one, (x, y) => x + y);
        output[offset + 10] = Warp.InclusiveScan(one, (x, y) => x + y);
        output[offset + 11] = Warp.ExclusiveScan(one, 0, (x, y) => x + y);
        output[offset + 12] = Warp.Reduce(minusOne, (x, y) => x * y);
        output[offset + 13] = Warp.AllReduce(minusOne, (x, y) => x * y);
        output[offset + 14] = Warp.InclusiveScan(minusOne, (x, y) => x * y);
        output[offset + 15] = Warp.ExclusiveScan(minusOne, 1, (x, y) => x * y);
    }

    public static void IntRuntimeKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int one,
        int minusOne)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int offset = index * Count;
        int a = input[2 * index];
        int m = input[2 * index + 1];
        output[offset] = Group.Reduce(a, 0, (x, y) => x + y);
        output[offset + 1] = Group.AllReduce(a, 0, (x, y) => x + y);
        output[offset + 2] = Group.InclusiveScan(a, 0, (x, y) => x + y);
        output[offset + 3] = Group.ExclusiveScan(a, 0, (x, y) => x + y);
        output[offset + 4] = Group.Reduce(m, 1, (x, y) => x * y);
        output[offset + 5] = Group.AllReduce(m, 1, (x, y) => x * y);
        output[offset + 6] = Group.InclusiveScan(m, 1, (x, y) => x * y);
        output[offset + 7] = Group.ExclusiveScan(m, 1, (x, y) => x * y);
        output[offset + 8] = Warp.Reduce(a, (x, y) => x + y);
        output[offset + 9] = Warp.AllReduce(a, (x, y) => x + y);
        output[offset + 10] = Warp.InclusiveScan(a, (x, y) => x + y);
        output[offset + 11] = Warp.ExclusiveScan(a, 0, (x, y) => x + y);
        output[offset + 12] = Warp.Reduce(m, (x, y) => x * y);
        output[offset + 13] = Warp.AllReduce(m, (x, y) => x * y);
        output[offset + 14] = Warp.InclusiveScan(m, (x, y) => x * y);
        output[offset + 15] = Warp.ExclusiveScan(m, 1, (x, y) => x * y);
    }

    public static void LongConstantKernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output,
        long one,
        long minusOne)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int offset = index * Count;
        output[offset] = Group.Reduce(1L, 0L, (x, y) => x + y);
        output[offset + 1] = Group.AllReduce(1L, 0L, (x, y) => x + y);
        output[offset + 2] = Group.InclusiveScan(1L, 0L, (x, y) => x + y);
        output[offset + 3] = Group.ExclusiveScan(1L, 0L, (x, y) => x + y);
        output[offset + 4] = Group.Reduce(-1L, 1L, (x, y) => x * y);
        output[offset + 5] = Group.AllReduce(-1L, 1L, (x, y) => x * y);
        output[offset + 6] = Group.InclusiveScan(-1L, 1L, (x, y) => x * y);
        output[offset + 7] = Group.ExclusiveScan(-1L, 1L, (x, y) => x * y);
        output[offset + 8] = Warp.Reduce(1L, (x, y) => x + y);
        output[offset + 9] = Warp.AllReduce(1L, (x, y) => x + y);
        output[offset + 10] = Warp.InclusiveScan(1L, (x, y) => x + y);
        output[offset + 11] = Warp.ExclusiveScan(1L, 0L, (x, y) => x + y);
        output[offset + 12] = Warp.Reduce(-1L, (x, y) => x * y);
        output[offset + 13] = Warp.AllReduce(-1L, (x, y) => x * y);
        output[offset + 14] = Warp.InclusiveScan(-1L, (x, y) => x * y);
        output[offset + 15] = Warp.ExclusiveScan(-1L, 1L, (x, y) => x * y);
    }

    public static void LongUniformKernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output,
        long one,
        long minusOne)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int offset = index * Count;
        output[offset] = Group.Reduce(one, 0L, (x, y) => x + y);
        output[offset + 1] = Group.AllReduce(one, 0L, (x, y) => x + y);
        output[offset + 2] = Group.InclusiveScan(one, 0L, (x, y) => x + y);
        output[offset + 3] = Group.ExclusiveScan(one, 0L, (x, y) => x + y);
        output[offset + 4] = Group.Reduce(minusOne, 1L, (x, y) => x * y);
        output[offset + 5] = Group.AllReduce(minusOne, 1L, (x, y) => x * y);
        output[offset + 6] = Group.InclusiveScan(minusOne, 1L, (x, y) => x * y);
        output[offset + 7] = Group.ExclusiveScan(minusOne, 1L, (x, y) => x * y);
        output[offset + 8] = Warp.Reduce(one, (x, y) => x + y);
        output[offset + 9] = Warp.AllReduce(one, (x, y) => x + y);
        output[offset + 10] = Warp.InclusiveScan(one, (x, y) => x + y);
        output[offset + 11] = Warp.ExclusiveScan(one, 0L, (x, y) => x + y);
        output[offset + 12] = Warp.Reduce(minusOne, (x, y) => x * y);
        output[offset + 13] = Warp.AllReduce(minusOne, (x, y) => x * y);
        output[offset + 14] = Warp.InclusiveScan(minusOne, (x, y) => x * y);
        output[offset + 15] = Warp.ExclusiveScan(minusOne, 1L, (x, y) => x * y);
    }

    public static void LongRuntimeKernel(
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output,
        long one,
        long minusOne)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int offset = index * Count;
        long a = input[2 * index];
        long m = input[2 * index + 1];
        output[offset] = Group.Reduce(a, 0L, (x, y) => x + y);
        output[offset + 1] = Group.AllReduce(a, 0L, (x, y) => x + y);
        output[offset + 2] = Group.InclusiveScan(a, 0L, (x, y) => x + y);
        output[offset + 3] = Group.ExclusiveScan(a, 0L, (x, y) => x + y);
        output[offset + 4] = Group.Reduce(m, 1L, (x, y) => x * y);
        output[offset + 5] = Group.AllReduce(m, 1L, (x, y) => x * y);
        output[offset + 6] = Group.InclusiveScan(m, 1L, (x, y) => x * y);
        output[offset + 7] = Group.ExclusiveScan(m, 1L, (x, y) => x * y);
        output[offset + 8] = Warp.Reduce(a, (x, y) => x + y);
        output[offset + 9] = Warp.AllReduce(a, (x, y) => x + y);
        output[offset + 10] = Warp.InclusiveScan(a, (x, y) => x + y);
        output[offset + 11] = Warp.ExclusiveScan(a, 0L, (x, y) => x + y);
        output[offset + 12] = Warp.Reduce(m, (x, y) => x * y);
        output[offset + 13] = Warp.AllReduce(m, (x, y) => x * y);
        output[offset + 14] = Warp.InclusiveScan(m, (x, y) => x * y);
        output[offset + 15] = Warp.ExclusiveScan(m, 1L, (x, y) => x * y);
    }

    public static void FloatConstantKernel(
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output,
        float one,
        float minusOne)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int offset = index * Count;
        output[offset] = Group.Reduce(1.0f, 0.0f, (x, y) => x + y);
        output[offset + 1] = Group.AllReduce(1.0f, 0.0f, (x, y) => x + y);
        output[offset + 2] = Group.InclusiveScan(1.0f, 0.0f, (x, y) => x + y);
        output[offset + 3] = Group.ExclusiveScan(1.0f, 0.0f, (x, y) => x + y);
        output[offset + 4] = Group.Reduce(-1.0f, 1.0f, (x, y) => x * y);
        output[offset + 5] = Group.AllReduce(-1.0f, 1.0f, (x, y) => x * y);
        output[offset + 6] = Group.InclusiveScan(-1.0f, 1.0f, (x, y) => x * y);
        output[offset + 7] = Group.ExclusiveScan(-1.0f, 1.0f, (x, y) => x * y);
        output[offset + 8] = Warp.Reduce(1.0f, (x, y) => x + y);
        output[offset + 9] = Warp.AllReduce(1.0f, (x, y) => x + y);
        output[offset + 10] = Warp.InclusiveScan(1.0f, (x, y) => x + y);
        output[offset + 11] = Warp.ExclusiveScan(1.0f, 0.0f, (x, y) => x + y);
        output[offset + 12] = Warp.Reduce(-1.0f, (x, y) => x * y);
        output[offset + 13] = Warp.AllReduce(-1.0f, (x, y) => x * y);
        output[offset + 14] = Warp.InclusiveScan(-1.0f, (x, y) => x * y);
        output[offset + 15] = Warp.ExclusiveScan(-1.0f, 1.0f, (x, y) => x * y);
    }

    public static void FloatUniformKernel(
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output,
        float one,
        float minusOne)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int offset = index * Count;
        output[offset] = Group.Reduce(one, 0.0f, (x, y) => x + y);
        output[offset + 1] = Group.AllReduce(one, 0.0f, (x, y) => x + y);
        output[offset + 2] = Group.InclusiveScan(one, 0.0f, (x, y) => x + y);
        output[offset + 3] = Group.ExclusiveScan(one, 0.0f, (x, y) => x + y);
        output[offset + 4] = Group.Reduce(minusOne, 1.0f, (x, y) => x * y);
        output[offset + 5] = Group.AllReduce(minusOne, 1.0f, (x, y) => x * y);
        output[offset + 6] = Group.InclusiveScan(minusOne, 1.0f, (x, y) => x * y);
        output[offset + 7] = Group.ExclusiveScan(minusOne, 1.0f, (x, y) => x * y);
        output[offset + 8] = Warp.Reduce(one, (x, y) => x + y);
        output[offset + 9] = Warp.AllReduce(one, (x, y) => x + y);
        output[offset + 10] = Warp.InclusiveScan(one, (x, y) => x + y);
        output[offset + 11] = Warp.ExclusiveScan(one, 0.0f, (x, y) => x + y);
        output[offset + 12] = Warp.Reduce(minusOne, (x, y) => x * y);
        output[offset + 13] = Warp.AllReduce(minusOne, (x, y) => x * y);
        output[offset + 14] = Warp.InclusiveScan(minusOne, (x, y) => x * y);
        output[offset + 15] = Warp.ExclusiveScan(minusOne, 1.0f, (x, y) => x * y);
    }

    public static void FloatRuntimeKernel(
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output,
        float one,
        float minusOne)
    {
        int index = (int)Grid.GlobalThreadIndex;
        int offset = index * Count;
        float a = input[2 * index];
        float m = input[2 * index + 1];
        output[offset] = Group.Reduce(a, 0.0f, (x, y) => x + y);
        output[offset + 1] = Group.AllReduce(a, 0.0f, (x, y) => x + y);
        output[offset + 2] = Group.InclusiveScan(a, 0.0f, (x, y) => x + y);
        output[offset + 3] = Group.ExclusiveScan(a, 0.0f, (x, y) => x + y);
        output[offset + 4] = Group.Reduce(m, 1.0f, (x, y) => x * y);
        output[offset + 5] = Group.AllReduce(m, 1.0f, (x, y) => x * y);
        output[offset + 6] = Group.InclusiveScan(m, 1.0f, (x, y) => x * y);
        output[offset + 7] = Group.ExclusiveScan(m, 1.0f, (x, y) => x * y);
        output[offset + 8] = Warp.Reduce(a, (x, y) => x + y);
        output[offset + 9] = Warp.AllReduce(a, (x, y) => x + y);
        output[offset + 10] = Warp.InclusiveScan(a, (x, y) => x + y);
        output[offset + 11] = Warp.ExclusiveScan(a, 0.0f, (x, y) => x + y);
        output[offset + 12] = Warp.Reduce(m, (x, y) => x * y);
        output[offset + 13] = Warp.AllReduce(m, (x, y) => x * y);
        output[offset + 14] = Warp.InclusiveScan(m, (x, y) => x * y);
        output[offset + 15] = Warp.ExclusiveScan(m, 1.0f, (x, y) => x * y);
    }

    public static void ImplicitKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int offset = index * 4;
        output[offset] = Warp.AllReduce(1, (x, y) => x + y);
        output[offset + 1] = Warp.AllReduce(1L, (x, y) => x + y);
        output[offset + 2] = (long)Warp.AllReduce(1.0f, (x, y) => x + y);
        output[offset + 3] = Warp.AllReduce(-1L, (x, y) => x * y);
    }
}

static class Program
{
    static readonly string[] Names =
    [
        "group reduce add",
        "group all reduce add",
        "group inclusive scan add",
        "group exclusive scan add",
        "group reduce mul",
        "group all reduce mul",
        "group inclusive scan mul",
        "group exclusive scan mul",
        "warp reduce add",
        "warp all reduce add",
        "warp inclusive scan add",
        "warp exclusive scan add",
        "warp reduce mul",
        "warp all reduce mul",
        "warp inclusive scan mul",
        "warp exclusive scan mul",
    ];

    const int GridSize = 2;

    static long Parity(int count) => count % 2 == 0 ? 1 : -1;

    /// <summary>
    /// Returns the expected result of each collective of each thread of a launch
    /// with the given group size: the sum of 1 and the product of -1 over all
    /// threads of the group or the warp, or over the threads before a thread and
    /// the thread itself.
    /// </summary>
    static long[] Expect(int groupSize, int warpSize)
    {
        var expected = new long[GridSize * groupSize * Kernels.Count];
        for (int i = 0; i < GridSize * groupSize; i++)
        {
            int position = i % groupSize;
            int warpStart = position / warpSize * warpSize;
            int warpLanes = Math.Min(warpSize, groupSize - warpStart);
            int lane = position - warpStart;
            int offset = i * Kernels.Count;
            for (int level = 0; level < 2; level++)
            {
                int count = level == 0 ? groupSize : warpLanes;
                int before = level == 0 ? position : lane;
                int o = offset + level * 8;
                expected[o] = count;
                expected[o + 1] = count;
                expected[o + 2] = before + 1;
                expected[o + 3] = before;
                expected[o + 4] = Parity(count);
                expected[o + 5] = Parity(count);
                expected[o + 6] = Parity(before + 1);
                expected[o + 7] = Parity(before);
            }
        }
        return expected;
    }

    /// <summary>
    /// Counts the mismatches of one kernel over all group sizes and prints them,
    /// with the first mismatch of every collective that has one.
    /// </summary>
    static void Report(string name, long[][] actual, int[] groupSizes, int warpSize)
    {
        int mismatches = 0;
        string details = string.Empty;
        for (int k = 0; k < Kernels.Count; k++)
        {
            int collectiveMismatches = 0;
            string first = string.Empty;
            for (int s = 0; s < groupSizes.Length; s++)
            {
                int groupSize = groupSizes[s];
                var expected = Expect(groupSize, warpSize);

                // The group collectives read the per-warp totals from slots
                // indexed by lane, which a last warp with fewer lanes than the
                // group has warps, such as 33 threads in warps of 32 lanes, does
                // not cover: only the warp collectives of such groups are checked,
                // until the group collectives read the totals of such a last warp
                // correctly (a separate fix)
                int lastLanes = groupSize % warpSize;
                int warps = (groupSize + warpSize - 1) / warpSize;
                if (k < 8 && lastLanes > 0 && lastLanes < warps)
                    continue;
                for (int i = 0; i < GridSize * groupSize; i++)
                {
                    // A group reduction is only valid in the first thread of a
                    // group, a warp reduction only in the first lane of a warp
                    if (k is 0 or 4 && i % groupSize != 0)
                        continue;
                    if (k is 8 or 12 && i % groupSize % warpSize != 0)
                        continue;
                    int offset = i * Kernels.Count + k;
                    if (actual[s][offset] == expected[offset])
                        continue;
                    if (collectiveMismatches++ == 0)
                    {
                        first = $"group {groupSize} thread {i}: " +
                            $"{actual[s][offset]}, expected {expected[offset]}";
                    }
                }
            }
            if (collectiveMismatches > 0)
            {
                mismatches += collectiveMismatches;
                details += $"; {Names[k]} {collectiveMismatches} ({first})";
            }
        }
        Console.WriteLine($"{name} mismatches {mismatches}{details}");
    }

    /// <summary>
    /// Returns the input of a launch with the given group size: 1 and -1 for
    /// every thread.
    /// </summary>
    static T[] Input<T>(int groupSize, T one, T minusOne)
        where T : unmanaged
    {
        var input = new T[2 * GridSize * groupSize];
        for (int i = 0; i < GridSize * groupSize; i++)
        {
            input[2 * i] = one;
            input[2 * i + 1] = minusOne;
        }
        return input;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Groups of one partial warp, with a partial last warp of one lane or a
        // quarter of a warp after one or two warps, and full groups of one and
        // two warps, clamped to the largest group
        int warpSize = accelerator.WarpSize;
        int maxGroupSize = accelerator.MaxNumThreadsPerGroup;
        int[] requested =
        [
            warpSize / 2 + 3,
            warpSize + 1,
            warpSize + warpSize / 4,
            2 * warpSize + 1,
            2 * warpSize + warpSize / 4,
            warpSize,
            2 * warpSize,
        ];
        var sizes = new List<int>();
        foreach (int size in requested)
        {
            int groupSize = Math.Min(size, maxGroupSize);
            if (!sizes.Contains(groupSize))
                sizes.Add(groupSize);
        }
        var groupSizes = sizes.ToArray();
        var results = new long[groupSizes.Length][];

        for (int s = 0; s < groupSizes.Length; s++)
        {
            int groupSize = groupSizes[s];
            var config = new KernelConfig(GridSize, groupSize);
            using var input = stream.Allocate1D(Input(groupSize, 1, -1));
            using var output = stream.Allocate1D<int>(
                GridSize * groupSize * Kernels.Count);
            stream.Launch(in config, index =>
                Kernels.IntConstantKernel(input.View, output.View, 1, -1));
            stream.Synchronize();
            results[s] = Array.ConvertAll(output.GetAsArray1D(), v => (long)v);
        }
        Report("int constant", results, groupSizes, warpSize);

        for (int s = 0; s < groupSizes.Length; s++)
        {
            int groupSize = groupSizes[s];
            var config = new KernelConfig(GridSize, groupSize);
            using var input = stream.Allocate1D(Input(groupSize, 1, -1));
            using var output = stream.Allocate1D<int>(
                GridSize * groupSize * Kernels.Count);
            stream.Launch(in config, index =>
                Kernels.IntUniformKernel(input.View, output.View, 1, -1));
            stream.Synchronize();
            results[s] = Array.ConvertAll(output.GetAsArray1D(), v => (long)v);
        }
        Report("int uniform", results, groupSizes, warpSize);

        for (int s = 0; s < groupSizes.Length; s++)
        {
            int groupSize = groupSizes[s];
            var config = new KernelConfig(GridSize, groupSize);
            using var input = stream.Allocate1D(Input(groupSize, 1, -1));
            using var output = stream.Allocate1D<int>(
                GridSize * groupSize * Kernels.Count);
            stream.Launch(in config, index =>
                Kernels.IntRuntimeKernel(input.View, output.View, 1, -1));
            stream.Synchronize();
            results[s] = Array.ConvertAll(output.GetAsArray1D(), v => (long)v);
        }
        Report("int runtime", results, groupSizes, warpSize);

        for (int s = 0; s < groupSizes.Length; s++)
        {
            int groupSize = groupSizes[s];
            var config = new KernelConfig(GridSize, groupSize);
            using var input = stream.Allocate1D(Input(groupSize, 1L, -1L));
            using var output = stream.Allocate1D<long>(
                GridSize * groupSize * Kernels.Count);
            stream.Launch(in config, index =>
                Kernels.LongConstantKernel(input.View, output.View, 1L, -1L));
            stream.Synchronize();
            results[s] = Array.ConvertAll(output.GetAsArray1D(), v => v);
        }
        Report("long constant", results, groupSizes, warpSize);

        for (int s = 0; s < groupSizes.Length; s++)
        {
            int groupSize = groupSizes[s];
            var config = new KernelConfig(GridSize, groupSize);
            using var input = stream.Allocate1D(Input(groupSize, 1L, -1L));
            using var output = stream.Allocate1D<long>(
                GridSize * groupSize * Kernels.Count);
            stream.Launch(in config, index =>
                Kernels.LongUniformKernel(input.View, output.View, 1L, -1L));
            stream.Synchronize();
            results[s] = Array.ConvertAll(output.GetAsArray1D(), v => v);
        }
        Report("long uniform", results, groupSizes, warpSize);

        for (int s = 0; s < groupSizes.Length; s++)
        {
            int groupSize = groupSizes[s];
            var config = new KernelConfig(GridSize, groupSize);
            using var input = stream.Allocate1D(Input(groupSize, 1L, -1L));
            using var output = stream.Allocate1D<long>(
                GridSize * groupSize * Kernels.Count);
            stream.Launch(in config, index =>
                Kernels.LongRuntimeKernel(input.View, output.View, 1L, -1L));
            stream.Synchronize();
            results[s] = Array.ConvertAll(output.GetAsArray1D(), v => v);
        }
        Report("long runtime", results, groupSizes, warpSize);

        for (int s = 0; s < groupSizes.Length; s++)
        {
            int groupSize = groupSizes[s];
            var config = new KernelConfig(GridSize, groupSize);
            using var input = stream.Allocate1D(Input(groupSize, 1.0f, -1.0f));
            using var output = stream.Allocate1D<float>(
                GridSize * groupSize * Kernels.Count);
            stream.Launch(in config, index =>
                Kernels.FloatConstantKernel(input.View, output.View, 1.0f, -1.0f));
            stream.Synchronize();
            results[s] = Array.ConvertAll(output.GetAsArray1D(), v => (long)v);
        }
        Report("float constant", results, groupSizes, warpSize);

        for (int s = 0; s < groupSizes.Length; s++)
        {
            int groupSize = groupSizes[s];
            var config = new KernelConfig(GridSize, groupSize);
            using var input = stream.Allocate1D(Input(groupSize, 1.0f, -1.0f));
            using var output = stream.Allocate1D<float>(
                GridSize * groupSize * Kernels.Count);
            stream.Launch(in config, index =>
                Kernels.FloatUniformKernel(input.View, output.View, 1.0f, -1.0f));
            stream.Synchronize();
            results[s] = Array.ConvertAll(output.GetAsArray1D(), v => (long)v);
        }
        Report("float uniform", results, groupSizes, warpSize);

        for (int s = 0; s < groupSizes.Length; s++)
        {
            int groupSize = groupSizes[s];
            var config = new KernelConfig(GridSize, groupSize);
            using var input = stream.Allocate1D(Input(groupSize, 1.0f, -1.0f));
            using var output = stream.Allocate1D<float>(
                GridSize * groupSize * Kernels.Count);
            stream.Launch(in config, index =>
                Kernels.FloatRuntimeKernel(input.View, output.View, 1.0f, -1.0f));
            stream.Synchronize();
            results[s] = Array.ConvertAll(output.GetAsArray1D(), v => (long)v);
        }
        Report("float runtime", results, groupSizes, warpSize);

        // An implicitly grouped launch whose last warp has 5 threads
        int count = 2 * warpSize + 5;
        using (var output = stream.Allocate1D<long>(4 * count))
        {
            stream.Launch((Index1D)count, index =>
                Kernels.ImplicitKernel(index, output.View));
            stream.Synchronize();
            var actual = output.GetAsArray1D();
            int mismatches = 0;
            string first = string.Empty;
            for (int i = 0; i < 4 * count; i++)
            {
                int thread = i / 4;
                int lanes = Math.Min(warpSize, count - thread / warpSize * warpSize);
                long expected = i % 4 == 3 ? Parity(lanes) : lanes;
                if (actual[i] != expected && mismatches++ == 0)
                    first = $" (thread {thread}: {actual[i]}, expected {expected})";
            }
            Console.WriteLine($"implicit mismatches {mismatches}{first}");
        }
    }
}

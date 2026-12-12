// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectivesImplicitPartialGroupAll.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupCollectivesImplicitPartialGroupAll
// Group reductions, exclusive and inclusive scans, radix sorts, predicate
// barriers and all-reduces in a loop of two calls from one call site in a helper
// that is not inlined, in implicitly grouped 1D and 2D launches whose extent is
// no multiple of the group size, so that the last group of a row has fewer
// threads than the others. The kernels report the row, the group and the index
// in the group of every thread, and the host combines the inputs of the threads
// of each group, so the test holds for any group size the accelerator picks.
// Expected output: one "extent N: reduce 0 exclusive 0 exclusivemax 0
// inclusivemax 0 sort 0 and 0 or 0 helper 0" line per 1D extent and one
// "extent WxH: min 0 exclusive 0 helper 0" line per 2D extent.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 10;
    public const int Count2D = 6;

    static int Add(int first, int second) => first + second;

    /// <summary>
    /// Two all-reduces of a minimum from one call site.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int MinLoop(int value)
    {
        int x = value;
        for (int i = 0; i < 2; ++i)
            x = Group.AllReduce(x * 3 + i - Group.Index % 5, int.MaxValue, XMath.Min);
        return x;
    }

    public static void GroupCollectivesImplicitAllKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int v = input[index];
        int o = index * Count;
        output[o] = Group.Reduce(v, 0, Add);
        output[o + 1] = Group.ExclusiveScan(v, 0, Add);
        output[o + 2] = Group.ExclusiveScan(v, int.MinValue, XMath.Max);
        output[o + 3] = Group.InclusiveScan(v, int.MinValue, XMath.Max);
        output[o + 4] = Group.RadixSort<int, AscendingInt32>(v);
        output[o + 5] = Group.BarrierAnd(v != 7) ? 1 : 0;
        output[o + 6] = Group.BarrierOr(v == 7) ? 1 : 0;
        output[o + 7] = MinLoop(v);
        output[o + 8] = (int)Grid.Index;
        output[o + 9] = Group.Index;
    }

    public static void GroupCollectivesImplicit2DKernel(
        Index2D index,
        int width,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index.Y * width + index.X;
        int v = input[i];
        int o = i * Count2D;
        output[o] = Group.AllReduce(v, int.MaxValue, XMath.Min);
        output[o + 1] = Group.ExclusiveScan(v, 0, Add);
        output[o + 2] = MinLoop(v);
        output[o + 3] = index.Y;
        output[o + 4] = (int)Grid.Index;
        output[o + 5] = Group.Index;
    }
}

static class Program
{
    static int GetInput(int i) => (i * 37 + i / 7) % 101 - 50;

    /// <summary>
    /// Returns the result of <c>MinLoop</c> for the threads of a group.
    /// </summary>
    static int MinLoop(int[] inputs)
    {
        int[] x = (int[])inputs.Clone();
        for (int i = 0; i < 2; ++i)
        {
            int min = int.MaxValue;
            for (int t = 0; t < x.Length; ++t)
                min = Math.Min(min, x[t] * 3 + i - t % 5);
            Array.Fill(x, min);
        }
        return x[0];
    }

    /// <summary>
    /// Returns the threads of every group, ordered by their index in the group.
    /// The groups are keyed by the group index, and by the row too if two threads
    /// report the same group and index in the group: the groups of a 2D launch
    /// lie in one row each if the grid index counts the groups along X.
    /// </summary>
    static SortedDictionary<(int, int), SortedDictionary<int, int>> GetGroups(
        int[] r, int count, int numThreads, int row, int group, int thread)
    {
        var positions = new HashSet<(int, int)>();
        for (int i = 0; i < numThreads; ++i)
            positions.Add((r[i * count + group], r[i * count + thread]));
        bool rows = row >= 0 && positions.Count < numThreads;

        var groups = new SortedDictionary<(int, int), SortedDictionary<int, int>>();
        for (int i = 0; i < numThreads; ++i)
        {
            var key = (rows ? r[i * count + row] : 0, r[i * count + group]);
            if (!groups.TryGetValue(key, out var threads))
                groups.Add(key, threads = new SortedDictionary<int, int>());
            threads[r[i * count + thread]] = i;
        }
        return groups;
    }

    static void Run(AcceleratorStream stream, int extent)
    {
        var inputData = new int[extent];
        for (int i = 0; i < extent; ++i)
            inputData[i] = GetInput(i);

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(extent * Kernels.Count);
        stream.Launch(extent, index =>
            Kernels.GroupCollectivesImplicitAllKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        int reduce = 0, exclusive = 0, exclusiveMax = 0, inclusiveMax = 0;
        int sort = 0, and = 0, or = 0, helper = 0;
        foreach (var threads in GetGroups(r, Kernels.Count, extent, -1, 8, 9).Values)
        {
            var values = new List<int>();
            foreach (int i in threads.Values) values.Add(inputData[i]);
            var sorted = values.ToArray();
            Array.Sort(sorted);
            int sum = 0;
            foreach (int v in values) sum += v;
            int all = values.TrueForAll(v => v != 7) ? 1 : 0;
            int any = values.Exists(v => v == 7) ? 1 : 0;
            int minLoop = MinLoop(values.ToArray());

            int k = 0, prefix = 0, max = int.MinValue;
            foreach (var (t, i) in threads)
            {
                int o = i * Kernels.Count;
                if (t == 0 && r[o] != sum) ++reduce;
                if (r[o + 1] != prefix) ++exclusive;
                if (r[o + 2] != max) ++exclusiveMax;
                prefix += inputData[i];
                max = Math.Max(max, inputData[i]);
                if (r[o + 3] != max) ++inclusiveMax;
                if (r[o + 4] != sorted[k]) ++sort;
                if (r[o + 5] != all) ++and;
                if (r[o + 6] != any) ++or;
                if (r[o + 7] != minLoop) ++helper;
                ++k;
            }
        }
        Console.WriteLine(
            $"extent {extent}: reduce {reduce} exclusive {exclusive} " +
            $"exclusivemax {exclusiveMax} inclusivemax {inclusiveMax} sort {sort} " +
            $"and {and} or {or} helper {helper}");
    }

    static void Run2D(AcceleratorStream stream, int width, int height)
    {
        int numThreads = width * height;
        var inputData = new int[numThreads];
        for (int i = 0; i < numThreads; ++i)
            inputData[i] = GetInput(i);

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(numThreads * Kernels.Count2D);
        stream.Launch(new Index2D(width, height), index =>
            Kernels.GroupCollectivesImplicit2DKernel(
                index, width, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        int minimum = 0, exclusive = 0, helper = 0;
        foreach (var threads in GetGroups(r, Kernels.Count2D, numThreads, 3, 4, 5).Values)
        {
            var values = new List<int>();
            foreach (int i in threads.Values) values.Add(inputData[i]);
            int min = int.MaxValue;
            foreach (int v in values) min = Math.Min(min, v);
            int minLoop = MinLoop(values.ToArray());

            int prefix = 0;
            foreach (int i in threads.Values)
            {
                int o = i * Kernels.Count2D;
                if (r[o] != min) ++minimum;
                if (r[o + 1] != prefix) ++exclusive;
                if (r[o + 2] != minLoop) ++helper;
                prefix += inputData[i];
            }
        }
        Console.WriteLine(
            $"extent {width}x{height}: min {minimum} exclusive {exclusive} helper {helper}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        Run(stream, 37);
        Run(stream, 3 * 1024 + 37);
        Run(stream, 5 * 1024 + 997);
        Run2D(stream, 37, 3);
        Run2D(stream, 1024 + 77, 2);
    }
}

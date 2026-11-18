// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupRadixSortPartialWarps.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupRadixSortPartialWarps
// Group.RadixSort over groups whose last warp has fewer lanes than the group
// has warps (for example 33 threads with 32-lane warps), over groups of full
// warps, and over every group size up to the maximum group size of the
// device. Sorts distinct values ascending and descending, values with many
// duplicates, and repeats a sort in a loop whose trip count is a kernel
// parameter. Group sizes are clamped to the maximum group size of the device.
// Expected output: one "group N: ascending 0 descending 0 duplicates 0
// loop 0" line per group size, the same line for the groups of full warps,
// and "all sizes: wrong 0".

using System;
using System.Collections.Generic;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Kernels
{
    public static void GroupRadixSortPartialWarpsKernel(
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int iterations)
    {
        int global = (int)Grid.GlobalThreadIndex;
        int v = input[global];
        int o = global * 4;
        output[o] = Group.RadixSort<int, AscendingInt32>(v);
        output[o + 1] = Group.RadixSort<int, DescendingInt32>(v);
        output[o + 2] = Group.RadixSort<int, AscendingInt32>(v % 5);

        int sum = 0;
        for (int k = 0; k < iterations; ++k)
        {
            int sorted = Group.RadixSort<int, AscendingInt32>(v ^ (k * 0x01234567));
            sum += sorted * (k + 1);
        }
        output[o + 3] = sum;
    }
}

static class Program
{
    const int GridSize = 3;
    const int Iterations = 4;

    static int[] SortedGroup(int[] data, int start, int size, Func<int, int> map)
    {
        var values = new int[size];
        for (int i = 0; i < size; ++i)
            values[i] = map(data[start + i]);
        Array.Sort(values);
        return values;
    }

    // Returns the number of wrong threads of every column
    static int[] Run(AcceleratorStream stream, int groupSize)
    {
        int total = GridSize * groupSize;
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = (int)((i * 2654435761L) % 100003) - 50000;

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(total * 4);
        int iterations = Iterations;
        stream.Launch(new KernelConfig(GridSize, groupSize), index =>
            Kernels.GroupRadixSortPartialWarpsKernel(
                input.View,
                output.View,
                iterations));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        var wrong = new int[4];
        for (int group = 0; group < GridSize; ++group)
        {
            int start = group * groupSize;
            var ascending = SortedGroup(inputData, start, groupSize, v => v);
            var duplicates = SortedGroup(inputData, start, groupSize, v => v % 5);
            var loop = new int[groupSize];
            for (int k = 0; k < Iterations; ++k)
            {
                int mask = k * 0x01234567;
                var sorted = SortedGroup(inputData, start, groupSize, v => v ^ mask);
                for (int i = 0; i < groupSize; ++i)
                    loop[i] += sorted[i] * (k + 1);
            }

            for (int i = 0; i < groupSize; ++i)
            {
                int t = (start + i) * 4;
                if (r[t] != ascending[i]) ++wrong[0];
                if (r[t + 1] != ascending[groupSize - 1 - i]) ++wrong[1];
                if (r[t + 2] != duplicates[i]) ++wrong[2];
                if (r[t + 3] != loop[i]) ++wrong[3];
            }
        }
        return wrong;
    }

    static void Print(string name, int[] wrong) =>
        Console.WriteLine(
            $"{name}: ascending {wrong[0]} descending {wrong[1]} " +
            $"duplicates {wrong[2]} loop {wrong[3]}");

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int warpSize = accelerator.WarpSize;
        int maxGroupSize = Math.Min(accelerator.MaxNumThreadsPerGroup, 1024);

        // Groups whose last warp is short on 32-lane warps
        foreach (int size in new[] { 33, 65, 97, 130 })
            Print($"group {size}", Run(stream, Math.Min(size, maxGroupSize)));

        // Groups of full warps
        var fullSizes = new SortedSet<int>
        {
            warpSize,
            2 * warpSize,
            4 * warpSize,
            maxGroupSize / warpSize * warpSize,
        };
        var fullWrong = new int[4];
        foreach (int size in fullSizes)
        {
            if (size < 1 || size > maxGroupSize)
                continue;
            var wrong = Run(stream, size);
            for (int i = 0; i < wrong.Length; ++i)
                fullWrong[i] += wrong[i];
        }
        Print("full warps", fullWrong);

        // Every group size up to the maximum: the number of wrong sizes
        int wrongSizes = 0;
        for (int size = 1; size <= maxGroupSize; ++size)
        {
            var wrong = Run(stream, size);
            if (wrong[0] + wrong[1] + wrong[2] + wrong[3] > 0)
                ++wrongSizes;
        }
        Console.WriteLine($"all sizes: wrong {wrongSizes}");
    }
}

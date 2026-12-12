// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectivesImplicitPartialGroup.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupCollectivesImplicitPartialGroup
// Group all-reduces (sum and minimum), scans and predicate barriers in
// implicitly grouped launches
// whose extent is no multiple of the group size, so that the last group has
// fewer threads than the others, alone and in a loop of 8 calls from one call
// site. The kernel reports the group and the index in the group of every
// thread, and the host combines the inputs of the threads of each group, so
// the test holds for any group size the accelerator picks.
// Expected output: one "extent N: all 0 min 0 inclusive 0 popcount 0 loop 0"
// line per extent.

using System;
using System.Collections.Generic;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 7;

    static int Add(int first, int second) => first + second;

    public static void GroupCollectivesImplicitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int v = input[index];
        int o = index * Count;
        output[o] = Group.AllReduce(v, 0, Add);
        output[o + 1] = Group.InclusiveScan(v, 0, Add);
        output[o + 2] = Group.BarrierPopCount((v & 3) == 0);
        int x = v;
        for (int i = 0; i < 8; ++i)
            x = Group.AllReduce(x, 0, Add) % 1000 + i;
        output[o + 3] = x;
        output[o + 4] = (int)Grid.Index;
        output[o + 5] = Group.Index;
        output[o + 6] = Group.AllReduce(v + 100, int.MaxValue, XMath.Min);
    }
}

static class Program
{
    static void Run(AcceleratorStream stream, int extent)
    {
        var inputData = new int[extent];
        for (int i = 0; i < extent; ++i)
            inputData[i] = (i * 37 + i / 7) % 101 - 50;

        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(extent * Kernels.Count);
        stream.Launch(extent, index =>
            Kernels.GroupCollectivesImplicitKernel(index, input.View, output.View));
        stream.Synchronize();
        var r = output.GetAsArray1D();

        // The threads of every group, ordered by their index in the group
        var groups = new SortedDictionary<int, SortedDictionary<int, int>>();
        for (int i = 0; i < extent; ++i)
        {
            int group = r[i * Kernels.Count + 4];
            if (!groups.TryGetValue(group, out var threads))
                groups.Add(group, threads = new SortedDictionary<int, int>());
            threads[r[i * Kernels.Count + 5]] = i;
        }

        int all = 0, minimum = 0, inclusive = 0, popCount = 0, loop = 0;
        foreach (var threads in groups.Values)
        {
            int sum = 0, count = 0, min = int.MaxValue;
            foreach (int i in threads.Values)
            {
                sum += inputData[i];
                min = Math.Min(min, inputData[i] + 100);
                if ((inputData[i] & 3) == 0) ++count;
            }
            var x = new Dictionary<int, int>();
            foreach (int i in threads.Values) x[i] = inputData[i];
            for (int k = 0; k < 8; ++k)
            {
                int s = 0;
                foreach (int v in x.Values) s += v;
                foreach (int i in threads.Values) x[i] = s % 1000 + k;
            }

            int prefix = 0;
            foreach (int i in threads.Values)
            {
                prefix += inputData[i];
                if (r[i * Kernels.Count] != sum) ++all;
                if (r[i * Kernels.Count + 6] != min) ++minimum;
                if (r[i * Kernels.Count + 1] != prefix) ++inclusive;
                if (r[i * Kernels.Count + 2] != count) ++popCount;
                if (r[i * Kernels.Count + 3] != x[i]) ++loop;
            }
        }
        Console.WriteLine($"extent {extent}: all {all} min {minimum} inclusive {inclusive} popcount {popCount} loop {loop}");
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
    }
}

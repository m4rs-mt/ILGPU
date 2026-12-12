// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortKernelLimits.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: RadixSortKernelLimits (Metal, with AlgorithmKernelLimits.cs)
// Every algorithm kernel of the program is loaded again with a limit of 96 threads
// per group (three warps), below the limit of the device: the radix sort launches with
// groups that fit the loaded kernels, and lengths that end inside a chunk of 96 and
// inside a warp run every collective with all threads of a group.
// Expected output: max 96 auto 96, group 96, n <n> mismatches 0 (n = 1025, 100003),
// pairs mismatches 0

using System;
using System.Linq;
using ILGPU;
using ILGPU.Initialization;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = (MetalAccelerator)context
            .GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var kernels = AlgorithmKernelLimits.Limit(accelerator, 96);
        Console.WriteLine(
            $"max {kernels.Max(k => k.MaxNumThreadsPerGroup)} " +
            $"auto {kernels.Max(k => k.AutoGroupSize)}");

        using var groups = stream.Allocate1D<int>(1000);
        stream.Initialize(groups.View, index => Group.Dimension);
        stream.Synchronize();
        Console.WriteLine($"group {groups.GetAsArray1D().Max()}");

        foreach (int n in new[] { 1025, 100_003 })
        {
            var random = new System.Random(n);
            var keys = new uint[n];
            for (int i = 0; i < n; ++i)
            {
                keys[i] = i % 3 == 0
                    ? (uint)random.Next(8)
                    : (uint)random.NextInt64(0, 1L << 32);
            }
            using var buffer = stream.Allocate1D<uint>(n);
            buffer.View.CopyFromCPU(stream, keys);
            stream.RadixSort<uint, AscendingUInt32>(buffer.View);
            stream.Synchronize();
            var actual = buffer.GetAsArray1D();
            Array.Sort(keys);
            int mismatches = 0;
            for (int i = 0; i < n; ++i)
            {
                if (keys[i] != actual[i])
                    ++mismatches;
            }
            Console.WriteLine($"n {n} mismatches {mismatches}");
        }

        const int m = 100_003;
        var pairKeys = new short[m];
        var values = new int[m];
        var pairRandom = new System.Random(m);
        for (int i = 0; i < m; ++i)
        {
            pairKeys[i] = (short)pairRandom.Next(-64, 64);
            values[i] = i;
        }
        using var keyBuffer = stream.Allocate1D<short>(m);
        using var valueBuffer = stream.Allocate1D<int>(m);
        keyBuffer.View.CopyFromCPU(stream, pairKeys);
        valueBuffer.View.CopyFromCPU(stream, values);
        stream.RadixSortPairs<short, int, DescendingInt16>(
            keyBuffer.View,
            valueBuffer.View);
        stream.Synchronize();
        var sortedKeys = keyBuffer.GetAsArray1D();
        var sortedValues = valueBuffer.GetAsArray1D();
        var order = Enumerable.Range(0, m).OrderByDescending(i => pairKeys[i]).ToArray();
        int pairMismatches = 0;
        for (int i = 0; i < m; ++i)
        {
            if (sortedKeys[i] != pairKeys[order[i]] || sortedValues[i] != order[i])
                ++pairMismatches;
        }
        Console.WriteLine($"pairs mismatches {pairMismatches}");
    }
}

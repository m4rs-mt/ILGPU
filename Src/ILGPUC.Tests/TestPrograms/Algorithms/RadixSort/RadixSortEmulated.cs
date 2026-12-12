// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortEmulated.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: RadixSortEmulated (CPU, kernels compiled for 2 SIMD lanes)
// A CPU device that emulates groups of two threads runs every radix sort kernel with
// groups of two: each group walks a tile of 1024 elements in 512 chunks and the counter
// scan runs more segments than threads. RadixSort and RadixSortPairs give the results of
// the host.
// Expected output: group 2, n <n> mismatches 0 (n = 1, 1025, 5003),
// pairs mismatches 0

using System;
using System.Linq;
using ILGPU;
using ILGPU.Initialization;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.CPU(2));
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var groups = stream.Allocate1D<int>(100);
        stream.Initialize(groups.View, index => Group.Dimension);
        stream.Synchronize();
        Console.WriteLine($"group {groups.GetAsArray1D().Max()}");

        foreach (int n in new[] { 1, 1025, 5003 })
        {
            var random = new System.Random(n);
            var keys = new int[n];
            for (int i = 0; i < n; ++i)
            {
                keys[i] = i % 3 == 0
                    ? random.Next(-8, 8)
                    : random.Next(int.MinValue, int.MaxValue);
            }
            using var buffer = stream.Allocate1D<int>(n);
            buffer.View.CopyFromCPU(stream, keys);
            stream.RadixSort<int, DescendingInt32>(buffer.View);
            stream.Synchronize();
            var actual = buffer.GetAsArray1D();
            Array.Sort(keys);
            Array.Reverse(keys);
            int mismatches = 0;
            for (int i = 0; i < n; ++i)
            {
                if (keys[i] != actual[i])
                    ++mismatches;
            }
            Console.WriteLine($"n {n} mismatches {mismatches}");
        }

        const int m = 3001;
        var pairKeys = new ushort[m];
        var values = new int[m];
        var pairRandom = new System.Random(m);
        for (int i = 0; i < m; ++i)
        {
            pairKeys[i] = (ushort)pairRandom.Next(32);
            values[i] = i;
        }
        using var keyBuffer = stream.Allocate1D<ushort>(m);
        using var valueBuffer = stream.Allocate1D<int>(m);
        keyBuffer.View.CopyFromCPU(stream, pairKeys);
        valueBuffer.View.CopyFromCPU(stream, values);
        stream.RadixSortPairs<ushort, int, AscendingUInt16>(
            keyBuffer.View,
            valueBuffer.View);
        stream.Synchronize();
        var sortedKeys = keyBuffer.GetAsArray1D();
        var sortedValues = valueBuffer.GetAsArray1D();
        var order = Enumerable.Range(0, m).OrderBy(i => pairKeys[i]).ToArray();
        int pairMismatches = 0;
        for (int i = 0; i < m; ++i)
        {
            if (sortedKeys[i] != pairKeys[order[i]] || sortedValues[i] != order[i])
                ++pairMismatches;
        }
        Console.WriteLine($"pairs mismatches {pairMismatches}");
    }
}

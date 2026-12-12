// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortDoubleKeys.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: RadixSortDoubleKeys (backends with Float64)
// Sorts double keys in ascending and descending order with RadixSort and prints the
// mismatches against Array.Sort for lengths that end inside a warp, inside a tile and
// after many tiles.
// Expected output: "n <n> mismatches 0" for n in 1, 33, 1025, 100003.

using System;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Program
{
    static int Check(AcceleratorStream stream, double[] keys, bool descending)
    {
        using var buffer = stream.Allocate1D<double>(keys.Length);
        buffer.View.CopyFromCPU(stream, keys);
        if (descending)
            stream.RadixSort<double, DescendingDouble>(buffer.View);
        else
            stream.RadixSort<double, AscendingDouble>(buffer.View);
        stream.Synchronize();
        var actual = buffer.GetAsArray1D();
        var expected = (double[])keys.Clone();
        Array.Sort(expected);
        if (descending)
            Array.Reverse(expected);
        int mismatches = 0;
        for (int i = 0; i < expected.Length; ++i)
        {
            if (!expected[i].Equals(actual[i]))
                ++mismatches;
        }
        return mismatches;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        foreach (int n in new[] { 1, 33, 1025, 100_003 })
        {
            var random = new System.Random(n);
            var keys = new double[n];
            for (int i = 0; i < n; ++i)
            {
                keys[i] = i % 3 == 0
                    ? random.Next(-8, 8) * 0.25
                    : (random.NextDouble() - 0.5) * 1e300;
            }
            int mismatches = Check(stream, keys, false) + Check(stream, keys, true);
            Console.WriteLine($"n {n} mismatches {mismatches}");
        }
    }
}

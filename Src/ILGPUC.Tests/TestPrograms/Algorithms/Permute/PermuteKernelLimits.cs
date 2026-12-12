// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PermuteKernelLimits.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: PermuteKernelLimits (Metal, with AlgorithmKernelLimits.cs)
// Every algorithm kernel of the program (the key kernel of Permute and the kernels of
// its nested pairs sort) is loaded again with a limit of 96 threads per group, below
// the limit of the device and not a power of two: the launches choose group sizes that
// fit the loaded kernels, and the results are permutations, for lengths that end
// inside a group and inside a warp.
// Expected output: max 96 auto 96, then "n <n> dense True strided True" for n in
// 1000 and 100003.

using System;
using System.Linq;
using ILGPU;
using ILGPU.Permutation;
using ILGPU.Random;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;

static class Program
{
    static bool IsPermutation(int[] values, int n)
    {
        var seen = new bool[n];
        foreach (int value in values)
        {
            if (value < 0 || value >= n || seen[value])
                return false;
            seen[value] = true;
        }
        return values.Length == n;
    }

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

        foreach (int n in new[] { 1000, 100_003 })
        {
            var identity = Enumerable.Range(0, n).ToArray();
            using var dense = stream.Allocate1D<int>(n);
            dense.View.CopyFromCPU(stream, identity);
            stream.Permute<int, XorShift64Star>(dense.View);
            stream.Synchronize();
            bool denseOk = IsPermutation(dense.GetAsArray1D(), n);

            using var strided = stream.Allocate1D<int>(2L * n);
            var input = new int[2 * n];
            for (int i = 0; i < n; ++i)
            {
                input[2 * i] = i;
                input[2 * i + 1] = -1;
            }
            strided.View.CopyFromCPU(stream, input);
            stream.Permute<int, Stride1D.General, XorShift64Star>(
                new ArrayView1D<int, Stride1D.General>(
                    strided.View,
                    new LongIndex1D(n),
                    new Stride1D.General(2)));
            stream.Synchronize();
            var output = strided.GetAsArray1D();
            var permuted = new int[n];
            bool gapsKept = true;
            for (int i = 0; i < n; ++i)
            {
                gapsKept &= output[2 * i + 1] == -1;
                permuted[i] = output[2 * i];
            }
            bool stridedOk = gapsKept && IsPermutation(permuted, n);
            Console.WriteLine($"n {n} dense {denseOk} strided {stridedOk}");
        }
    }
}

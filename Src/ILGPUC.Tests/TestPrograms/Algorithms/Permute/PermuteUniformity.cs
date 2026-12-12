// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PermuteUniformity.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: PermuteUniformity (CPU)
// Permutes the identity of eight elements 2000 times and counts the position that
// element 0 ends up at. With uniform permutations every position is equally likely;
// a loose chi-square test (7 degrees of freedom, threshold 40, which a uniform
// permutation exceeds with a probability below 1e-6) rejects a strongly biased order.
// Expected output: runs 2000 permutations True uniform True

using System;
using ILGPU;
using ILGPU.Permutation;
using ILGPU.Random;
using ILGPU.Runtime;

static class Program
{
    static void Main()
    {
        const int n = 8;
        const int runs = 2000;
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using (var builder = stream.ConfigureTemporaryBuffers())
            builder.AddPermutationBuffer<int>(n);

        var identity = new int[n];
        for (int i = 0; i < n; ++i)
            identity[i] = i;
        var counts = new int[n];
        bool permutations = true;
        using var buffer = stream.Allocate1D<int>(n);
        for (int run = 0; run < runs; ++run)
        {
            buffer.View.CopyFromCPU(stream, identity);
            stream.Permute<int, XorShift64Star>(buffer.View);
            stream.Synchronize();
            var output = buffer.GetAsArray1D();
            var sorted = (int[])output.Clone();
            Array.Sort(sorted);
            permutations &= sorted.AsSpan().SequenceEqual(identity);
            ++counts[Array.IndexOf(output, 0)];
        }

        double expected = runs / (double)n;
        double chiSquare = 0.0;
        foreach (int count in counts)
            chiSquare += (count - expected) * (count - expected) / expected;
        Console.WriteLine($"runs {runs} permutations {permutations}");
        Console.WriteLine($"uniform {chiSquare < 40.0}");
        if (chiSquare >= 40.0)
        {
            Console.WriteLine(
                $"chi-square {chiSquare} counts {string.Join(' ', counts)}");
        }
    }
}

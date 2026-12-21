// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImmutableStaticArray.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ImmutableStaticArray
// A kernel reads a lookup table from a static readonly ImmutableArray. The table is
// inlined with its contents without any array mode.
// Expected output: one line per lane.

using System;
using System.Collections.Immutable;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static readonly ImmutableArray<int> Primes = [2, 3, 5, 7];

    public static void PrimesKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = Primes[index] * Primes.Length;
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var output = stream.Allocate1D<int>(4);
        var view = output.View;

        stream.Launch((Index1D)4, i => Kernels.PrimesKernel(i, view));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

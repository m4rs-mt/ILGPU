// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LargeStaticTableCopies.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LargeStaticTableCopies
// A table of 1,200,000 bytes whose element is passed by reference to a method that is
// not inlined, which the CPU copies for every SIMD lane. The copies of all lanes
// together are larger than the stack, so the CPU keeps them on the heap. The GPUs
// reject such copies at compile time.
// Expected output: one line per lane.

using System;
using System.Linq;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static readonly int[] Huge = Enumerable
        .Range(0, 300000)
        .Select(i => i * 2 + 1)
        .ToArray();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read(ref int element) => element + 1;

    public static void HugeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Read(ref Huge[(index + 1) * 1000]) + Huge[index * 7];
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var ints = stream.Allocate1D<int>(4);
        var intView = ints.View;
        stream.Launch((Index1D)4, i => Kernels.HugeKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticTablesIndexedAndPassed.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: StaticTablesIndexedAndPassed
// Kernels index a lookup table of a static array directly and pass the same table to
// a method that is not inlined, and a table and a local array of the kernel share a
// method. On CUDA and ROCm, the direct loads and the pointer view that the method
// receives use the same read-only data. The plain arrays need
// ArrayMode.InlineMutableStaticArrays.
// Expected output: one line per lane and kernel.

using System;
using System.Linq;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static readonly int[] Squares = Enumerable.Range(0, 100).Select(i => i * i).ToArray();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Sum(int[] values, int count)
    {
        int sum = 0;
        for (int i = 0; i < count; ++i)
            sum += values[i];
        return sum;
    }

    public static void IndexAndPassKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var table = Squares;
        output[index] = table[index + 10] + Sum(table, index + 3);
    }

    public static void SharedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var local = new int[4];
        for (int i = 0; i < local.Length; ++i)
            local[i] = 100 + index;
        output[index] = Sum(local, 1) + Sum(Squares, 2) + index * 2;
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

        using var ints = stream.Allocate1D<int>(4);
        var intView = ints.View;

        stream.Launch((Index1D)4, i => Kernels.IndexAndPassKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);

        stream.Launch((Index1D)4, i => Kernels.SharedKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);
    }
}

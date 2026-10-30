// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReturnedStaticTable.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ReturnedStaticTable
// A method that is not inlined loads a static array and returns it, so that the
// return type of the method and the table agree on every target: the kernel reads an
// element of the returned array and adds the thread index to it.
// Expected output: one line per lane.

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static readonly int[] Values = [1, 2, 3];

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int[] GetValues() => Values;

    public static void ReturnedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = GetValues()[1] + index;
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
        stream.Launch((Index1D)4, i => Kernels.ReturnedKernel(i, intView));
        stream.Synchronize();
        foreach (var v in ints.GetAsArray1D())
            Console.WriteLine(v);
    }
}

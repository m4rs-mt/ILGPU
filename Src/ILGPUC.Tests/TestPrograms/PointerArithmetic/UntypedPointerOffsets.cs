// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UntypedPointerOffsets.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: PointerArithmetic UntypedPointerOffsets
// Unsafe.Add<T> moves untyped pointers (void*) by elements of T, not by bytes.
// Expected output: 102 203 304 405

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    /// <summary>
    /// Untyped pointers to int and long elements moved by elements.
    /// </summary>
    public static void AddKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        void* p = Unsafe.AsPointer(ref ints[0]);
        void* q = Unsafe.AsPointer(ref longs[0]);
        int k = index.X;
        output[index] = *(int*)Unsafe.Add<int>(p, k + 1) +
            (int)*(long*)Unsafe.Add<long>(q, k);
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

        using var ints = stream.Allocate1D(new int[] { 1, 2, 3, 4, 5, 6, 7, 8 });
        using var longs = stream.Allocate1D(new long[] { 100, 200, 300, 400 });
        using var output = stream.Allocate1D<int>(4);
        stream.Launch((Index1D)4, index => Kernels.AddKernel(
            index, ints.View, longs.View, output.View));
        stream.Synchronize();
        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

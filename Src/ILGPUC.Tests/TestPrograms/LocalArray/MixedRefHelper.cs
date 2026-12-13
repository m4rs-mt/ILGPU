// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MixedRefHelper.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: LocalArray MixedRefHelper
// A reference to an element of a local array and a reference to an element of
// a view that pass through the same helper, or that a helper returns on
// different paths. Metal and OpenCL reject these programs, as their pointers
// can point to global and local memory. Thread t:
// - ArrayAndViewRefHelperKernel: stores 10 * t in output[t] and t in a local
//   array element, increments both through one helper, then adds the element
//   to output[t];
// - ArrayOrViewReturnRefKernel: stores 10 * t in output[t] and t in a local
//   array element, increments the element for even t and output[t] for odd t
//   through a returned reference, then adds the element to output[t].
// Expected output: 2 13 24 35, then 1 12 23 34

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Increment(ref int value) => value += 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static ref int ElementOrView(
        int[] values,
        ArrayView1D<int, Stride1D.Dense> view,
        int index)
    {
        if ((index & 1) == 0)
            return ref values[index & 3];
        return ref view[index];
    }

    public static void ArrayAndViewRefHelperKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X;
        output[index] = index.X * 10;
        Increment(ref local[index.X & 3]);
        Increment(ref output[index]);
        output[index] += local[index.X & 3];
    }

    public static void ArrayOrViewReturnRefKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[4];
        local[index.X & 3] = index.X;
        output[index] = index.X * 10;
        ElementOrView(local, output, index.X) += 1;
        output[index] += local[index.X & 3];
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

        using var both = stream.Allocate1D<int>(4);
        using var returned = stream.Allocate1D<int>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.ArrayAndViewRefHelperKernel(index, both.View));
        stream.Launch(
            (Index1D)4,
            index => Kernels.ArrayOrViewReturnRefKernel(index, returned.View));
        stream.Synchronize();

        foreach (var v in both.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in returned.GetAsArray1D())
            Console.WriteLine(v);
    }
}

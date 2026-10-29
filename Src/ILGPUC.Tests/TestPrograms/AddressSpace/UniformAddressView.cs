// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UniformAddressView.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: UniformAddressView
// The address of an element of a view is stored to and loaded from a view of nint
// addresses with a uniform index, which every thread reads through to the same
// element, and with the thread index.
// With 4 threads: input = [5, 6, 7, 8]; data[t] = input[0] + t (uniform index);
// data[t] = input[t] + 1 (thread index)
// Expected output: 5 6 7 8 / 6 7 8 9

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    public static void UniformIndexKernel(
        Index1D index,
        ArrayView1D<nint, Stride1D.Dense> addresses,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        addresses[0] = (nint)Unsafe.AsPointer(ref input[0]);
        data[index] = *(int*)addresses[0] + index.X;
    }

    public static void ThreadIndexKernel(
        Index1D index,
        ArrayView1D<nint, Stride1D.Dense> addresses,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        addresses[index] = (nint)Unsafe.AsPointer(ref input[index]);
        data[index] = *(int*)addresses[index] + 1;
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

        using var input = stream.Allocate1D<int>(4);
        input.View.CopyFromCPU(stream, new int[] { 5, 6, 7, 8 });
        using var buffer = stream.Allocate1D<int>(8);
        var v0 = buffer.View.SubView(0, 4);
        var v1 = buffer.View.SubView(4, 4);
        using var addresses = stream.Allocate1D<nint>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.UniformIndexKernel(index, addresses.View, input.View, v0));
        stream.Launch(
            (Index1D)4,
            index => Kernels.ThreadIndexKernel(index, addresses.View, input.View, v1));
        stream.Synchronize();

        var result = buffer.GetAsArray1D();
        for (int i = 0; i < 2; i++)
            Console.WriteLine(string.Join(" ", result[(4 * i)..(4 * i + 4)]));
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalKernelsSameName.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: local function kernels with the same name in different methods
// Two methods of one class each declare a static local function kernel of the same
// name and signature with a different body. Each launch must run the kernel of its
// own method.
// Expected output: 1 1 1 1 | 2 2 2 2

using System;
using ILGPU;
using ILGPU.Runtime;

static class Program
{
    static int[] First(AcceleratorStream stream)
    {
        static void Kernel(Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = 1;

        using var buffer = stream.Allocate1D<int>(4);
        var view = buffer.View;
        stream.Launch((Index1D)4, i => Kernel(i, view));
        stream.Synchronize();
        return buffer.GetAsArray1D();
    }

    static int[] Second(AcceleratorStream stream)
    {
        static void Kernel(Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = 2;

        using var buffer = stream.Allocate1D<int>(4);
        var view = buffer.View;
        stream.Launch((Index1D)4, i => Kernel(i, view));
        stream.Synchronize();
        return buffer.GetAsArray1D();
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        Console.WriteLine(string.Join(" ", First(stream)));
        Console.WriteLine(string.Join(" ", Second(stream)));
    }
}

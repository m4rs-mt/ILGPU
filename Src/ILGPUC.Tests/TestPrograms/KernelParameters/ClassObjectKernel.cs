// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ClassObjectKernel.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ClassObjectKernel
// A kernel that creates an object of a class. Kernels support no objects, so
// building the program fails with ILGPU1200 naming the kernel instead of an
// internal compiler error.

using System;
using ILGPU;
using ILGPU.Runtime;

class Box
{
    public int X;
}

static class Kernels
{
    public static void BoxKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = new Box { X = index }.X;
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
        using var output = stream.Allocate1D<int>(1);
        var view = output.View;
        stream.Launch((Index1D)1, i => Kernels.BoxKernel(i, view));
        stream.Synchronize();
        Console.WriteLine($"result {output.GetAsArray1D()[0]}");
    }
}

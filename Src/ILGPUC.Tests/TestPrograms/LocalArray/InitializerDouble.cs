// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InitializerDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LocalArray InitializerDouble
// A kernel reads a local array created with an initializer of doubles, which
// the C# compiler copies from constant data with RuntimeHelpers.InitializeArray.
// Expected output: the results of the kernel in .NET
using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void DoubleTableKernel(
        Index1D index, ArrayView1D<double, Stride1D.Dense> o)
    {
        int i = index;
        double[] values = [0.1, -2.5, 1e300, 3.0, -0.5];
        o[i] = values[i];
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

        using var output0 = stream.Allocate1D<double>(5);
        stream.Launch(
            (Index1D)5,
            index => Kernels.DoubleTableKernel(index, output0.View));
        stream.Synchronize();
        foreach (var v in output0.GetAsArray1D())
            Console.WriteLine(v);
    }
}

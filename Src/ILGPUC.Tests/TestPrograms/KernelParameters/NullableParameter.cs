// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableParameter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: NullableParameter
// A kernel method with an int? parameter, called by launch lambdas with an int
// literal and with an int? value, which the GPU launchers pass like other
// values; the CPU launcher cannot access the fields of Nullable<T>, so the CPU
// build fails with ILGPU1200.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void NullableKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, int? value)
    {
        output[0] = value.HasValue ? 1 : 0;
        output[1] = value.GetValueOrDefault();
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
        using var output = stream.Allocate1D<int>(2);
        var view = output.View;

        stream.Launch((Index1D)1, i => Kernels.NullableKernel(i, view, 3));
        stream.Synchronize();
        var literal = output.GetAsArray1D();
        Console.WriteLine($"literal {literal[0]} {literal[1]}");

        stream.Launch((Index1D)1, i => Kernels.NullableKernel(i, view, (int?)3));
        stream.Synchronize();
        var exact = output.GetAsArray1D();
        Console.WriteLine($"exact {exact[0]} {exact[1]}");
    }
}

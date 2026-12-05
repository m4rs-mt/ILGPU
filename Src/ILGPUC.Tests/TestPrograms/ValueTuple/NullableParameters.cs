// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ValueTuple NullableParameters
// A kernel reads Nullable<T> kernel parameters, such as int? and long?, of a
// structure and of a byte, with and without values, also from literals that C#
// converts to the parameter types. The runtime lays out a Nullable<T> as a
// boolean followed by the value.
// Expected output: the values the kernel read.

using System;
using ILGPU;
using ILGPU.Runtime;

struct Pair { public int A; public long B; }

static class Kernels
{
    public static void ParameterKernel(
        Index1D index,
        ArrayView<long> output,
        int? small,
        long? wide,
        Pair? pair,
        byte? tiny)
    {
        output[0] = small ?? -1;
        output[1] = wide ?? -2;
        output[2] = pair.HasValue ? pair.GetValueOrDefault().A : -3;
        output[3] = pair.HasValue ? pair.GetValueOrDefault().B : -4;
        output[4] = tiny ?? -5;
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
        using var output = stream.Allocate1D<long>(5);

        int? small = 11;
        long? wide = 12L << 35;
        Pair? pair = new Pair { A = 13, B = 14L << 33 };
        byte? tiny = 15;
        stream.Launch((Index1D)1, index => Kernels.ParameterKernel(index, output.View, small, wide, pair, tiny));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        small = null;
        wide = null;
        pair = null;
        tiny = null;
        stream.Launch((Index1D)1, index => Kernels.ParameterKernel(index, output.View, small, wide, pair, tiny));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        stream.Launch((Index1D)1, index => Kernels.ParameterKernel(index, output.View, 21, null, new Pair { A = 23, B = -24 }, 25));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));
    }
}

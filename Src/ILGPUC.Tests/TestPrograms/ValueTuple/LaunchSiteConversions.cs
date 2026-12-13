// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchSiteConversions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: ValueTuple LaunchSiteConversions
// A kernel called in launch lambdas reads parameters whose arguments C# converts
// implicitly to the parameter types: tuple literals of int values for tuples of
// other types, such as (byte, long), a tuple of a byte local for a (short, long)
// tuple, an int literal and a captured int for long parameters, a default literal,
// a buffer for a view and a dense one-dimensional view for a view.
// Expected output: the values the kernel read.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ConversionKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output,
        (byte, long) pair,
        (short, long) wide,
        long scalar,
        long captured,
        (int, long) defaulted,
        ArrayView<int> view)
    {
        output[0] = pair.Item1;
        output[1] = pair.Item2;
        output[2] = wide.Item1;
        output[3] = wide.Item2;
        output[4] = scalar;
        output[5] = captured;
        output[6] = defaulted.Item1;
        output[7] = defaulted.Item2;
        output[8] = view[1];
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
        using var ints = stream.Allocate1D<int>(2);
        using var output = stream.Allocate1D<long>(9);
        ints.View.CopyFromCPU(stream, new[] { 31, 32 });

        byte small = 13;
        int value = 16;
        stream.Launch((Index1D)1, index => Kernels.ConversionKernel(index, output, (11, 12), (small, 14L << 35), 15, value, default, ints.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        small = 23;
        value = int.MinValue;
        stream.Launch((Index1D)1, index => Kernels.ConversionKernel(index, output, (200, -22), (small, -(24L << 36)), -25, value, default, ints.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));
    }
}

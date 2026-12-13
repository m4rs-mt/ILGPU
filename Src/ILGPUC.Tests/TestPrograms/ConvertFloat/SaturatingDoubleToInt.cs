// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SaturatingDoubleToInt.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SaturatingDoubleToInt
// Kernel converts doubles to all integer types.
// Conversions of NaN give zero, and conversions of values beyond the range of
// int, uint, long and ulong give their minimum or maximum values, as in .NET.
// Conversions to the 8- and 16-bit types convert to int first and keep the
// low bits of the result.
// Expected output: per value, its conversions to int, uint, long, ulong,
// short, ushort, sbyte and byte

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void SaturatingDoubleToIntKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        double value = input[index];
        long offset = index * 8L;
        output[offset] = (int)value;
        output[offset + 1] = (uint)value;
        output[offset + 2] = (long)value;
        output[offset + 3] = (long)(ulong)value;
        output[offset + 4] = (short)value;
        output[offset + 5] = (ushort)value;
        output[offset + 6] = (sbyte)value;
        output[offset + 7] = (byte)value;
    }
}

static class Program
{
    static void Main()
    {
        var values = new double[]
        {
            double.NaN, double.PositiveInfinity, double.NegativeInfinity,
            1e20, -1e20, 2147483648.0, 2147483647.9, -2147483648.9,
            -2147483649.0, 4294967296.0, 4294967295.9, 9223372036854774784.0,
            9223372036854775808.0, 18446744073709551616.0,
            -1.5, 300.7, 70000.5, -70000.5,
        };
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var input = stream.Allocate1D(values);
        using var output = stream.Allocate1D<long>(values.Length * 8);
        stream.Launch((Index1D)values.Length, index => Kernels.SaturatingDoubleToIntKernel(index, input.View, output.View));
        stream.Synchronize();

        var results = output.GetAsArray1D();
        for (int i = 0; i < values.Length; ++i)
            Console.WriteLine(string.Join(" ", results[(i * 8)..(i * 8 + 8)]));
    }
}

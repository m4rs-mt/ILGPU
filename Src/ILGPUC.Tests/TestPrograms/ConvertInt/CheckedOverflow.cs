// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CheckedOverflow.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: CheckedOverflow
// Checked conversions (conv.ovf.*) and checked arithmetic (add.ovf, mul.ovf, ...) in
// kernels compute like their unchecked forms: values that overflow wrap around like the
// unchecked C# casts and operations, and nothing throws. conv.ovf.u8 reads its source as
// signed, so (ulong) of a negative int extends it with its sign. Each line prints the
// kernel result and what the same expression does on the host.
// Expected output: see ConvertExecutionTests.CheckedOverflow_ProducesCorrectOutput

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumResults = 20;

    internal static long Result(int x, int y, int neg, int max, long wide, uint umax, int negParam, sbyte sb, float f, float g, int k)
    {
        // Lines 0 to 11 read values narrowed from a long buffer, lines 12 to 19
        // read parameters; lines 11, 16 to 19 do not overflow
        return k switch
        {
            0 => checked((byte)x),
            1 => checked((sbyte)y),
            2 => checked((int)wide),
            3 => checked((uint)neg),
            4 => checked((ushort)neg),
            5 => (long)checked((ulong)neg),
            6 => checked((int)umax),
            7 => checked((byte)umax),
            8 => checked(max + 1),
            9 => checked(umax + 1u),
            10 => checked(max * 2),
            11 => checked((byte)y),
            12 => (long)checked((ulong)negParam),
            13 => checked((ushort)sb),
            14 => checked((uint)sb),
            15 => (long)checked((ulong)sb),
            16 => (long)(ulong)negParam,
            17 => (ushort)sb,
            18 => checked((uint)f),
            _ => (long)(checked((ulong)g) >> 1),
        };
    }

    public static void CheckedOverflowKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output,
        int negParam,
        sbyte sb,
        float f,
        float g)
    {
        output[index] = Result(
            (int)input[0], (int)input[1], (int)input[2], (int)input[3], input[4], (uint)input[5], negParam, sb, f, g, index);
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

        var values = new long[] { 300, 200, -1, int.MaxValue, (1L << 32) + 5, uint.MaxValue };
        using var input = stream.Allocate1D(values);
        using var output = stream.Allocate1D<long>(Kernels.NumResults);
        stream.Launch((Index1D)Kernels.NumResults, index => Kernels.CheckedOverflowKernel(index, input.View, output.View, -1, (sbyte)-1, 3e9f, 1e19f));
        stream.Synchronize();

        var results = output.GetAsArray1D();
        for (int k = 0; k < Kernels.NumResults; ++k)
        {
            string host;
            try
            {
                host = Kernels.Result(300, 200, -1, int.MaxValue, (1L << 32) + 5, uint.MaxValue, -1, -1, 3e9f, 1e19f, k).ToString();
            }
            catch (OverflowException)
            {
                host = "OverflowException";
            }
            Console.WriteLine($"{results[k]} {host}");
        }
    }
}

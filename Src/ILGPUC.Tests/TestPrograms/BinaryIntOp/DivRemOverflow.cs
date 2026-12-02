// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DivRemOverflow.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: DivRemOverflow
// Signed divisions and remainders of the minimum values by -1, which throw an
// OverflowException in .NET, give the minimum value (the quotient wraps
// around) and zero in kernels. Other divisors and dividends are not affected.
// Expected output: per pair, the int quotient and remainder, then the long
// quotient and remainder

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void DivRemOverflowKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> i32,
        ArrayView1D<long, Stride1D.Dense> i64,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int x = i32[index * 2], y = i32[index * 2 + 1];
        long a = i64[index * 2], b = i64[index * 2 + 1];
        output[index * 4] = x / y;
        output[index * 4 + 1] = x % y;
        output[index * 4 + 2] = a / b;
        output[index * 4 + 3] = a % b;
    }
}

static class Program
{
    static void Main()
    {
        var i32 = new int[]
        {
            int.MinValue, -1, int.MaxValue, -1, int.MinValue, 1, -7, 2, 7, -1,
            int.MinValue, 2, -1, -1, int.MinValue, int.MinValue,
        };
        var i64 = new long[]
        {
            long.MinValue, -1, long.MaxValue, -1, long.MinValue, 1, -7, 2, 7, -1,
            long.MinValue, 2, -1, -1, long.MinValue, long.MinValue,
        };
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var x = stream.Allocate1D(i32);
        using var a = stream.Allocate1D(i64);
        using var output = stream.Allocate1D<long>(i32.Length * 2);
        stream.Launch((Index1D)(i32.Length / 2), index => Kernels.DivRemOverflowKernel(index, x.View, a.View, output.View));
        stream.Synchronize();

        var results = output.GetAsArray1D();
        for (int i = 0; i < i32.Length / 2; ++i)
            Console.WriteLine(string.Join(" ", results[(i * 4)..(i * 4 + 4)]));
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AbsSignedResult.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: AbsSignedResult
// Math.Abs results of int and long values in signed operations with negative
// values: divisions, remainders, comparisons, shifts and conversions to long
// and float, compared with the host's. The integer abs functions of OpenCL C
// return unsigned values, which these operations would treat as unsigned.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Rows = 8;

    public static void AbsSignedResultKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        int i = ints[index];
        long l = longs[index];
        int offset = index * Rows;
        results[offset + 0] = Math.Abs(i) / (i - 20);
        results[offset + 1] = Math.Abs(i) % (i - 20);
        results[offset + 2] = Math.Abs(i) + (i - 20);
        results[offset + 3] = Math.Abs(i) < i - 20 ? 1 : 0;
        results[offset + 4] = (Math.Abs(i) - 20) >> 1;
        results[offset + 5] = (long)(float)(Math.Abs(i) - 20);
        results[offset + 6] = Math.Abs(l) / (l - 20);
        results[offset + 7] = Math.Abs(l) < l - 20 ? 1 : 0;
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

        int[] ints = [15, 5, -3, 0, 7, -25, 1000, -1000];
        long[] longs = [15L, 5L, -3L, 0L, 7L, -25L, 1000L, -1000L];
        using var intBuffer = stream.Allocate1D(ints);
        using var longBuffer = stream.Allocate1D(longs);
        using var results = stream.Allocate1D<long>(ints.Length * Kernels.Rows);
        stream.Launch(
            (Index1D)ints.Length,
            index => Kernels.AbsSignedResultKernel(
                index, intBuffer.View, longBuffer.View, results.View));
        stream.Synchronize();

        var values = results.GetAsArray1D();
        int mismatches = 0;
        for (int k = 0; k < ints.Length; ++k)
        {
            int i = ints[k];
            long l = longs[k];
            long[] expected =
            [
                Math.Abs(i) / (i - 20),
                Math.Abs(i) % (i - 20),
                Math.Abs(i) + (i - 20),
                Math.Abs(i) < i - 20 ? 1 : 0,
                (Math.Abs(i) - 20) >> 1,
                (long)(float)(Math.Abs(i) - 20),
                Math.Abs(l) / (l - 20),
                Math.Abs(l) < l - 20 ? 1 : 0,
            ];
            for (int j = 0; j < Kernels.Rows; ++j)
            {
                if (values[k * Kernels.Rows + j] != expected[j])
                {
                    Console.WriteLine(
                        $"value {i} row {j}: {values[k * Kernels.Rows + j]}, " +
                        $"expected {expected[j]}");
                    ++mismatches;
                }
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}

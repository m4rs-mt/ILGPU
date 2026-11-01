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
// Math.Abs results of sbyte, short, int and long values in signed operations
// with negative values: divisions, remainders, comparisons, shifts and
// conversions to long and float, compared with the host's. The int operations
// subtract in long and the long operations halve first, as signed overflow is
// undefined on GPUs by default. The minimum values of the types are included:
// their absolute values wrap to themselves. The integer abs functions of OpenCL
// C return unsigned values, which these operations would treat as unsigned.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Rows = 20;

    public static void AbsSignedResultKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> sbytes,
        ArrayView1D<short, Stride1D.Dense> shorts,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs,
        sbyte uniformByte,
        short uniformShort,
        int uniformInt,
        long uniformLong,
        sbyte uniformNegByte,
        short uniformNegShort,
        int uniformNegInt,
        long uniformNegLong,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        sbyte b = sbytes[index];
        short s = shorts[index];
        int i = ints[index];
        long l = longs[index];
        int offset = index * Rows;
        results[offset + 0] = Math.Abs(i) / (i - 20L);
        results[offset + 1] = Math.Abs(i) % (i - 20L);
        results[offset + 2] = Math.Abs(i) + (i - 20L);
        results[offset + 3] = Math.Abs(i) < i - 20L ? 1 : 0;
        results[offset + 4] = (Math.Abs(i) - 20L) >> 1;
        results[offset + 5] = (long)(float)(Math.Abs(i) - 20L);
        results[offset + 6] = Math.Abs(l) / ((l >> 1) - 20);
        results[offset + 7] = Math.Abs(l) < (l >> 1) - 20 ? 1 : 0;
        results[offset + 8] = Math.Abs(b);
        results[offset + 9] = Math.Abs(b) / (b - 20);
        results[offset + 10] = Math.Abs(s);
        results[offset + 11] = Math.Abs(s) < s - 20 ? 1 : 0;
        // The same for all threads, which is a scalar on the CPU
        results[offset + 12] = Math.Abs(uniformByte);
        results[offset + 13] = Math.Abs(uniformShort);
        results[offset + 14] = Math.Abs(uniformInt);
        results[offset + 15] = Math.Abs(uniformLong);
        // Negative uniforms other than the minimum values, which are not the
        // identity when wrapping
        results[offset + 16] = Math.Abs(uniformNegByte);
        results[offset + 17] = Math.Abs(uniformNegShort);
        results[offset + 18] = Math.Abs(uniformNegInt);
        results[offset + 19] = Math.Abs(uniformNegLong);
    }
}

static class Program
{
    const sbyte UniformNegByte = -100;
    const short UniformNegShort = -1000;
    const int UniformNegInt = -123456;
    const long UniformNegLong = -123456789012L;

    // Math.Abs throws for the minimum values on the host, while the kernels wrap.
    static sbyte Abs(sbyte v) => v < 0 ? unchecked((sbyte)-v) : v;

    static short Abs(short v) => v < 0 ? unchecked((short)-v) : v;

    static int Abs(int v) => v < 0 ? unchecked(-v) : v;

    static long Abs(long v) => v < 0 ? unchecked(-v) : v;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        sbyte[] sbytes = [15, 5, -3, 0, 7, -25, 100, -100, -128, sbyte.MaxValue];
        short[] shorts =
            [15, 5, -3, 0, 7, -25, 1000, -1000, short.MinValue, short.MaxValue];
        int[] ints =
            [15, 5, -3, 0, 7, -25, 1000, -1000, int.MinValue, int.MaxValue];
        long[] longs =
        [
            15L, 5L, -3L, 0L, 7L, -25L, 1000L, -1000L, long.MinValue, long.MaxValue,
        ];
        using var sbyteBuffer = stream.Allocate1D(sbytes);
        using var shortBuffer = stream.Allocate1D(shorts);
        using var intBuffer = stream.Allocate1D(ints);
        using var longBuffer = stream.Allocate1D(longs);
        using var results = stream.Allocate1D<long>(ints.Length * Kernels.Rows);
        stream.Launch(
            (Index1D)ints.Length,
            index => Kernels.AbsSignedResultKernel(
                index,
                sbyteBuffer.View,
                shortBuffer.View,
                intBuffer.View,
                longBuffer.View,
                sbyte.MinValue,
                short.MinValue,
                int.MinValue,
                long.MinValue,
                UniformNegByte,
                UniformNegShort,
                UniformNegInt,
                UniformNegLong,
                results.View));
        stream.Synchronize();

        var values = results.GetAsArray1D();
        int mismatches = 0;
        for (int k = 0; k < ints.Length; ++k)
        {
            sbyte b = sbytes[k];
            short s = shorts[k];
            int i = ints[k];
            long l = longs[k];
            sbyte ab = Abs(b);
            short asValue = Abs(s);
            int ai = Abs(i);
            long al = Abs(l);
            long[] expected =
            [
                ai / (i - 20L),
                ai % (i - 20L),
                ai + (i - 20L),
                ai < i - 20L ? 1 : 0,
                (ai - 20L) >> 1,
                (long)(float)(ai - 20L),
                al / ((l >> 1) - 20),
                al < (l >> 1) - 20 ? 1 : 0,
                ab,
                ab / (b - 20),
                asValue,
                asValue < s - 20 ? 1 : 0,
                sbyte.MinValue,
                short.MinValue,
                int.MinValue,
                long.MinValue,
                -UniformNegByte,
                -UniformNegShort,
                -UniformNegInt,
                -UniformNegLong,
            ];
            for (int j = 0; j < Kernels.Rows; ++j)
            {
                if (values[k * Kernels.Rows + j] != expected[j])
                {
                    Console.WriteLine(
                        $"index {k} row {j}: {values[k * Kernels.Rows + j]}, " +
                        $"expected {expected[j]}");
                    ++mismatches;
                }
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AbsSmallMinValue.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: AbsSmallMinValue
// XMath.Abs and Math.Abs of sbyte and short values including their minimum values,
// widened to long and int and compared with zero. The Abs of a minimum value wraps
// around to the minimum value (unchecked) instead of becoming 128 or 32768 when it is
// promoted to int by the abs function of CUDA and ROCm. The expected values are
// computed with unchecked host arithmetic, as Math.Abs throws on the host.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Rows = 6;

    public static void AbsSmallMinValueKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> sbytes,
        ArrayView1D<short, Stride1D.Dense> shorts,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs)
    {
        sbyte a = sbytes[index];
        short s = shorts[index];
        int offset = index * Rows;
        longs[offset + 0] = XMath.Abs(a);
        longs[offset + 1] = Math.Abs(a);
        longs[offset + 2] = XMath.Abs(s);
        longs[offset + 3] = Math.Abs(s);
        longs[offset + 4] = XMath.Abs(a) < 0 ? 1 : 0;
        longs[offset + 5] = XMath.Abs(s) < 0 ? 1 : 0;
        ints[index * 2 + 0] = XMath.Abs(a);
        ints[index * 2 + 1] = XMath.Abs(s);
    }
}

static class Program
{
    static sbyte HostAbs(sbyte v) => unchecked((sbyte)(v < 0 ? -v : v));

    static short HostAbs(short v) => unchecked((short)(v < 0 ? -v : v));

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        sbyte[] sbytes = [sbyte.MinValue, -127, -1, 0, 1, 127, -100, 100];
        short[] shorts = [short.MinValue, -32767, -1, 0, 1, 32767, -1000, 1000];
        int[] ints = new int[sbytes.Length * 2];
        using var sbyteBuffer = stream.Allocate1D(sbytes);
        using var shortBuffer = stream.Allocate1D(shorts);
        using var intBuffer = stream.Allocate1D(ints);
        using var longBuffer = stream.Allocate1D<long>(sbytes.Length * Kernels.Rows);
        stream.Launch(
            (Index1D)sbytes.Length,
            index => Kernels.AbsSmallMinValueKernel(
                index,
                sbyteBuffer.View,
                shortBuffer.View,
                intBuffer.View,
                longBuffer.View));
        stream.Synchronize();

        var longValues = longBuffer.GetAsArray1D();
        var intValues = intBuffer.GetAsArray1D();
        int mismatches = 0;
        for (int k = 0; k < sbytes.Length; ++k)
        {
            long a = HostAbs(sbytes[k]);
            long s = HostAbs(shorts[k]);
            long[] expectedLongs = [a, a, s, s, a < 0 ? 1 : 0, s < 0 ? 1 : 0];
            for (int j = 0; j < Kernels.Rows; ++j)
            {
                if (longValues[k * Kernels.Rows + j] != expectedLongs[j])
                {
                    Console.WriteLine(
                        $"value {sbytes[k]}/{shorts[k]} row {j}: " +
                        $"{longValues[k * Kernels.Rows + j]}, " +
                        $"expected {expectedLongs[j]}");
                    ++mismatches;
                }
            }
            if (intValues[k * 2] != a || intValues[k * 2 + 1] != s)
            {
                Console.WriteLine(
                    $"value {sbytes[k]}/{shorts[k]} ints: " +
                    $"{intValues[k * 2]}, {intValues[k * 2 + 1]}, " +
                    $"expected {a}, {s}");
                ++mismatches;
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}

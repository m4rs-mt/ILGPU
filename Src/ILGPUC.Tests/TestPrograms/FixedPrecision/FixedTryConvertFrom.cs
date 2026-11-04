// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedTryConvertFrom.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: FixedTryConvertFrom
// TryConvertFromChecked, TryConvertFromSaturating and TryConvertFromTruncating of
// the fixed-point types convert from the other fixed-point types, from their own
// type and from integers like the explicit conversion operators do. Lane i takes
// v = -3, 0, 7, 21 and prints the raw value of each result, or 99999 if the
// conversion fails: FixedInt2DP from the FixedLong4DP with the raw value 12345 v,
// FixedLong8DP from the FixedInt2DP with the raw value 101 v, FixedInt4DP from the
// FixedInt4DP with the raw value 7 v and FixedInt2DP from the int v.
// Expected output: per lane 12345 v / 100 rounded toward zero, 101000000 v, 7 v and
// 100 v

using System;
using ILGPU;
using ILGPU.FixedPrecision;
using ILGPU.Runtime;

static class Kernels
{
    public const int ValuesPerLane = 4;

    public const long Failed = 99999;

    public static void FixedTryConvertFromKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int v = input[index];
        int offset = index * ValuesPerLane;

        output[offset] = FixedInt2DP.TryConvertFromChecked(
            new FixedLong4DP(12345L * v), out var fromLong)
            ? fromLong.RawValue
            : Failed;
        output[offset + 1] = FixedLong8DP.TryConvertFromSaturating(
            new FixedInt2DP(101 * v), out var fromInt)
            ? fromInt.RawValue
            : Failed;
        output[offset + 2] = FixedInt4DP.TryConvertFromTruncating(
            new FixedInt4DP(7 * v), out var fromSelf)
            ? fromSelf.RawValue
            : Failed;
        output[offset + 3] = FixedInt2DP.TryConvertFromChecked(v, out var fromInteger)
            ? fromInteger.RawValue
            : Failed;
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

        using var input = stream.Allocate1D(new int[] { -3, 0, 7, 21 });
        using var output = stream.Allocate1D<long>(4 * Kernels.ValuesPerLane);
        stream.Launch(
            (Index1D)4,
            index => Kernels.FixedTryConvertFromKernel(index, input.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedVectorMinMaxAbs.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: FixedVectorMinMaxAbs
// Abs, Min and Max of the fixed-point vector types compute with the raw values of
// the elements and keep their scale. Lane i takes v = -3, 0, 7, 21, the vectors
// x = (25 v, -10 v) and y = (10 v, 5 v) of raw FixedInt2DP values and the vectors
// (25000000000 v, -10 v) and (10000000000 v, 5 v) of raw FixedLong4DP values, and
// prints the raw elements of Abs(x), Min(x, y) and Max(x, y) for both.
// Expected output: per lane |25 v|, |10 v|, min(25 v, 10 v), min(-10 v, 5 v),
// max(25 v, 10 v), max(-10 v, 5 v), then the same with 25000000000 v and
// 10000000000 v as first elements

using System;
using ILGPU;
using ILGPU.FixedPrecision;
using ILGPU.Runtime;
using ILGPU.Vectors;

static class Kernels
{
    public const int ValuesPerLane = 12;

    public static void FixedVectorMinMaxAbsKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int v = input[index];
        int offset = index * ValuesPerLane;

        var x = new FixedInt2DPx2(new FixedInt2DP(25 * v), new FixedInt2DP(-10 * v));
        var y = new FixedInt2DPx2(new FixedInt2DP(10 * v), new FixedInt2DP(5 * v));
        var abs = FixedInt2DPx2.Abs(x);
        var min = FixedInt2DPx2.Min(x, y);
        var max = FixedInt2DPx2.Max(x, y);
        output[offset] = abs.X.RawValue;
        output[offset + 1] = abs.Y.RawValue;
        output[offset + 2] = min.X.RawValue;
        output[offset + 3] = min.Y.RawValue;
        output[offset + 4] = max.X.RawValue;
        output[offset + 5] = max.Y.RawValue;

        var lx = new FixedLong4DPx2(
            new FixedLong4DP(25000000000L * v),
            new FixedLong4DP(-10L * v));
        var ly = new FixedLong4DPx2(
            new FixedLong4DP(10000000000L * v),
            new FixedLong4DP(5L * v));
        var labs = FixedLong4DPx2.Abs(lx);
        var lmin = FixedLong4DPx2.Min(lx, ly);
        var lmax = FixedLong4DPx2.Max(lx, ly);
        output[offset + 6] = labs.X.RawValue;
        output[offset + 7] = labs.Y.RawValue;
        output[offset + 8] = lmin.X.RawValue;
        output[offset + 9] = lmin.Y.RawValue;
        output[offset + 10] = lmax.X.RawValue;
        output[offset + 11] = lmax.Y.RawValue;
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
            index => Kernels.FixedVectorMinMaxAbsKernel(index, input.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

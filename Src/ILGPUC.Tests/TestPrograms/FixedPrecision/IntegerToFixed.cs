// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IntegerToFixed.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: IntegerToFixed
// Every integer type converts to the fixed-point types as the same number: the raw
// value is the integer times the resolution of the target type. Lane i converts
// v = -3, 0, 7, 21 and prints ten raw values: (FixedInt2DP)(sbyte)v,
// (FixedInt2DP)v, (FixedInt4DP)(uint)(v + 3), (FixedInt6DP)(long)v,
// (FixedInt2DP)(ulong)(v + 3), (FixedLong8DP)v, (FixedLong8DP)(short)(10 * v), whose
// raw value exceeds the range of int, (FixedLong4DP)(ulong)(v + 3),
// (FixedInt2DP)(char)(v + 3) and the raw value of One of FixedInt2DPx2, followed by
// (int)(FixedInt2DP)v, which converts back to v.
// Expected output: per lane 100 v, 100 v, 10000 (v + 3), 1000000 v, 100 (v + 3),
// 100000000 v, 1000000000 v, 10000 (v + 3), 100 (v + 3), 100 and v

using System;
using ILGPU;
using ILGPU.FixedPrecision;
using ILGPU.Runtime;
using ILGPU.Vectors;

static class Kernels
{
    public const int ValuesPerLane = 11;

    public static void IntegerToFixedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int v = input[index];
        int offset = index * ValuesPerLane;
        output[offset] = ((FixedInt2DP)(sbyte)v).RawValue;
        output[offset + 1] = ((FixedInt2DP)v).RawValue;
        output[offset + 2] = ((FixedInt4DP)(uint)(v + 3)).RawValue;
        output[offset + 3] = ((FixedInt6DP)(long)v).RawValue;
        output[offset + 4] = ((FixedInt2DP)(ulong)(v + 3)).RawValue;
        output[offset + 5] = ((FixedLong8DP)v).RawValue;
        output[offset + 6] = ((FixedLong8DP)(short)(10 * v)).RawValue;
        output[offset + 7] = ((FixedLong4DP)(ulong)(v + 3)).RawValue;
        output[offset + 8] = ((FixedInt2DP)(char)(v + 3)).RawValue;
        output[offset + 9] = FixedInt2DPx2.One.X.RawValue;
        output[offset + 10] = (int)(FixedInt2DP)v;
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
            index => Kernels.IntegerToFixedKernel(index, input.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorHashCode.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: VectorHashCode
// GetHashCode of Int32x2 and FixedInt2DPx2 combines the hash codes of the elements
// (the raw values for the fixed-precision vector) like the hash code of a record, so
// both vectors of a lane have the same hash code, which equals the host value
// x * -1521134295 + y of the lane.
// Expected output: per lane the hash code of the Int32x2, then of the FixedInt2DPx2

using System;
using ILGPU;
using ILGPU.FixedPrecision;
using ILGPU.Runtime;
using ILGPU.Vectors;

static class Kernels
{
    public static void VectorHashCodeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var v = Int32x2.FromElementView(ints, index * 2);
        var f = new FixedInt2DPx2(new FixedInt2DP(v.X), new FixedInt2DP(v.Y));
        output[index * 2] = v.GetHashCode();
        output[index * 2 + 1] = f.GetHashCode();
    }
}

static class Program
{
    internal const int NumLanes = 5;

    internal static readonly int[] Ints =
    [
        0, 0,
        1, 2,
        -1, 7,
        int.MinValue, int.MaxValue,
        123456, -654321,
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var ints = stream.Allocate1D(Ints);
        using var output = stream.Allocate1D<int>(NumLanes * 2);
        stream.Launch((Index1D)NumLanes, index => Kernels.VectorHashCodeKernel(index, ints.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

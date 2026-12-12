// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedVectorOne.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: FixedVectorOne
// One and MultiplicativeIdentity of the fixed-point vector types hold the value 1
// in every element, so they are the identity of * and /, and ++ adds 1. Each lane
// builds one vector per fixed-point element type (FixedInt2DPx2, FixedInt4DPx4,
// FixedInt6DPx8, FixedLong2DPx8, FixedLong4DPx2, FixedLong6DPx4, FixedLong8DPx2)
// whose element k is (7 * index - 3 + k) / 4, and prints four raw values per type:
// One.X, (One * v).Y, (v / MultiplicativeIdentity).X and (++v).X.
// Expected output: lane 0 prints R -R/2 -3R/4 R/4 per type, lane 1 prints
// R 5R/4 R 2R per type, where R is the resolution of the element type (100, 10^4,
// 10^6, 100, 10^4, 10^6, 10^8).

using System;
using ILGPU;
using ILGPU.FixedPrecision;
using ILGPU.Runtime;
using ILGPU.Vectors;

static class Kernels
{
    internal static int RawInt(int index, int k, int resolution) =>
        (7 * index - 3 + k) * resolution / 4;

    internal static long RawLong(int index, int k, int resolution) =>
        (7L * index - 3 + k) * resolution / 4;

    internal static void StoreFixedInt2DPx2(
        int index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var v = new FixedInt2DPx2(
            new FixedInt2DP(RawInt(index, 0, FixedInt2DP.Resolution)),
            new FixedInt2DP(RawInt(index, 1, FixedInt2DP.Resolution)));
        var one = FixedInt2DPx2.One;
        int offset = (index * 7 + 0) * 4;
        output[offset] = one.X.RawValue;
        output[offset + 1] = (one * v).Y.RawValue;
        output[offset + 2] = (v / FixedInt2DPx2.MultiplicativeIdentity).X.RawValue;
        output[offset + 3] = (++v).X.RawValue;
    }

    internal static void StoreFixedInt4DPx4(
        int index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var v = new FixedInt4DPx4(
            new FixedInt4DP(RawInt(index, 0, FixedInt4DP.Resolution)),
            new FixedInt4DP(RawInt(index, 1, FixedInt4DP.Resolution)),
            new FixedInt4DP(RawInt(index, 2, FixedInt4DP.Resolution)),
            new FixedInt4DP(RawInt(index, 3, FixedInt4DP.Resolution)));
        var one = FixedInt4DPx4.One;
        int offset = (index * 7 + 1) * 4;
        output[offset] = one.X.RawValue;
        output[offset + 1] = (one * v).Y.RawValue;
        output[offset + 2] = (v / FixedInt4DPx4.MultiplicativeIdentity).X.RawValue;
        output[offset + 3] = (++v).X.RawValue;
    }

    internal static void StoreFixedInt6DPx8(
        int index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var v = new FixedInt6DPx8(
            new FixedInt6DP(RawInt(index, 0, FixedInt6DP.Resolution)),
            new FixedInt6DP(RawInt(index, 1, FixedInt6DP.Resolution)),
            new FixedInt6DP(RawInt(index, 2, FixedInt6DP.Resolution)),
            new FixedInt6DP(RawInt(index, 3, FixedInt6DP.Resolution)),
            new FixedInt6DP(RawInt(index, 4, FixedInt6DP.Resolution)),
            new FixedInt6DP(RawInt(index, 5, FixedInt6DP.Resolution)),
            new FixedInt6DP(RawInt(index, 6, FixedInt6DP.Resolution)),
            new FixedInt6DP(RawInt(index, 7, FixedInt6DP.Resolution)));
        var one = FixedInt6DPx8.One;
        int offset = (index * 7 + 2) * 4;
        output[offset] = one.X.RawValue;
        output[offset + 1] = (one * v).Y.RawValue;
        output[offset + 2] = (v / FixedInt6DPx8.MultiplicativeIdentity).X.RawValue;
        output[offset + 3] = (++v).X.RawValue;
    }

    internal static void StoreFixedLong2DPx8(
        int index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var v = new FixedLong2DPx8(
            new FixedLong2DP(RawLong(index, 0, FixedLong2DP.Resolution)),
            new FixedLong2DP(RawLong(index, 1, FixedLong2DP.Resolution)),
            new FixedLong2DP(RawLong(index, 2, FixedLong2DP.Resolution)),
            new FixedLong2DP(RawLong(index, 3, FixedLong2DP.Resolution)),
            new FixedLong2DP(RawLong(index, 4, FixedLong2DP.Resolution)),
            new FixedLong2DP(RawLong(index, 5, FixedLong2DP.Resolution)),
            new FixedLong2DP(RawLong(index, 6, FixedLong2DP.Resolution)),
            new FixedLong2DP(RawLong(index, 7, FixedLong2DP.Resolution)));
        var one = FixedLong2DPx8.One;
        int offset = (index * 7 + 3) * 4;
        output[offset] = one.X.RawValue;
        output[offset + 1] = (one * v).Y.RawValue;
        output[offset + 2] = (v / FixedLong2DPx8.MultiplicativeIdentity).X.RawValue;
        output[offset + 3] = (++v).X.RawValue;
    }

    internal static void StoreFixedLong4DPx2(
        int index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var v = new FixedLong4DPx2(
            new FixedLong4DP(RawLong(index, 0, FixedLong4DP.Resolution)),
            new FixedLong4DP(RawLong(index, 1, FixedLong4DP.Resolution)));
        var one = FixedLong4DPx2.One;
        int offset = (index * 7 + 4) * 4;
        output[offset] = one.X.RawValue;
        output[offset + 1] = (one * v).Y.RawValue;
        output[offset + 2] = (v / FixedLong4DPx2.MultiplicativeIdentity).X.RawValue;
        output[offset + 3] = (++v).X.RawValue;
    }

    internal static void StoreFixedLong6DPx4(
        int index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var v = new FixedLong6DPx4(
            new FixedLong6DP(RawLong(index, 0, FixedLong6DP.Resolution)),
            new FixedLong6DP(RawLong(index, 1, FixedLong6DP.Resolution)),
            new FixedLong6DP(RawLong(index, 2, FixedLong6DP.Resolution)),
            new FixedLong6DP(RawLong(index, 3, FixedLong6DP.Resolution)));
        var one = FixedLong6DPx4.One;
        int offset = (index * 7 + 5) * 4;
        output[offset] = one.X.RawValue;
        output[offset + 1] = (one * v).Y.RawValue;
        output[offset + 2] = (v / FixedLong6DPx4.MultiplicativeIdentity).X.RawValue;
        output[offset + 3] = (++v).X.RawValue;
    }

    internal static void StoreFixedLong8DPx2(
        int index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var v = new FixedLong8DPx2(
            new FixedLong8DP(RawLong(index, 0, FixedLong8DP.Resolution)),
            new FixedLong8DP(RawLong(index, 1, FixedLong8DP.Resolution)));
        var one = FixedLong8DPx2.One;
        int offset = (index * 7 + 6) * 4;
        output[offset] = one.X.RawValue;
        output[offset + 1] = (one * v).Y.RawValue;
        output[offset + 2] = (v / FixedLong8DPx2.MultiplicativeIdentity).X.RawValue;
        output[offset + 3] = (++v).X.RawValue;
    }

    public static void FixedVectorOneKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output)
    {
        StoreFixedInt2DPx2(index, output);
        StoreFixedInt4DPx4(index, output);
        StoreFixedInt6DPx8(index, output);
        StoreFixedLong2DPx8(index, output);
        StoreFixedLong4DPx2(index, output);
        StoreFixedLong6DPx4(index, output);
        StoreFixedLong8DPx2(index, output);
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

        using var output = stream.Allocate1D<long>(2 * 7 * 4);
        stream.Launch((Index1D)2, index => Kernels.FixedVectorOneKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

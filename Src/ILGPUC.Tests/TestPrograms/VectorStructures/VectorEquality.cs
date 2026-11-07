// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorEquality.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: VectorEquality
// ==, != and Equals of Float32x4, Int32x2 and FixedInt2DPx2 compare the vectors
// element by element with the Equals of the element type, as on the host: NaN
// equals NaN (even with a different payload) and +0 equals -0. The same holds
// for Equals and == called through generic constraints. Each lane prints one
// bit mask per vector type: 1 (==), 2 (!=), 4 (Equals), 8 (IEquatable<T>.Equals)
// and 16 (IEqualityOperators<T, T, bool>.==).
// Expected output: 29 29 29, 2 2 29, 29 29 2, 29 2 2, 2 2 2, 2 2 29 (Float32x4,
// Int32x2 and FixedInt2DPx2 per lane)

using System;
using System.Numerics;
using ILGPU;
using ILGPU.FixedPrecision;
using ILGPU.Runtime;
using ILGPU.Vectors;

static class Kernels
{
    internal static bool GenericEquals<T>(T a, T b) where T : IEquatable<T> =>
        a.Equals(b);

    internal static bool GenericEqualsOperator<T>(T a, T b)
        where T : IEqualityOperators<T, T, bool> =>
        a == b;

    internal static long Mask<T>(T a, T b)
        where T : IEquatable<T>, IEqualityOperators<T, T, bool> =>
        (GenericEquals(a, b) ? 8 : 0) | (GenericEqualsOperator(a, b) ? 16 : 0);

    internal static long Mask(Float32x4 a, Float32x4 b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<Float32x4>(a, b);

    internal static long Mask(Int32x2 a, Int32x2 b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<Int32x2>(a, b);

    internal static long Mask(FixedInt2DPx2 a, FixedInt2DPx2 b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<FixedInt2DPx2>(a, b);

    public static void VectorEqualityKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        var fa = Float32x4.FromElementView(floats, index * 8);
        var fb = Float32x4.FromElementView(floats, index * 8 + 4);
        var ia = Int32x2.FromElementView(ints, index * 4);
        var ib = Int32x2.FromElementView(ints, index * 4 + 2);
        var xa = new FixedInt2DPx2(new FixedInt2DP(ia.X), new FixedInt2DP(ia.Y));
        var xb = new FixedInt2DPx2(new FixedInt2DP(ib.Y), new FixedInt2DP(ib.X));
        output[index * 3] = Mask(fa, fb);
        output[index * 3 + 1] = Mask(ia, ib);
        output[index * 3 + 2] = Mask(xa, xb);
    }
}

static class Program
{
    internal const int NumLanes = 6;

    // A quiet NaN with a payload that differs from float.NaN.
    internal static readonly float OtherNaN = BitConverter.Int32BitsToSingle(0x7FC00001);

    // Per lane: the elements of a, then the elements of b.
    internal static readonly float[] Floats =
    [
        1.0f, 2.0f, 3.0f, 4.0f, 1.0f, 2.0f, 3.0f, 4.0f,
        1.0f, 2.0f, 3.0f, 4.0f, 1.0f, 2.0f, 3.0f, 5.0f,
        float.NaN, 2.0f, 3.0f, 4.0f, OtherNaN, 2.0f, 3.0f, 4.0f,
        0.0f, 2.0f, -0.0f, 4.0f, -0.0f, 2.0f, 0.0f, 4.0f,
        float.NaN, 2.0f, 3.0f, 4.0f, 1.0f, 2.0f, 3.0f, 4.0f,
        1.0f, 2.0f, 3.0f, float.NaN, 1.0f, 2.0f, 3.0f, -0.0f,
    ];

    // Per lane: a.X, a.Y, b.X, b.Y. The fixed-point vectors use (a.X, a.Y) and
    // (b.Y, b.X).
    internal static readonly int[] Ints =
    [
        1, 1, 1, 1,
        1, 2, 2, 1,
        int.MinValue, -1, int.MinValue, -1,
        0, 0, 0, 1,
        -1, 7, 1, 7,
        int.MaxValue, 5, 5, int.MaxValue,
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var floats = stream.Allocate1D(Floats);
        using var ints = stream.Allocate1D(Ints);
        using var output = stream.Allocate1D<long>(NumLanes * 3);
        stream.Launch((Index1D)NumLanes, index => Kernels.VectorEqualityKernel(index, floats.View, ints.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfVectorEquality.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: HalfVectorEquality
// ==, != and Equals of Float16x2 and Float16x4 compare the vectors element by
// element with Half.Equals, as on the host: NaN equals NaN (even with a
// different payload) and +0 equals -0. The same holds for Equals and == called
// through generic constraints. Each lane prints one bit mask per vector type:
// 1 (==), 2 (!=), 4 (Equals), 8 (IEquatable<T>.Equals) and 16
// (IEqualityOperators<T, T, bool>.==).
// Expected output: 29 29, 2 2, 29 29, 29 29, 2 2, 2 2 (Float16x2 and Float16x4
// per lane)

using System;
using System.Numerics;
using ILGPU;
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

    internal static long Mask(Float16x2 a, Float16x2 b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<Float16x2>(a, b);

    internal static long Mask(Float16x4 a, Float16x4 b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<Float16x4>(a, b);

    public static void HalfVectorEqualityKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> values,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        var a = Float16x4.FromElementView(values, index * 8);
        var b = Float16x4.FromElementView(values, index * 8 + 4);
        output[index * 2] = Mask(new Float16x2(a.X, a.Y), new Float16x2(b.X, b.Y));
        output[index * 2 + 1] = Mask(a, b);
    }
}

static class Program
{
    internal const int NumLanes = 6;

    // A quiet NaN with a payload that differs from Half.NaN.
    internal static readonly Half OtherNaN = BitConverter.UInt16BitsToHalf(0x7E01);

    internal static readonly Half Zero = (Half)0.0f;
    internal static readonly Half NegativeZero = Half.NegativeZero;

    internal static Half H(float value) => (Half)value;

    // Per lane: the elements of a, then the elements of b. The Float16x2 vectors
    // use the first two elements.
    internal static readonly Half[] Values =
    [
        H(1), H(2), H(3), H(4), H(1), H(2), H(3), H(4),
        H(1), H(2), H(3), H(4), H(2), H(2), H(3), H(5),
        Half.NaN, H(1), H(3), H(4), OtherNaN, H(1), H(3), H(4),
        Zero, NegativeZero, Zero, H(4), NegativeZero, Zero, NegativeZero, H(4),
        H(1), Half.NaN, H(3), H(4), H(1), H(2), H(3), H(4),
        H(1), H(2), H(3), H(4), H(1), H(-2), H(3), H(4),
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var values = stream.Allocate1D(Values);
        using var output = stream.Allocate1D<long>(NumLanes * 2);
        stream.Launch((Index1D)NumLanes, index => Kernels.HalfVectorEqualityKernel(index, values.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

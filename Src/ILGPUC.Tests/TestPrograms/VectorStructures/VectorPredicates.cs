// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorPredicates.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: VectorPredicates
// IsInteger, IsNormal, IsOddInteger and IsEvenInteger of the fixed-point and integer
// vector types hold for a vector exactly when they hold for every element, as the
// predicates of the element types do. Each of the five lanes builds one vector per
// type (FixedInt2DPx2, FixedInt6DPx8, FixedLong8DPx4, Int8x2, Int32x4, UInt64x2) and
// prints the predicates as a bit mask: 1 IsInteger, 2 IsNormal, 4 IsOddInteger,
// 8 IsEvenInteger. Element k of the vector of lane i holds:
//   lane 0: 0, lane 1: 2, lane 2: 3, lane 3: 3 for even k and 2 for odd k,
//   lane 4: 0.5 for the fixed-point types, and 1 for even k and 0 for odd k for the
//   integer types.
// Expected output: lane 0 prints 9, lane 1 prints 11, lane 2 prints 7, lane 3 prints
// 3, and lane 4 prints 2 for the fixed-point types and 1 for the integer types.

using System;
using ILGPU;
using ILGPU.FixedPrecision;
using ILGPU.Runtime;
using ILGPU.Vectors;

static class Kernels
{
    /// <summary>
    /// Returns twice the value of element k of the fixed-point vector of a lane.
    /// </summary>
    internal static int TwiceFixed(int index, int k)
    {
        if (index == 0)
            return 0;
        if (index == 1)
            return 4;
        if (index == 2)
            return 6;
        if (index == 3)
            return k % 2 == 0 ? 6 : 4;
        return 1;
    }

    /// <summary>
    /// Returns the value of element k of the integer vector of a lane.
    /// </summary>
    internal static int Integer(int index, int k)
    {
        if (index == 0)
            return 0;
        if (index == 1)
            return 2;
        if (index == 2)
            return 3;
        if (index == 3)
            return k % 2 == 0 ? 3 : 2;
        return k % 2 == 0 ? 1 : 0;
    }

    internal static int Mask(bool isInteger, bool isNormal, bool isOdd, bool isEven) =>
        (isInteger ? 1 : 0) | (isNormal ? 2 : 0) | (isOdd ? 4 : 0) | (isEven ? 8 : 0);

    internal static void StoreFixedInt2DPx2(
        int index, ArrayView1D<int, Stride1D.Dense> output)
    {
        var v = new FixedInt2DPx2(
            new FixedInt2DP(TwiceFixed(index, 0) * FixedInt2DP.Resolution / 2),
            new FixedInt2DP(TwiceFixed(index, 1) * FixedInt2DP.Resolution / 2));
        output[index * 6 + 0] = Mask(
            FixedInt2DPx2.IsInteger(v),
            FixedInt2DPx2.IsNormal(v),
            FixedInt2DPx2.IsOddInteger(v),
            FixedInt2DPx2.IsEvenInteger(v));
    }

    internal static void StoreFixedInt6DPx8(
        int index, ArrayView1D<int, Stride1D.Dense> output)
    {
        var v = new FixedInt6DPx8(
            new FixedInt6DP(TwiceFixed(index, 0) * FixedInt6DP.Resolution / 2),
            new FixedInt6DP(TwiceFixed(index, 1) * FixedInt6DP.Resolution / 2),
            new FixedInt6DP(TwiceFixed(index, 2) * FixedInt6DP.Resolution / 2),
            new FixedInt6DP(TwiceFixed(index, 3) * FixedInt6DP.Resolution / 2),
            new FixedInt6DP(TwiceFixed(index, 4) * FixedInt6DP.Resolution / 2),
            new FixedInt6DP(TwiceFixed(index, 5) * FixedInt6DP.Resolution / 2),
            new FixedInt6DP(TwiceFixed(index, 6) * FixedInt6DP.Resolution / 2),
            new FixedInt6DP(TwiceFixed(index, 7) * FixedInt6DP.Resolution / 2));
        output[index * 6 + 1] = Mask(
            FixedInt6DPx8.IsInteger(v),
            FixedInt6DPx8.IsNormal(v),
            FixedInt6DPx8.IsOddInteger(v),
            FixedInt6DPx8.IsEvenInteger(v));
    }

    internal static void StoreFixedLong8DPx4(
        int index, ArrayView1D<int, Stride1D.Dense> output)
    {
        var v = new FixedLong8DPx4(
            new FixedLong8DP((long)TwiceFixed(index, 0) * FixedLong8DP.Resolution / 2),
            new FixedLong8DP((long)TwiceFixed(index, 1) * FixedLong8DP.Resolution / 2),
            new FixedLong8DP((long)TwiceFixed(index, 2) * FixedLong8DP.Resolution / 2),
            new FixedLong8DP((long)TwiceFixed(index, 3) * FixedLong8DP.Resolution / 2));
        output[index * 6 + 2] = Mask(
            FixedLong8DPx4.IsInteger(v),
            FixedLong8DPx4.IsNormal(v),
            FixedLong8DPx4.IsOddInteger(v),
            FixedLong8DPx4.IsEvenInteger(v));
    }

    internal static void StoreInt8x2(
        int index, ArrayView1D<int, Stride1D.Dense> output)
    {
        var v = new Int8x2(
            (sbyte)Integer(index, 0),
            (sbyte)Integer(index, 1));
        output[index * 6 + 3] = Mask(
            Int8x2.IsInteger(v),
            Int8x2.IsNormal(v),
            Int8x2.IsOddInteger(v),
            Int8x2.IsEvenInteger(v));
    }

    internal static void StoreInt32x4(
        int index, ArrayView1D<int, Stride1D.Dense> output)
    {
        var v = new Int32x4(
            (int)Integer(index, 0),
            (int)Integer(index, 1),
            (int)Integer(index, 2),
            (int)Integer(index, 3));
        output[index * 6 + 4] = Mask(
            Int32x4.IsInteger(v),
            Int32x4.IsNormal(v),
            Int32x4.IsOddInteger(v),
            Int32x4.IsEvenInteger(v));
    }

    internal static void StoreUInt64x2(
        int index, ArrayView1D<int, Stride1D.Dense> output)
    {
        var v = new UInt64x2(
            (ulong)Integer(index, 0),
            (ulong)Integer(index, 1));
        output[index * 6 + 5] = Mask(
            UInt64x2.IsInteger(v),
            UInt64x2.IsNormal(v),
            UInt64x2.IsOddInteger(v),
            UInt64x2.IsEvenInteger(v));
    }

    public static void VectorPredicatesKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        StoreFixedInt2DPx2(index, output);
        StoreFixedInt6DPx8(index, output);
        StoreFixedLong8DPx4(index, output);
        StoreInt8x2(index, output);
        StoreInt32x4(index, output);
        StoreUInt64x2(index, output);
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

        using var output = stream.Allocate1D<int>(5 * 6);
        stream.Launch((Index1D)5, index => Kernels.VectorPredicatesKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

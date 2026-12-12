// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnaryIntOpKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Unary operations on integer types.
/// </summary>
static class UnaryIntOpKernels
{
    public static void NegKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> input,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, IUnaryNegationOperators<T, T>
    {
        result[index] = -input[index];
    }

    public static void NotKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> input,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, IBitwiseOperators<T, T, T>
    {
        result[index] = ~input[index];
    }

    /// <summary>
    /// Math and XMath Abs of sbyte and short values, widened to long and int and
    /// compared with zero: Abs of a minimum value wraps around to the minimum
    /// value, which is negative.
    /// </summary>
    public static void SmallIntAbsWidenedKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> sbytes,
        ArrayView1D<short, Stride1D.Dense> shorts,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs)
    {
        sbyte a = sbytes[index];
        short s = shorts[index];
        int offset = index * 6;
        longs[offset + 0] = XMath.Abs(a);
        longs[offset + 1] = System.Math.Abs(a);
        longs[offset + 2] = XMath.Abs(s);
        longs[offset + 3] = System.Math.Abs(s);
        longs[offset + 4] = XMath.Abs(a) < 0 ? 1 : 0;
        longs[offset + 5] = XMath.Abs(s) < 0 ? 1 : 0;
        ints[index * 2 + 0] = XMath.Abs(a);
        ints[index * 2 + 1] = XMath.Abs(s);
    }

    public static void AbsKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> input,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, INumber<T>
    {
        result[index] = T.Abs(input[index]);
    }

    /// <summary>
    /// Integer Abs results in signed operations: a division by a negative
    /// value, a negative sum widened to long, a comparison with a negative
    /// value, and sbyte, short and int results widened to long.
    /// </summary>
    public static void AbsSignedResultKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> sbytes,
        ArrayView1D<short, Stride1D.Dense> shorts,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs,
        ArrayView1D<long, Stride1D.Dense> result)
    {
        int offset = index * 7;
        int i = ints[index];
        long l = longs[index];
        result[offset + 0] = System.Math.Abs(i) / (i - 20);
        result[offset + 1] = System.Math.Abs(i) + (i - 20);
        result[offset + 2] = System.Math.Abs(i) < i - 20 ? 1 : 0;
        result[offset + 3] = System.Math.Abs(l) / (l - 20);
        result[offset + 4] = XMath.Abs(sbytes[index]);
        result[offset + 5] = XMath.Abs(shorts[index]);
        result[offset + 6] = System.Math.Abs(i);
    }

    /// <summary>
    /// Integer Abs of values that are the same for all threads: the minimum
    /// values of the types wrap around to themselves.
    /// </summary>
    public static void AbsUniformKernel(
        Index1D index,
        sbyte b,
        short s,
        int i,
        long l,
        ArrayView1D<long, Stride1D.Dense> result)
    {
        int offset = index * 4;
        result[offset + 0] = System.Math.Abs(b);
        result[offset + 1] = System.Math.Abs(s);
        result[offset + 2] = System.Math.Abs(i);
        result[offset + 3] = System.Math.Abs(l);
    }
}

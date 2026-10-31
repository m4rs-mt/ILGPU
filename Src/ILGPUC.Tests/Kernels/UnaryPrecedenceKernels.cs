// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnaryPrecedenceKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Unary operations and multiply-adds on uniform conditionals, which backends
/// may emit inline and must parenthesize, and conversions and binary operations
/// on them as controls.
/// </summary>
static class UnaryPrecedenceKernels
{
    public static void NegSelectIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p)
    {
        output[index] = -(p > 3 ? p : 7);
    }

    public static void NotSelectIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p)
    {
        output[index] = ~(p > 3 ? p : 7);
    }

    public static void NotSelectBoolKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        bool b = !(p > 3 ? q > 0 : q < -5);
        output[index] = b ^ (index.X > 2) ? 1 : 0;
    }

    public static void NegSelectLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output,
        long p)
    {
        output[index] = -(p > 3 ? p : 7L);
    }

    public static void NegSelectNegativeLiteralsKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p)
    {
        output[index] = -(p > 3 ? -1 : -2);
    }

    public static void NegSelectSByteKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> output,
        sbyte p)
    {
        output[index] = (sbyte)-(p > 3 ? p : (sbyte)-7);
    }

    public static void NotSelectShortKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> output,
        short p)
    {
        output[index] = (short)~(p > 3 ? p : (short)-7);
    }

    public static void NegSelectFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        float p)
    {
        output[index] = -(p > 3.0f ? p : 7.5f);
    }

    public static void NegSelectDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> output,
        double p)
    {
        output[index] = -(p > 3.0 ? p : 7.5);
    }

    public static void RcpSelectFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        float p)
    {
        output[index] = XMath.Rcp(p > 3.0f ? p : 0.5f);
    }

    public static void NegSelectHalfKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> output,
        Half p)
    {
        output[index] = -(p > (Half)3 ? p : (Half)7.5f);
    }

    public static void SqrtSelectHalfKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> output,
        Half p)
    {
        output[index] = XMath.Sqrt(p > (Half)3 ? p : (Half)2.25f);
    }

    public static void ConvertSelectKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output,
        int p)
    {
        output[index] = (long)(p > 3 ? p : -7) + (long)(float)(p > 3 ? -p : 7);
    }

    public static void AbsSelectIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p)
    {
        output[index] = XMath.Abs(p > 3 ? -p : 7);
    }

    public static void BinarySelectKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int p)
    {
        output[index] = 100 - (p > 3 ? p : 7) * 2;
    }

    public static void FusedMultiplyAddSelectKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        float p)
    {
        output[index] = MathF.FusedMultiplyAdd(
            p > 3.0f ? p : 2.0f,
            (float)index.X,
            p > 5.0f ? 1.0f : 0.5f);
    }

    public static void FusedMultiplyAddSelectHalfKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> output,
        ArrayView1D<Half, Stride1D.Dense> input,
        Half p)
    {
        output[index] = Half.FusedMultiplyAdd(
            p > (Half)3 ? p : (Half)2,
            input[index],
            p > (Half)5 ? (Half)1 : (Half)0.5f);
    }
}

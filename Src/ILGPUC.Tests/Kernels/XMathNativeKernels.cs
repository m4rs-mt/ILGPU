// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: XMathNativeKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Math functions that map to the native functions of each backend: cube
/// roots, truncation, rounding with each midpoint rounding mode, and sine and
/// cosine of the same value.
/// </summary>
static class XMathNativeKernels
{
    public static void FloatNativeMathKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float x = data[index];
        var (sin, cos) = MathF.SinCos(x);
        int i = index * 8;
        output[i] = MathF.Cbrt(x);
        output[i + 1] = MathF.Truncate(x);
        output[i + 2] = MathF.Round(x);
        output[i + 3] = XMath.RoundAwayFromZero(x);
        output[i + 4] = MathF.Round(x, MidpointRounding.AwayFromZero);
        output[i + 5] = MathF.Round(x, MidpointRounding.ToZero);
        output[i + 6] = sin;
        output[i + 7] = cos;
    }

    public static void DoubleNativeMathKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<double, Stride1D.Dense> output)
    {
        double x = data[index];
        var (sin, cos) = Math.SinCos(x);
        int i = index * 8;
        output[i] = Math.Cbrt(x);
        output[i + 1] = Math.Truncate(x);
        output[i + 2] = Math.Round(x);
        output[i + 3] = XMath.RoundAwayFromZero(x);
        output[i + 4] = Math.Round(x, MidpointRounding.AwayFromZero);
        output[i + 5] = Math.Round(x, MidpointRounding.ToZero);
        output[i + 6] = sin;
        output[i + 7] = cos;
    }

    public static void HalfNativeMathKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> data,
        ArrayView1D<Half, Stride1D.Dense> output)
    {
        Half x = data[index];
        var (sin, cos) = Half.SinCos(x);
        int i = index * 7;
        output[i] = Half.Cbrt(x);
        output[i + 1] = Half.Truncate(x);
        output[i + 2] = Half.Round(x);
        output[i + 3] = Half.Round(x, MidpointRounding.AwayFromZero);
        output[i + 4] = XMath.RoundToEven(x);
        output[i + 5] = sin;
        output[i + 6] = cos;
    }

    public static void FloatRoundDigitsInfinityKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> output,
        int digits)
    {
        float x = data[index];
        output[index * 2] = MathF.Round(x, digits, MidpointRounding.ToNegativeInfinity);
        output[index * 2 + 1] =
            MathF.Round(x, digits, MidpointRounding.ToPositiveInfinity);
    }

    public static void DoubleRoundDigitsInfinityKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<double, Stride1D.Dense> output,
        int digits)
    {
        double x = data[index];
        output[index * 2] = Math.Round(x, digits, MidpointRounding.ToNegativeInfinity);
        output[index * 2 + 1] =
            Math.Round(x, digits, MidpointRounding.ToPositiveInfinity);
    }
}

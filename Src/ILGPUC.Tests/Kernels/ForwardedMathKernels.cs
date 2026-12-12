// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ForwardedMathKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System;
using System.Numerics;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Library methods that call a remapped method, such as MathF.Sign, which calls
/// Math.Sign (remapped to XMath.Sign), float.Truncate and float.Cbrt, which call
/// MathF.Truncate and MathF.Cbrt (remapped to XMath.Truncate and XMath.Cbrt), and
/// int.Clamp, which calls Math.Clamp (remapped to XMath.Clamp).
/// </summary>
static class ForwardedMathKernels
{
    static int Sign<T>(T value) where T : INumber<T> => T.Sign(value);

    public static void FloatForwardedSignKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        float x = data[index];
        output[index] = MathF.Sign(x) + float.Sign(x) * 3 + Sign(x) * 9;
    }

    public static void DoubleForwardedSignKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        double x = data[index];
        output[index] = double.Sign(x) + Sign(x) * 3;
    }

    public static void FloatForwardedTruncateKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        float x = data[index];
        data[index] = float.Truncate(x) + (float.IsOddInteger(x) ? 1.0f : 0.0f);
    }

    public static void DoubleForwardedTruncateKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data)
    {
        double x = data[index];
        data[index] = double.Truncate(x) + (double.IsOddInteger(x) ? 1.0 : 0.0);
    }

    public static void FloatForwardedCbrtKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        data[index] = float.Cbrt(data[index]);
    }

    public static void DoubleForwardedCbrtKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data)
    {
        data[index] = double.Cbrt(data[index]);
    }

    public static void IntForwardedClampKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int min,
        int max)
    {
        data[index] = int.Clamp(data[index], min, max) + int.Sign(data[index]);
    }
}

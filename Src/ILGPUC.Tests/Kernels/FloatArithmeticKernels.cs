// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FloatArithmeticKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System.Numerics;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Floating-point arithmetic without a direct C operator.
/// </summary>
static class FloatArithmeticKernels
{
    public static void FloatRemKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> a,
        ArrayView1D<float, Stride1D.Dense> b,
        ArrayView1D<float, Stride1D.Dense> result)
    {
        result[index] = a[index] % b[index];
    }

    public static void DoubleRemKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> a,
        ArrayView1D<double, Stride1D.Dense> b,
        ArrayView1D<double, Stride1D.Dense> result)
    {
        result[index] = a[index] % b[index];
    }

    public static void FloatMinMaxKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> a,
        ArrayView1D<float, Stride1D.Dense> b,
        ArrayView1D<float, Stride1D.Dense> result)
    {
        result[index] = System.MathF.Max(a[index], b[index]) -
            System.MathF.Min(a[index], b[index]);
    }

    public static void DoubleMinMaxKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> a,
        ArrayView1D<double, Stride1D.Dense> b,
        ArrayView1D<double, Stride1D.Dense> result)
    {
        result[index] = System.Math.Max(a[index], b[index]) -
            System.Math.Min(a[index], b[index]);
    }

    public static void FloatTruncateRoundKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        float x = data[index];
        data[index] = System.MathF.Truncate(x) + System.MathF.Round(x) +
            System.MathF.Round(x, System.MidpointRounding.AwayFromZero) +
            System.MathF.Round(x, 2);
    }

    public static void DoubleTruncateRoundKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data)
    {
        double x = data[index];
        data[index] = System.Math.Truncate(x) + System.Math.Round(x) +
            System.Math.Round(x, System.MidpointRounding.AwayFromZero) +
            System.Math.Round(x, 2);
    }

    public static void FloatLogBaseKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> a,
        ArrayView1D<float, Stride1D.Dense> b,
        ArrayView1D<float, Stride1D.Dense> result)
    {
        result[index] = XMath.Log(a[index], b[index]);
    }

    public static void DoubleLogBaseKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> a,
        ArrayView1D<double, Stride1D.Dense> b,
        ArrayView1D<double, Stride1D.Dense> result)
    {
        result[index] = XMath.Log(a[index], b[index]);
    }

    public static void HalfLogBaseKernel(
        Index1D index,
        ArrayView1D<System.Half, Stride1D.Dense> a,
        ArrayView1D<System.Half, Stride1D.Dense> b,
        ArrayView1D<System.Half, Stride1D.Dense> result)
    {
        result[index] = System.Half.Log(a[index], b[index]);
    }

    public static void FloatReciprocalEstimateKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        float uniform)
    {
        float x = data[index];
        data[index] = System.MathF.ReciprocalEstimate(x) +
            System.MathF.ReciprocalSqrtEstimate(x) +
            float.ReciprocalEstimate(uniform) +
            float.ReciprocalSqrtEstimate(uniform);
    }

    public static void FloatMultiplyAddEstimateKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        float uniform)
    {
        float x = data[index];
        data[index] = float.MultiplyAddEstimate(x, uniform, data[index + 1]) +
            float.Lerp(x, data[index + 1], uniform);
    }

    public static void DoubleMultiplyAddEstimateKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        double uniform)
    {
        double x = data[index];
        data[index] = double.MultiplyAddEstimate(x, uniform, data[index + 1]) +
            double.Lerp(x, data[index + 1], uniform);
    }

    public static void FloatClampNativeKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        data[index] = float.ClampNative(data[index], data[index + 1], data[index + 2]);
    }

    public static void DoubleClampNativeKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data)
    {
        data[index] = double.ClampNative(data[index], data[index + 1], data[index + 2]);
    }

    public static void FloatClampKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        data[index] = float.Clamp(data[index], data[index + 1], data[index + 2]) +
            Clamp(data[index], data[index + 1], data[index + 2]);
    }

    public static void DoubleClampKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data)
    {
        data[index] = double.Clamp(data[index], data[index + 1], data[index + 2]) +
            Clamp(data[index], data[index + 1], data[index + 2]);
    }

    private static T Clamp<T>(T value, T min, T max) where T : INumber<T> =>
        T.Clamp(value, min, max);

    public static void MathClampFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        data[index] = System.Math.Clamp(data[index], data[index + 1], data[index + 2]);
    }

    public static void MathClampDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data)
    {
        data[index] = System.Math.Clamp(data[index], data[index + 1], data[index + 2]);
    }

    public static void HalfAbsIsNaNKernel(
        Index1D index,
        ArrayView1D<System.Half, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        result[index] = System.Half.IsNaN(data[index]) ? 1 : 0;
        data[index] = System.Half.Abs(data[index]);
    }

    // Float simplifications with constants (see FloatSimplificationIRTests)

    public static void FloatAddPositiveZeroKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = data[index] + 0.0f;

    public static void FloatAddNegativeZeroKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = data[index] + -0.0f;

    public static void FloatSubPositiveZeroFromKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = 0.0f - data[index];

    public static void FloatSubNegativeZeroFromKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = -0.0f - data[index];

    public static void FloatSubPositiveZeroKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = data[index] - 0.0f;

    public static void FloatSubNegativeZeroKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = data[index] - -0.0f;

    public static void FloatNestedAddKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = (data[index] + 1e8f) + 3.0f;

    public static void FloatNestedSubKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = (data[index] - 1e8f) - 3.0f;

    public static void FloatNestedMulKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = (data[index] * 3.0f) * 0.1f;

    public static void IntNestedAddKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] = (data[index] + 5) + 7;

    public static void FloatAtan2LogBaseKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> a,
        ArrayView1D<float, Stride1D.Dense> b,
        ArrayView1D<float, Stride1D.Dense> result,
        float uniformA,
        float uniformB)
    {
        result[index] = System.MathF.Atan2(a[index], b[index]) +
            System.MathF.Log(a[index], b[index]) +
            XMath.Atan2(uniformA, uniformB) +
            XMath.Log(uniformA, uniformB);
    }
}

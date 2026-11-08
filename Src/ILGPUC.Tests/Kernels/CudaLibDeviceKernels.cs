// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaLibDeviceKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using System;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Calls of <see cref="CudaLibDevice"/> functions, which call functions of the CUDA
/// math API by their names. Only the CUDA backend provides them: every kernel checks
/// <see cref="CudaLibDevice.IsSupported"/>, so that the calls are removed for the
/// other backends.
/// </summary>
static class CudaLibDeviceKernels
{
    /// <summary>
    /// Math functions, for example <c>sinf</c>, <c>erfinvf</c> and <c>yn</c>.
    /// </summary>
    public static void MathFunctionKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<double, Stride1D.Dense> doubles)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        float x = floats[index];
        double y = doubles[index];
        floats[index] = CudaLibDevice.Sin(x) + CudaLibDevice.ErfInv(x) +
            CudaLibDevice.SinPi(x) + CudaLibDevice.CopySign(x, -1.0f) +
            CudaLibDevice.YN(2, x);
        doubles[index] = CudaLibDevice.Sin(y) + CudaLibDevice.Tgamma(y) +
            CudaLibDevice.Rcbrt(y) + CudaLibDevice.NextAfter(y, 0.0) +
            CudaLibDevice.Normcdf(y);
    }

    /// <summary>
    /// Operations and conversions with a rounding mode, for example
    /// <c>__fadd_rd</c> and <c>__double2float_rz</c>.
    /// </summary>
    public static void RoundingModeKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<double, Stride1D.Dense> doubles,
        ArrayView1D<long, Stride1D.Dense> longs)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        float x = floats[index];
        double y = doubles[index];
        floats[index] = CudaLibDevice.AddRoundDown(x, 1.0f) +
            CudaLibDevice.DivRoundUp(x, 3.0f) +
            CudaLibDevice.FusedMultiplyAddRoundZero(x, x, 1.0f) +
            CudaLibDevice.SqrtRoundEven(x) +
            CudaLibDevice.DoubleToFloatRoundZero(y) +
            CudaLibDevice.IntToFloatRoundDown((int)longs[index]);
        doubles[index] = CudaLibDevice.MulRoundUp(y, y) +
            CudaLibDevice.RcpRoundDown(y) +
            CudaLibDevice.ULongToDoubleRoundUp((ulong)longs[index]);
        longs[index] = CudaLibDevice.DoubleToLongRoundUp(y) +
            CudaLibDevice.FloatToIntRoundEven(x);
    }

    /// <summary>
    /// Fast approximations, for example <c>__sinf</c> and <c>__fdividef</c>.
    /// </summary>
    public static void FastMathKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        float x = floats[index];
        CudaLibDevice.FastSinCos(x, out float sin, out float cos);
        floats[index] = CudaLibDevice.FastSin(x) + CudaLibDevice.FastExp(x) +
            CudaLibDevice.FastDivide(x, 3.0f) + CudaLibDevice.FastPow(x, 2.0f) +
            sin + cos;
    }

    /// <summary>
    /// Integer and bit operations, for example <c>__brev</c> and <c>__byte_perm</c>.
    /// </summary>
    public static void IntegerKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<uint, Stride1D.Dense> uints,
        ArrayView1D<long, Stride1D.Dense> longs)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        int k = ints[index];
        uint v = uints[index];
        long m = longs[index];
        ints[index] = CudaLibDevice.BitReverse(k) +
            CudaLibDevice.BytePerm(k, 7, 0x3210) +
            CudaLibDevice.PopCount(k) + CudaLibDevice.CountLeadingZero(k) +
            CudaLibDevice.FindFirstSet(m) + CudaLibDevice.MulHi(k, k) +
            CudaLibDevice.Hadd(k, 1);
        uints[index] = CudaLibDevice.Max(v, 3u) + CudaLibDevice.Mul24(v, v) +
            CudaLibDevice.Rhadd(v, 1u) + CudaLibDevice.Sad(k, 1, v);
        longs[index] = CudaLibDevice.BitReverse(m) + CudaLibDevice.Abs(m) +
            CudaLibDevice.Mul64Hi(m, m);
    }

    /// <summary>
    /// Reinterpretations and classifications, for example <c>__float_as_int</c>
    /// and <c>__isnan</c>.
    /// </summary>
    public static void ReinterpretKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<double, Stride1D.Dense> doubles,
        ArrayView1D<int, Stride1D.Dense> ints)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        float x = floats[index];
        double y = doubles[index];
        ints[index] = CudaLibDevice.FloatAsInt(x) + CudaLibDevice.DoubleToHiInt(y) +
            CudaLibDevice.IsNaN(y) + CudaLibDevice.IsFinite(y) +
            CudaLibDevice.SignBit(y) + CudaLibDevice.IsFinite(x) +
            CudaLibDevice.IsInfinity(x);
        doubles[index] = CudaLibDevice.HiLoIntToDouble(ints[index], 0);
        floats[index] = CudaLibDevice.IntAsFloat(ints[index]);
    }

    /// <summary>
    /// Functions with out parameters, which receive pointers to local variables,
    /// for example <c>sincosf</c> and <c>frexp</c>.
    /// </summary>
    public static void OutParameterKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<double, Stride1D.Dense> doubles,
        ArrayView1D<int, Stride1D.Dense> ints)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        float x = floats[index];
        double y = doubles[index];
        CudaLibDevice.SinCos(x, out float sin, out float cos);
        CudaLibDevice.SinCosPi(y, out double sinPi, out double cosPi);
        double mantissa = CudaLibDevice.Frexp(y, out int exponent);
        float fraction = CudaLibDevice.Modf(x, out float integral);
        float remainder = CudaLibDevice.RemQuo(x, 3.0f, out int quotient);
        floats[index] = sin + cos + fraction + integral + remainder;
        doubles[index] = sinPi + cosPi + mantissa;
        ints[index] = exponent + quotient;
    }

    /// <summary>
    /// Conversions from and to half values: <c>__float2half_rn</c> and
    /// <c>__half2float</c>.
    /// </summary>
    public static void HalfKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        Half half = CudaLibDevice.FloatToHalfRoundEven(floats[index]);
        floats[index] = CudaLibDevice.HalfToFloat(half);
    }

    /// <summary>
    /// Powers with an integer exponent, which call <c>pow</c> and <c>powf</c> with
    /// the exponent converted to the type of the base.
    /// </summary>
    public static void PowIntKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<double, Stride1D.Dense> doubles,
        ArrayView1D<int, Stride1D.Dense> ints)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        int n = ints[index];
        floats[index] = CudaLibDevice.Pow(floats[index], n);
        doubles[index] = CudaLibDevice.Pow(doubles[index], n);
    }

    /// <summary>
    /// Functions whose names and types follow the CUDA functions they call, for
    /// example <c>Atan2(y, x)</c> for <c>atan2</c> and <c>Lgamma</c> for
    /// <c>lgamma</c>.
    /// </summary>
    public static void NamedLikeCudaKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<double, Stride1D.Dense> doubles,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<uint, Stride1D.Dense> uints)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        float x = floats[index];
        double y = doubles[index];
        int k = ints[index];
        uint v = uints[index];
        floats[index] = CudaLibDevice.Atan2(x, 1.0f) + CudaLibDevice.Ldexp(x, k) +
            CudaLibDevice.Lgamma(x) + CudaLibDevice.UIntToFloatRoundDown(v);
        doubles[index] = CudaLibDevice.Atan2(y, 1.0) +
            CudaLibDevice.Frexp(y, out int exponent) +
            CudaLibDevice.ULongToDoubleRoundEven((ulong)v) +
            CudaLibDevice.UIntToDoubleRoundEven(v);
        ints[index] = exponent + CudaLibDevice.FindFirstSet(k) +
            CudaLibDevice.CountLeadingZero((long)k) + CudaLibDevice.IsFinite(x);
        uints[index] = CudaLibDevice.Hadd(v, 1u);
    }

    /// <summary>
    /// Uses a CUDA function on Cuda accelerators and the XMath function otherwise.
    /// </summary>
    public static void FallbackKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats)
    {
        float x = floats[index];
        floats[index] = CudaLibDevice.IsSupported
            ? CudaLibDevice.FastSin(x)
            : XMath.Sin(x);
    }
}

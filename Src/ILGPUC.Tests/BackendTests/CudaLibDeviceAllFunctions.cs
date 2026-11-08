// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaLibDeviceAllFunctions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using System;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// A kernel that calls every <see cref="CudaLibDevice"/> function. It is not in
/// Kernels/, as nvcc takes several times as long to compile it as other kernels.
/// </summary>
static class CudaLibDeviceAllFunctions
{
    /// <summary>
    /// Calls every <see cref="CudaLibDevice"/> function, each commented with the
    /// CUDA function it calls.
    /// </summary>
    public static void AllFunctionsKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<double, Stride1D.Dense> doubles,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs)
    {
        if (!CudaLibDevice.IsSupported)
            return;
        float x = floats[index];
        double y = doubles[index];
        int k = ints[index];
        uint v = (uint)k;
        long m = longs[index];
        ulong w = (ulong)m;
        Half h = (Half)x;
        float f = 0.0f;
        double d = 0.0;
        int n = 0;
        uint u = 0;
        long l = 0;
        ulong w2 = 0;
        n += CudaLibDevice.Abs(k); // abs
        d += CudaLibDevice.Acos(y); // acos
        f += CudaLibDevice.Acos(x); // acosf
        d += CudaLibDevice.Acosh(y); // acosh
        f += CudaLibDevice.Acosh(x); // acoshf
        d += CudaLibDevice.Asin(y); // asin
        f += CudaLibDevice.Asin(x); // asinf
        d += CudaLibDevice.Asinh(y); // asinh
        f += CudaLibDevice.Asinh(x); // asinhf
        d += CudaLibDevice.Atan(y); // atan
        d += CudaLibDevice.Atan2(y, y); // atan2
        f += CudaLibDevice.Atan2(x, x); // atan2f
        f += CudaLibDevice.Atan(x); // atanf
        d += CudaLibDevice.Atanh(y); // atanh
        f += CudaLibDevice.Atanh(x); // atanhf
        n += CudaLibDevice.BitReverse(k); // __brev
        l += CudaLibDevice.BitReverse(m); // __brevll
        n += CudaLibDevice.BytePerm(k, k, k); // __byte_perm
        d += CudaLibDevice.Cbrt(y); // cbrt
        f += CudaLibDevice.Cbrt(x); // cbrtf
        d += CudaLibDevice.Ceil(y); // ceil
        f += CudaLibDevice.Ceil(x); // ceilf
        n += CudaLibDevice.CountLeadingZero(k); // __clz
        n += CudaLibDevice.CountLeadingZero(m); // __clzll
        d += CudaLibDevice.CopySign(y, y); // copysign
        f += CudaLibDevice.CopySign(x, x); // copysignf
        d += CudaLibDevice.Cos(y); // cos
        f += CudaLibDevice.Cos(x); // cosf
        d += CudaLibDevice.Cosh(y); // cosh
        f += CudaLibDevice.Cosh(x); // coshf
        d += CudaLibDevice.CosPi(y); // cospi
        f += CudaLibDevice.CosPi(x); // cospif
        d += CudaLibDevice.AddRoundDown(y, y); // __dadd_rd
        d += CudaLibDevice.AddRoundEven(y, y); // __dadd_rn
        d += CudaLibDevice.AddRoundUp(y, y); // __dadd_ru
        d += CudaLibDevice.AddRoundZero(y, y); // __dadd_rz
        d += CudaLibDevice.DivRoundDown(y, y); // __ddiv_rd
        d += CudaLibDevice.DivRoundEven(y, y); // __ddiv_rn
        d += CudaLibDevice.DivRoundUp(y, y); // __ddiv_ru
        d += CudaLibDevice.DivRoundZero(y, y); // __ddiv_rz
        d += CudaLibDevice.MulRoundDown(y, y); // __dmul_rd
        d += CudaLibDevice.MulRoundEven(y, y); // __dmul_rn
        d += CudaLibDevice.MulRoundUp(y, y); // __dmul_ru
        d += CudaLibDevice.MulRoundZero(y, y); // __dmul_rz
        f += CudaLibDevice.DoubleToFloatRoundDown(y); // __double2float_rd
        f += CudaLibDevice.DoubleToFloatRoundEven(y); // __double2float_rn
        f += CudaLibDevice.DoubleToFloatRoundUp(y); // __double2float_ru
        f += CudaLibDevice.DoubleToFloatRoundZero(y); // __double2float_rz
        n += CudaLibDevice.DoubleToHiInt(y); // __double2hiint
        n += CudaLibDevice.DoubleToIntRoundDown(y); // __double2int_rd
        n += CudaLibDevice.DoubleToIntRoundEven(y); // __double2int_rn
        n += CudaLibDevice.DoubleToIntRoundUp(y); // __double2int_ru
        n += CudaLibDevice.DoubleToIntRoundZero(y); // __double2int_rz
        l += CudaLibDevice.DoubleToLongRoundDown(y); // __double2ll_rd
        l += CudaLibDevice.DoubleToLongRoundEven(y); // __double2ll_rn
        l += CudaLibDevice.DoubleToLongRoundUp(y); // __double2ll_ru
        l += CudaLibDevice.DoubleToLongRoundZero(y); // __double2ll_rz
        n += CudaLibDevice.DoubleToLoInt(y); // __double2loint
        u += CudaLibDevice.DoubleToUIntRoundDown(y); // __double2uint_rd
        u += CudaLibDevice.DoubleToUIntRoundEven(y); // __double2uint_rn
        u += CudaLibDevice.DoubleToUIntRoundUp(y); // __double2uint_ru
        u += CudaLibDevice.DoubleToUIntRoundZero(y); // __double2uint_rz
        w2 += CudaLibDevice.DoubleToULongRoundDown(y); // __double2ull_rd
        w2 += CudaLibDevice.DoubleToULongRoundEven(y); // __double2ull_rn
        w2 += CudaLibDevice.DoubleToULongRoundUp(y); // __double2ull_ru
        w2 += CudaLibDevice.DoubleToULongRoundZero(y); // __double2ull_rz
        l += CudaLibDevice.DoubleAsLong(y); // __double_as_longlong
        d += CudaLibDevice.RcpRoundDown(y); // __drcp_rd
        d += CudaLibDevice.RcpRoundEven(y); // __drcp_rn
        d += CudaLibDevice.RcpRoundUp(y); // __drcp_ru
        d += CudaLibDevice.RcpRoundZero(y); // __drcp_rz
        d += CudaLibDevice.SqrtRoundDown(y); // __dsqrt_rd
        d += CudaLibDevice.SqrtRoundEven(y); // __dsqrt_rn
        d += CudaLibDevice.SqrtRoundUp(y); // __dsqrt_ru
        d += CudaLibDevice.SqrtRoundZero(y); // __dsqrt_rz
        d += CudaLibDevice.Erf(y); // erf
        d += CudaLibDevice.Erfc(y); // erfc
        f += CudaLibDevice.Erfc(x); // erfcf
        d += CudaLibDevice.ErfcInv(y); // erfcinv
        f += CudaLibDevice.ErfcInv(x); // erfcinvf
        d += CudaLibDevice.Erfcx(y); // erfcx
        f += CudaLibDevice.Erfcx(x); // erfcxf
        f += CudaLibDevice.Erf(x); // erff
        d += CudaLibDevice.ErfInv(y); // erfinv
        f += CudaLibDevice.ErfInv(x); // erfinvf
        d += CudaLibDevice.Exp(y); // exp
        d += CudaLibDevice.Exp10(y); // exp10
        f += CudaLibDevice.Exp10(x); // exp10f
        d += CudaLibDevice.Exp2(y); // exp2
        f += CudaLibDevice.Exp2(x); // exp2f
        f += CudaLibDevice.Exp(x); // expf
        d += CudaLibDevice.Expm1(y); // expm1
        f += CudaLibDevice.Expm1(x); // expm1f
        d += CudaLibDevice.Abs(y); // fabs
        f += CudaLibDevice.Abs(x); // fabsf
        f += CudaLibDevice.AddRoundDown(x, x); // __fadd_rd
        f += CudaLibDevice.AddRoundEven(x, x); // __fadd_rn
        f += CudaLibDevice.AddRoundUp(x, x); // __fadd_ru
        f += CudaLibDevice.AddRoundZero(x, x); // __fadd_rz
        f += CudaLibDevice.FastCos(x); // __cosf
        f += CudaLibDevice.FastExp10(x); // __exp10f
        f += CudaLibDevice.FastExp(x); // __expf
        f += CudaLibDevice.FastDivide(x, x); // __fdividef
        f += CudaLibDevice.FastLog10(x); // __log10f
        f += CudaLibDevice.FastLog2(x); // __log2f
        f += CudaLibDevice.FastLog(x); // __logf
        f += CudaLibDevice.FastPow(x, x); // __powf
        CudaLibDevice.FastSinCos(x, out float r1, out float r2); // __sincosf
        f += r1;
        f += r2;
        f += CudaLibDevice.FastSin(x); // __sinf
        f += CudaLibDevice.FastTan(x); // __tanf
        d += CudaLibDevice.Dim(y, y); // fdim
        f += CudaLibDevice.Dim(x, x); // fdimf
        f += CudaLibDevice.DivRoundDown(x, x); // __fdiv_rd
        f += CudaLibDevice.DivRoundEven(x, x); // __fdiv_rn
        f += CudaLibDevice.DivRoundUp(x, x); // __fdiv_ru
        f += CudaLibDevice.DivRoundZero(x, x); // __fdiv_rz
        n += CudaLibDevice.FindFirstSet(k); // __ffs
        n += CudaLibDevice.FindFirstSet(m); // __ffsll
        n += CudaLibDevice.IsFinite(x); // __finitef
        f += (float)CudaLibDevice.FloatToHalfRoundEven(x); // __float2half_rn
        n += CudaLibDevice.FloatToIntRoundDown(x); // __float2int_rd
        n += CudaLibDevice.FloatToIntRoundEven(x); // __float2int_rn
        n += CudaLibDevice.FloatToIntRoundUp(x); // __float2int_ru
        n += CudaLibDevice.FloatToIntRoundZero(x); // __float2int_rz
        l += CudaLibDevice.FloatToLongRoundDown(x); // __float2ll_rd
        l += CudaLibDevice.FloatToLongRoundEven(x); // __float2ll_rn
        l += CudaLibDevice.FloatToLongRoundUp(x); // __float2ll_ru
        l += CudaLibDevice.FloatToLongRoundZero(x); // __float2ll_rz
        u += CudaLibDevice.FloatToUIntRoundDown(x); // __float2uint_rd
        u += CudaLibDevice.FloatToUIntRoundEven(x); // __float2uint_rn
        u += CudaLibDevice.FloatToUIntRoundUp(x); // __float2uint_ru
        u += CudaLibDevice.FloatToUIntRoundZero(x); // __float2uint_rz
        w2 += CudaLibDevice.FloatToULongRoundDown(x); // __float2ull_rd
        w2 += CudaLibDevice.FloatToULongRoundEven(x); // __float2ull_rn
        w2 += CudaLibDevice.FloatToULongRoundUp(x); // __float2ull_ru
        w2 += CudaLibDevice.FloatToULongRoundZero(x); // __float2ull_rz
        n += CudaLibDevice.FloatAsInt(x); // __float_as_int
        d += CudaLibDevice.Floor(y); // floor
        f += CudaLibDevice.Floor(x); // floorf
        d += CudaLibDevice.FusedMultiplyAdd(y, y, y); // fma
        d += CudaLibDevice.FusedMultiplyAddRoundDown(y, y, y); // __fma_rd
        d += CudaLibDevice.FusedMultiplyAddRoundEven(y, y, y); // __fma_rn
        d += CudaLibDevice.FusedMultiplyAddRoundUp(y, y, y); // __fma_ru
        d += CudaLibDevice.FusedMultiplyAddRoundZero(y, y, y); // __fma_rz
        f += CudaLibDevice.FusedMultiplyAdd(x, x, x); // fmaf
        f += CudaLibDevice.FusedMultiplyAddRoundDown(x, x, x); // __fmaf_rd
        f += CudaLibDevice.FusedMultiplyAddRoundEven(x, x, x); // __fmaf_rn
        f += CudaLibDevice.FusedMultiplyAddRoundUp(x, x, x); // __fmaf_ru
        f += CudaLibDevice.FusedMultiplyAddRoundZero(x, x, x); // __fmaf_rz
        d += CudaLibDevice.Max(y, y); // fmax
        f += CudaLibDevice.Max(x, x); // fmaxf
        d += CudaLibDevice.Min(y, y); // fmin
        f += CudaLibDevice.Min(x, x); // fminf
        d += CudaLibDevice.Fmod(y, y); // fmod
        f += CudaLibDevice.Fmod(x, x); // fmodf
        f += CudaLibDevice.MulRoundDown(x, x); // __fmul_rd
        f += CudaLibDevice.MulRoundEven(x, x); // __fmul_rn
        f += CudaLibDevice.MulRoundUp(x, x); // __fmul_ru
        f += CudaLibDevice.MulRoundZero(x, x); // __fmul_rz
        f += CudaLibDevice.RcpRoundDown(x); // __frcp_rd
        f += CudaLibDevice.RcpRoundEven(x); // __frcp_rn
        f += CudaLibDevice.RcpRoundUp(x); // __frcp_ru
        f += CudaLibDevice.RcpRoundZero(x); // __frcp_rz
        d += CudaLibDevice.Frexp(y, out int r3); // frexp
        n += r3;
        f += CudaLibDevice.Frexp(x, out int r4); // frexpf
        n += r4;
        f += CudaLibDevice.RsqrtRoundEven(x); // __frsqrt_rn
        f += CudaLibDevice.SqrtRoundDown(x); // __fsqrt_rd
        f += CudaLibDevice.SqrtRoundEven(x); // __fsqrt_rn
        f += CudaLibDevice.SqrtRoundUp(x); // __fsqrt_ru
        f += CudaLibDevice.SqrtRoundZero(x); // __fsqrt_rz
        f += CudaLibDevice.SubRoundDown(x, x); // __fsub_rd
        f += CudaLibDevice.SubRoundEven(x, x); // __fsub_rn
        f += CudaLibDevice.SubRoundUp(x, x); // __fsub_ru
        f += CudaLibDevice.SubRoundZero(x, x); // __fsub_rz
        n += CudaLibDevice.Hadd(k, k); // __hadd
        f += CudaLibDevice.HalfToFloat(h); // __half2float
        d += CudaLibDevice.HiLoIntToDouble(k, k); // __hiloint2double
        d += CudaLibDevice.Hypot(y, y); // hypot
        f += CudaLibDevice.Hypot(x, x); // hypotf
        n += CudaLibDevice.ILogB(y); // ilogb
        n += CudaLibDevice.ILogB(x); // ilogbf
        d += CudaLibDevice.IntToDoubleRoundEven(k); // __int2double_rn
        f += CudaLibDevice.IntToFloatRoundDown(k); // __int2float_rd
        f += CudaLibDevice.IntToFloatRoundEven(k); // __int2float_rn
        f += CudaLibDevice.IntToFloatRoundUp(k); // __int2float_ru
        f += CudaLibDevice.IntToFloatRoundZero(k); // __int2float_rz
        f += CudaLibDevice.IntAsFloat(k); // __int_as_float
        n += CudaLibDevice.IsFinite(y); // __finite
        n += CudaLibDevice.IsInfinity(y); // __isinf
        n += CudaLibDevice.IsInfinity(x); // __isinff
        n += CudaLibDevice.IsNaN(y); // __isnan
        n += CudaLibDevice.IsNaN(x); // __isnanf
        d += CudaLibDevice.J0(y); // j0
        f += CudaLibDevice.J0(x); // j0f
        d += CudaLibDevice.J1(y); // j1
        f += CudaLibDevice.J1(x); // j1f
        d += CudaLibDevice.JN(k, y); // jn
        f += CudaLibDevice.JN(k, x); // jnf
        d += CudaLibDevice.Ldexp(y, k); // ldexp
        f += CudaLibDevice.Ldexp(x, k); // ldexpf
        d += CudaLibDevice.Lgamma(y); // lgamma
        f += CudaLibDevice.Lgamma(x); // lgammaf
        d += CudaLibDevice.LongToDoubleRoundDown(m); // __ll2double_rd
        d += CudaLibDevice.LongToDoubleRoundEven(m); // __ll2double_rn
        d += CudaLibDevice.LongToDoubleRoundUp(m); // __ll2double_ru
        d += CudaLibDevice.LongToDoubleRoundZero(m); // __ll2double_rz
        f += CudaLibDevice.LongToFloatRoundDown(m); // __ll2float_rd
        f += CudaLibDevice.LongToFloatRoundEven(m); // __ll2float_rn
        f += CudaLibDevice.LongToFloatRoundUp(m); // __ll2float_ru
        f += CudaLibDevice.LongToFloatRoundZero(m); // __ll2float_rz
        l += CudaLibDevice.Abs(m); // llabs
        l += CudaLibDevice.Max(m, m); // llmax
        l += CudaLibDevice.Min(m, m); // llmin
        l += CudaLibDevice.LLRint(y); // llrint
        l += CudaLibDevice.LLRint(x); // llrintf
        l += CudaLibDevice.LLRound(y); // llround
        l += CudaLibDevice.LLRound(x); // llroundf
        d += CudaLibDevice.Log(y); // log
        d += CudaLibDevice.Log10(y); // log10
        f += CudaLibDevice.Log10(x); // log10f
        d += CudaLibDevice.Log1P(y); // log1p
        f += CudaLibDevice.Log1P(x); // log1pf
        d += CudaLibDevice.Log2(y); // log2
        f += CudaLibDevice.Log2(x); // log2f
        d += CudaLibDevice.LogB(y); // logb
        f += CudaLibDevice.LogB(x); // logbf
        f += CudaLibDevice.Log(x); // logf
        d += CudaLibDevice.LongAsDouble(m); // __longlong_as_double
        n += CudaLibDevice.Max(k, k); // max
        n += CudaLibDevice.Min(k, k); // min
        d += CudaLibDevice.Modf(y, out double r5); // modf
        d += r5;
        f += CudaLibDevice.Modf(x, out float r6); // modff
        f += r6;
        n += CudaLibDevice.Mul24(k, k); // __mul24
        l += CudaLibDevice.Mul64Hi(m, m); // __mul64hi
        n += CudaLibDevice.MulHi(k, k); // __mulhi
        d += CudaLibDevice.NearbyInt(y); // nearbyint
        f += CudaLibDevice.NearbyInt(x); // nearbyintf
        d += CudaLibDevice.NextAfter(y, y); // nextafter
        f += CudaLibDevice.NextAfter(x, x); // nextafterf
        d += CudaLibDevice.Normcdf(y); // normcdf
        f += CudaLibDevice.Normcdf(x); // normcdff
        d += CudaLibDevice.NormcdfInv(y); // normcdfinv
        f += CudaLibDevice.NormcdfInv(x); // normcdfinvf
        n += CudaLibDevice.PopCount(k); // __popc
        n += CudaLibDevice.PopCount(m); // __popcll
        d += CudaLibDevice.Pow(y, y); // pow
        f += CudaLibDevice.Pow(x, x); // powf
        d += CudaLibDevice.Pow(y, k); // pow
        f += CudaLibDevice.Pow(x, k); // powf
        d += CudaLibDevice.Rcbrt(y); // rcbrt
        f += CudaLibDevice.Rcbrt(x); // rcbrtf
        d += CudaLibDevice.Remainder(y, y); // remainder
        f += CudaLibDevice.Remainder(x, x); // remainderf
        d += CudaLibDevice.RemQuo(y, y, out int r7); // remquo
        n += r7;
        f += CudaLibDevice.RemQuo(x, x, out int r8); // remquof
        n += r8;
        n += CudaLibDevice.Rhadd(k, k); // __rhadd
        d += CudaLibDevice.Rint(y); // rint
        f += CudaLibDevice.Rint(x); // rintf
        d += CudaLibDevice.Round(y); // round
        f += CudaLibDevice.Round(x); // roundf
        d += CudaLibDevice.Rsqrt(y); // rsqrt
        f += CudaLibDevice.Rsqrt(x); // rsqrtf
        u += CudaLibDevice.Sad(k, k, v); // __sad
        f += CudaLibDevice.Saturate(x); // __saturatef
        d += CudaLibDevice.Scalbn(y, k); // scalbn
        f += CudaLibDevice.Scalbn(x, k); // scalbnf
        n += CudaLibDevice.SignBit(y); // __signbit
        n += CudaLibDevice.SignBit(x); // __signbitf
        d += CudaLibDevice.Sin(y); // sin
        CudaLibDevice.SinCos(y, out double r9, out double r10); // sincos
        d += r9;
        d += r10;
        CudaLibDevice.SinCos(x, out float r11, out float r12); // sincosf
        f += r11;
        f += r12;
        CudaLibDevice.SinCosPi(y, out double r13, out double r14); // sincospi
        d += r13;
        d += r14;
        CudaLibDevice.SinCosPi(x, out float r15, out float r16); // sincospif
        f += r15;
        f += r16;
        f += CudaLibDevice.Sin(x); // sinf
        d += CudaLibDevice.Sinh(y); // sinh
        f += CudaLibDevice.Sinh(x); // sinhf
        d += CudaLibDevice.SinPi(y); // sinpi
        f += CudaLibDevice.SinPi(x); // sinpif
        d += CudaLibDevice.Sqrt(y); // sqrt
        f += CudaLibDevice.Sqrt(x); // sqrtf
        d += CudaLibDevice.Tan(y); // tan
        f += CudaLibDevice.Tan(x); // tanf
        d += CudaLibDevice.Tanh(y); // tanh
        f += CudaLibDevice.Tanh(x); // tanhf
        d += CudaLibDevice.Tgamma(y); // tgamma
        f += CudaLibDevice.Tgamma(x); // tgammaf
        d += CudaLibDevice.Trunc(y); // trunc
        f += CudaLibDevice.Trunc(x); // truncf
        u += CudaLibDevice.Hadd(v, v); // __uhadd
        d += CudaLibDevice.UIntToDoubleRoundEven(v); // __uint2double_rn
        f += CudaLibDevice.UIntToFloatRoundDown(v); // __uint2float_rd
        f += CudaLibDevice.UIntToFloatRoundEven(v); // __uint2float_rn
        f += CudaLibDevice.UIntToFloatRoundUp(v); // __uint2float_ru
        f += CudaLibDevice.UIntToFloatRoundZero(v); // __uint2float_rz
        d += CudaLibDevice.ULongToDoubleRoundDown(w); // __ull2double_rd
        d += CudaLibDevice.ULongToDoubleRoundEven(w); // __ull2double_rn
        d += CudaLibDevice.ULongToDoubleRoundUp(w); // __ull2double_ru
        d += CudaLibDevice.ULongToDoubleRoundZero(w); // __ull2double_rz
        f += CudaLibDevice.ULongToFloatRoundDown(w); // __ull2float_rd
        f += CudaLibDevice.ULongToFloatRoundEven(w); // __ull2float_rn
        f += CudaLibDevice.ULongToFloatRoundUp(w); // __ull2float_ru
        f += CudaLibDevice.ULongToFloatRoundZero(w); // __ull2float_rz
        w2 += CudaLibDevice.Max(w, w); // ullmax
        w2 += CudaLibDevice.Min(w, w); // ullmin
        u += CudaLibDevice.Max(v, v); // umax
        u += CudaLibDevice.Min(v, v); // umin
        u += CudaLibDevice.Mul24(v, v); // __umul24
        w2 += CudaLibDevice.Mul64Hi(w, w); // __umul64hi
        u += CudaLibDevice.MulHi(v, v); // __umulhi
        u += CudaLibDevice.Rhadd(v, v); // __urhadd
        u += CudaLibDevice.Sad(v, v, v); // __usad
        d += CudaLibDevice.Y0(y); // y0
        f += CudaLibDevice.Y0(x); // y0f
        d += CudaLibDevice.Y1(y); // y1
        f += CudaLibDevice.Y1(x); // y1f
        d += CudaLibDevice.YN(k, y); // yn
        f += CudaLibDevice.YN(k, x); // ynf
        floats[index] = f;
        doubles[index] = d;
        ints[index] = n + (int)u;
        longs[index] = l + (long)w2;
    }
}

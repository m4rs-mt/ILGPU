// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ConvertFloatKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for float conversion tests.
/// </summary>
static class ConvertFloatKernels
{
    /// <summary>
    /// Float to int conversion.
    /// </summary>
    public static void FloatToIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        float value)
    {
        data[index] = (int)value;
    }

    /// <summary>
    /// Int to float conversion, stored as float.
    /// </summary>
    public static void IntToFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        int value)
    {
        data[index] = (float)value;
    }

    /// <summary>
    /// Float to double promotion.
    /// </summary>
    public static void FloatToDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        float value)
    {
        data[index] = (double)value;
    }

    /// <summary>
    /// Double to float truncation.
    /// </summary>
    public static void DoubleToFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        double value)
    {
        data[index] = (float)value;
    }

    /// <summary>
    /// Unsigned int to float conversion (conv.r.un followed by conv.r4).
    /// </summary>
    public static void UIntToFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        uint value)
    {
        data[index] = (float)value;
    }

    /// <summary>
    /// Unsigned int and long to double conversions (conv.r.un, conv.r8).
    /// </summary>
    public static void UnsignedToDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        uint value,
        ulong longValue)
    {
        data[index] = (double)value + (double)longValue;
    }

    /// <summary>
    /// Float to integer conversions, which saturate as in .NET.
    /// </summary>
    public static void SaturatingFloatToIntKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        float value = input[index];
        output[index * 8] = (int)value;
        output[index * 8 + 1] = (uint)value;
        output[index * 8 + 2] = (long)value;
        output[index * 8 + 3] = (long)(ulong)value;
        output[index * 8 + 4] = (short)value;
        output[index * 8 + 5] = (ushort)value;
        output[index * 8 + 6] = (sbyte)value;
        output[index * 8 + 7] = (byte)value;
    }

    /// <summary>
    /// Double to integer conversions, which saturate as in .NET.
    /// </summary>
    public static void SaturatingDoubleToIntKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        double value = input[index];
        output[index * 8] = (int)value;
        output[index * 8 + 1] = (uint)value;
        output[index * 8 + 2] = (long)value;
        output[index * 8 + 3] = (long)(ulong)value;
        output[index * 8 + 4] = (short)value;
        output[index * 8 + 5] = (ushort)value;
        output[index * 8 + 6] = (sbyte)value;
        output[index * 8 + 7] = (byte)value;
    }

    /// <summary>
    /// Half to integer conversions, which saturate as in .NET.
    /// </summary>
    public static void SaturatingHalfToIntKernel(
        Index1D index,
        ArrayView1D<System.Half, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        System.Half value = input[index];
        output[index * 8] = (int)value;
        output[index * 8 + 1] = (uint)value;
        output[index * 8 + 2] = (long)value;
        output[index * 8 + 3] = (long)(ulong)value;
        output[index * 8 + 4] = (short)value;
        output[index * 8 + 5] = (ushort)value;
        output[index * 8 + 6] = (sbyte)value;
        output[index * 8 + 7] = (byte)value;
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BinaryIntOpKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda.Libraries;
using System.Numerics;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Generic binary operations on integer types.
/// </summary>
static class BinaryIntOpKernels
{
    public static void AddKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> a,
        ArrayView1D<T, Stride1D.Dense> b,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, INumber<T>
    {
        result[index] = a[index] + b[index];
    }

    public static void SubKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> a,
        ArrayView1D<T, Stride1D.Dense> b,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, INumber<T>
    {
        result[index] = a[index] - b[index];
    }

    public static void MulKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> a,
        ArrayView1D<T, Stride1D.Dense> b,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, INumber<T>
    {
        result[index] = a[index] * b[index];
    }

    public static void DivKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> a,
        ArrayView1D<T, Stride1D.Dense> b,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, INumber<T>
    {
        result[index] = a[index] / b[index];
    }

    public static void UnsignedResultSignedUseKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> u32,
        ArrayView1D<ulong, Stride1D.Dense> u64,
        ArrayView1D<byte, Stride1D.Dense> u8,
        ArrayView1D<ushort, Stride1D.Dense> u16,
        ArrayView1D<int, Stride1D.Dense> i32,
        ArrayView1D<long, Stride1D.Dense> i64,
        ArrayView1D<long, Stride1D.Dense> result)
    {
        // Every row loads its operands, so that no two rows share a value
        int offset = index * 15;
        result[offset + 0] =
            (int)System.Math.Min(u32[index], u32[index + 1]) / i32[index];
        result[offset + 1] = (int)System.Math.Max(u32[index], u32[index + 1]);
        result[offset + 2] = (int)(u32[index] / u32[index + 1]) / i32[index];
        result[offset + 3] = (int)(u32[index] % u32[index + 1]) / i32[index];
        result[offset + 4] = (int)(u32[index] >> 1) / i32[index];
        result[offset + 5] = (int)(u32[index] / u32[index + 1]) < i32[index] ? 1 : 0;
        result[offset + 6] = (int)(u32[index] / u32[index + 1]);
        result[offset + 7] = (long)(float)(int)(u32[index] / u32[index + 1]);
        result[offset + 8] = (int)(u32[index] / u32[index + 1]) >> 1;
        result[offset + 9] = (sbyte)System.Math.Min(u8[index], u8[index + 1]);
        result[offset + 10] = (short)System.Math.Max(u16[index], u16[index + 1]);
        result[offset + 11] = (long)(u64[index] / u64[index + 1]) / i64[index];
        result[offset + 12] =
            (long)System.Math.Min(u64[index], u64[index + 1]) / i64[index];
        result[offset + 13] = (int)(uint)i64[index] / i32[index];
        result[offset + 14] = (int)(uint)(u32[index] * 0.5f) / i32[index];
    }

    public static void AndKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> a,
        ArrayView1D<T, Stride1D.Dense> b,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, INumber<T>, IBitwiseOperators<T, T, T>
    {
        result[index] = a[index] & b[index];
    }

    public static void OrKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> a,
        ArrayView1D<T, Stride1D.Dense> b,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, INumber<T>, IBitwiseOperators<T, T, T>
    {
        result[index] = a[index] | b[index];
    }

    public static void XorKernel<T>(
        Index1D index,
        ArrayView1D<T, Stride1D.Dense> a,
        ArrayView1D<T, Stride1D.Dense> b,
        ArrayView1D<T, Stride1D.Dense> result)
        where T : unmanaged, INumber<T>, IBitwiseOperators<T, T, T>
    {
        result[index] = a[index] ^ b[index];
    }

    /// <summary>
    /// Min, Max and Clamp of byte and ushort values, with variable and
    /// constant operands, stored as int and as the small types.
    /// </summary>
    public static void SmallUnsignedMinMaxKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<ushort, Stride1D.Dense> ushorts,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        byte a = bytes[index * 2];
        byte b = bytes[index * 2 + 1];
        ushort x = ushorts[index * 2];
        ushort y = ushorts[index * 2 + 1];
        int offset = index * 6;
        result[offset + 0] = System.Math.Min(a, b);
        result[offset + 1] = XMath.Max(b, a);
        result[offset + 2] = System.Math.Clamp(b, (byte)10, (byte)200);
        result[offset + 3] = XMath.Min(x, y);
        result[offset + 4] = System.Math.Max(y, x);
        result[offset + 5] = XMath.Clamp(y, (ushort)10, (ushort)40000);
        bytes[index * 2] = System.Math.Max(a, b);
        ushorts[index * 2] = XMath.Min(x, y);
    }

    /// <summary>
    /// Min and Max of byte and ushort values converted to sbyte and short, which
    /// extend the sign of the result: (sbyte)Math.Max(10, 200) is -56.
    /// </summary>
    public static void SmallUnsignedMinMaxSignedKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<ushort, Stride1D.Dense> ushorts,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        byte a = bytes[index * 2];
        byte b = bytes[index * 2 + 1];
        ushort x = ushorts[index * 2];
        ushort y = ushorts[index * 2 + 1];
        int offset = index * 4;
        result[offset + 0] = (sbyte)System.Math.Min(a, b);
        result[offset + 1] = (sbyte)XMath.Max(a, b);
        result[offset + 2] = (short)XMath.Min(x, y);
        result[offset + 3] = (short)System.Math.Max(x, y);
    }

    public static void UnsignedMinMaxKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> u32,
        ArrayView1D<ulong, Stride1D.Dense> u64,
        ArrayView1D<ulong, Stride1D.Dense> result)
    {
        result[index * 4 + 0] = System.Math.Min(u32[index], u32[index + 1]);
        result[index * 4 + 1] = System.Math.Max(u32[index], u32[index + 1]);
        result[index * 4 + 2] = System.Math.Min(u64[index], u64[index + 1]);
        result[index * 4 + 3] = System.Math.Max(u64[index], u64[index + 1]);
    }

    /// <summary>
    /// Min, Max and Clamp of sbyte, short, byte and ushort values with constant
    /// bounds on either side.
    /// </summary>
    public static void SmallIntMinMaxConstantKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> sbytes,
        ArrayView1D<short, Stride1D.Dense> shorts,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<ushort, Stride1D.Dense> ushorts,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        int offset = index * 12;
        result[offset + 0] = System.Math.Min(sbytes[index], (sbyte)50);
        result[offset + 1] = XMath.Max((sbyte)-50, sbytes[index]);
        result[offset + 2] = System.Math.Clamp(sbytes[index], (sbyte)-10, (sbyte)50);
        result[offset + 3] = XMath.Min(shorts[index], (short)-1000);
        result[offset + 4] = System.Math.Max((short)1000, shorts[index]);
        result[offset + 5] = XMath.Clamp(shorts[index], (short)-300, (short)200);
        result[offset + 6] = System.Math.Min(bytes[index], (byte)200);
        result[offset + 7] = XMath.Max((byte)50, bytes[index]);
        result[offset + 8] = System.Math.Clamp(bytes[index], (byte)50, (byte)200);
        result[offset + 9] = XMath.Min(ushorts[index], (ushort)40000);
        result[offset + 10] = System.Math.Max((ushort)300, ushorts[index]);
        result[offset + 11] = XMath.Clamp(ushorts[index], (ushort)300, (ushort)40000);
    }

    /// <summary>
    /// Signed divisions and remainders, whose divisors may be -1 for the
    /// minimum values.
    /// </summary>
    public static void DivRemOverflowKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> i32,
        ArrayView1D<long, Stride1D.Dense> i64)
    {
        i32[index * 2] = i32[index * 2] / i32[index * 2 + 1];
        i32[index * 2 + 1] = i32[index * 2] % i32[index * 2 + 1];
        i64[index * 2] = i64[index * 2] / i64[index * 2 + 1];
        i64[index * 2 + 1] = i64[index * 2] % i64[index * 2 + 1];
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ConvertIntKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for integer conversion tests.
/// </summary>
static class ConvertIntKernels
{
    /// <summary>
    /// Truncate: long -> int.
    /// </summary>
    public static void TruncateKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        long value)
    {
        data[index] = (int)value;
    }

    /// <summary>
    /// Promote: int -> long, store low 32 bits back as int.
    /// </summary>
    public static void PromoteKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        int value)
    {
        long promoted = (long)value;
        data[index] = promoted;
    }

    /// <summary>
    /// Byte to int conversion.
    /// </summary>
    public static void ByteToIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        byte value)
    {
        data[index] = (int)value;
    }

    /// <summary>
    /// Int to byte truncation.
    /// </summary>
    public static void IntToByteKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        byte truncated = (byte)value;
        data[index] = (int)truncated;
    }

    /// <summary>
    /// Sign extension: sbyte -> int.
    /// </summary>
    public static void SignExtendKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        sbyte value)
    {
        data[index] = (int)value;
    }

    /// <summary>
    /// A static byte field of 128 or more.
    /// </summary>
    static readonly byte UnsignedByteField = 200;

    /// <summary>
    /// A static ushort field of 32,768 or more.
    /// </summary>
    static readonly ushort UnsignedShortField = 40000;

    /// <summary>
    /// A negative static sbyte field.
    /// </summary>
    static readonly sbyte SignedByteField = -100;

    /// <summary>
    /// Zero extension: sbyte -> byte and short -> ushort compared and divided as
    /// int, and static byte, ushort and sbyte fields.
    /// </summary>
    public static void NarrowToUnsignedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        sbyte value,
        short wide)
    {
        int greater = unchecked((byte)value) > 100 ? 1 : 0;
        data[index] = greater + (ushort)wide / 3 + UnsignedByteField +
            UnsignedShortField + SignedByteField;
    }

    /// <summary>
    /// Two adjacent fields whose addresses are 4 bytes apart.
    /// </summary>
    public struct FieldPair
    {
        public int A;
        public int B;
    }

    /// <summary>
    /// Unary operations on native integers, an address aligned with a negated
    /// mask and an untyped address moved by bytes.
    /// </summary>
    public static unsafe void NativeIntegerUnaryKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        FieldPair pair;
        pair.A = 0;
        pair.B = 0;
        nint n = data[index];
        nint negated = -n;
        nint inverted = ~n;
        int* element = (int*)Unsafe.AsPointer(ref data[index]);
        int* aligned = (int*)((nint)element & ~(nint)3);
        nint address = (nint)(&pair.A);
        address += 4;
        *(int*)address = 1000;
        *aligned = (int)(negated * 100 + inverted) + pair.B;
    }

    /// <summary>
    /// Differences of typed pointers in elements and bytes.
    /// </summary>
    public static unsafe void PointerDifferencesKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int* first = (int*)Unsafe.AsPointer(ref data[0]);
        int* last = (int*)Unsafe.AsPointer(ref data[3]);
        int* element = (int*)Unsafe.AsPointer(ref data[index]);
        long forward = element - first;
        long backward = element - last;
        long bytes = (byte*)element - (byte*)first;
        data[index] += (int)(forward * 1000 + backward * 100 + bytes);
    }

    /// <summary>
    /// Sign extension of values narrowed from zero-extended values: ushort ->
    /// sbyte divided and converted through uint to long, and int -> byte -> sbyte
    /// compared with zero.
    /// </summary>
    public static void NarrowToSignedKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        ushort value,
        int wide)
    {
        long quotient = (sbyte)value / 3;
        long widened = (long)(uint)(sbyte)value;
        int negative = (sbyte)(byte)wide < 0 ? 1 : 0;
        data[index] = quotient + widened + negative;
    }

    /// <summary>
    /// Widening of uint values: long -> uint and float -> uint reinterpreted as int
    /// and sign-extended to long (conv.u4, conv.i8), and long -> uint zero-extended
    /// to long (conv.u4, conv.u8).
    /// </summary>
    public static void UIntAsIntWideningKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        long value,
        float scaled)
    {
        long signed = (int)(uint)value;
        long unsigned = (uint)value;
        long fromFloat = (int)(uint)scaled;
        data[index] = signed * 3 + unsigned * 5 + fromFloat;
    }
}

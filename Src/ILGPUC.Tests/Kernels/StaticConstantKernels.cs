// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticConstantKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernels that read static readonly fields, whose values the compiler turns into
/// constants.
/// </summary>
static class StaticConstantKernels
{
    enum SByteEnum : sbyte { Value = -5 }
    enum ByteEnum : byte { Value = 100 }
    enum ShortEnum : short { Value = -1234 }
    enum UShortEnum : ushort { Value = 1234 }
    enum UIntEnum : uint { Value = 123456 }
    enum ULongEnum : ulong { Value = 9876543210UL }

    struct CharPair
    {
        public char First;
        public char Second;
    }

    static readonly char CharValue = '\u00e9';
    static readonly CharPair Pair = new() { First = 'A', Second = '\u03a9' };

    static readonly bool Flag = true;
    static readonly sbyte SByteValue = -56;
    static readonly byte ByteValue = 100;
    static readonly short ShortValue = -12345;
    static readonly ushort UShortValue = 12345;
    static readonly uint UIntValue = 3000000000u;
    static readonly ulong ULongValue = 9876543210UL;
    static readonly nint NIntValue = -77;
    static readonly nuint NUIntValue = 77;
    static readonly SByteEnum SByteEnumValue = SByteEnum.Value;
    static readonly ByteEnum ByteEnumValue = ByteEnum.Value;
    static readonly ShortEnum ShortEnumValue = ShortEnum.Value;
    static readonly UShortEnum UShortEnumValue = UShortEnum.Value;
    static readonly UIntEnum UIntEnumValue = UIntEnum.Value;
    static readonly ULongEnum ULongEnumValue = ULongEnum.Value;

    /// <summary>
    /// A static readonly char field.
    /// </summary>
    public static void StaticCharKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int x)
    {
        data[index] = CharValue + x;
    }

    /// <summary>
    /// The char fields of a static readonly structure, read through the address
    /// of the structure.
    /// </summary>
    public static void StaticCharFieldKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Pair.First * 1000 + Pair.Second;
    }

    /// <summary>
    /// Static readonly fields of the other small and native integer types and of
    /// enums of the small and unsigned integer types.
    /// </summary>
    public static void StaticPrimitiveConstantsKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        int o = index * 14;
        data[o] = Flag ? 7 : 3;
        data[o + 1] = SByteValue;
        data[o + 2] = ByteValue;
        data[o + 3] = ShortValue;
        data[o + 4] = UShortValue;
        data[o + 5] = UIntValue;
        data[o + 6] = (long)ULongValue;
        data[o + 7] = NIntValue;
        data[o + 8] = (long)NUIntValue;
        data[o + 9] = (long)SByteEnumValue;
        data[o + 10] = (long)ByteEnumValue;
        data[o + 11] = (long)ShortEnumValue + (long)UShortEnumValue;
        data[o + 12] = (long)UIntEnumValue;
        data[o + 13] = (long)ULongEnumValue;
    }
}

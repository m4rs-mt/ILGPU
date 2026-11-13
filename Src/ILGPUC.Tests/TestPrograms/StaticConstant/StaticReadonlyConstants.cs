// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticReadonlyConstants.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: StaticReadonlyConstants
// Kernel reads static readonly fields of every primitive type, of enums of every
// underlying integer type and of a structure with char fields, which the
// compiler turns into constants, and compares them with the values .NET reads.
// The char fields are read directly, through their address, inside a
// structure and in a comparison, and chars of U+8000 and above in a comparison,
// a division and a shift, which read them zero-extended.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

enum SByteEnum : sbyte { Value = -5 }
enum ByteEnum : byte { Value = 100 }
enum ShortEnum : short { Value = -1234 }
enum UShortEnum : ushort { Value = 1234 }
enum IntEnum { Value = -123456 }
enum UIntEnum : uint { Value = 123456 }
enum LongEnum : long { Value = -9876543210L }
enum ULongEnum : ulong { Value = 9876543210UL }

struct CharPair
{
    public char First;
    public char Second;
}

static class Constants
{
    public static readonly bool Flag = true;
    public static readonly sbyte SByteValue = -56;
    public static readonly byte ByteValue = 100;
    public static readonly short ShortValue = -12345;
    public static readonly ushort UShortValue = 12345;
    public static readonly char CharValue = '\u00e9';
    public static readonly char Letter = 'Z';
    public static readonly char Nul = '\0';
    public static readonly char High = '\uffff';
    public static readonly char Mid = '\u8000';
    public static readonly int IntValue = -123456789;
    public static readonly uint UIntValue = 3000000000u;
    public static readonly long LongValue = -9876543210L;
    public static readonly ulong ULongValue = 9876543210UL;
    public static readonly nint NIntValue = -77;
    public static readonly nuint NUIntValue = 77;
    public static readonly SByteEnum SByteEnumValue = SByteEnum.Value;
    public static readonly ByteEnum ByteEnumValue = ByteEnum.Value;
    public static readonly ShortEnum ShortEnumValue = ShortEnum.Value;
    public static readonly UShortEnum UShortEnumValue = UShortEnum.Value;
    public static readonly IntEnum IntEnumValue = IntEnum.Value;
    public static readonly UIntEnum UIntEnumValue = UIntEnum.Value;
    public static readonly LongEnum LongEnumValue = LongEnum.Value;
    public static readonly ULongEnum ULongEnumValue = ULongEnum.Value;
    public static readonly CharPair Pair = new CharPair
    {
        First = 'A',
        Second = '\u03a9',
    };
    public static readonly Half HalfValue = (Half)1.5f;
    public static readonly float FloatValue = 2.5f;
}

static class Kernels
{
    public const int IntPaths = 29;
    public const int FloatPaths = 2;

    static long ReadChar(in char value) => value;

    public static void StaticReadonlyConstantsKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> ints,
        ArrayView1D<float, Stride1D.Dense> floats)
    {
        int o = index * IntPaths;
        ints[o] = Constants.Flag ? 7 : 3;
        ints[o + 1] = Constants.SByteValue;
        ints[o + 2] = Constants.ByteValue;
        ints[o + 3] = Constants.ShortValue;
        ints[o + 4] = Constants.UShortValue;
        ints[o + 5] = Constants.CharValue;
        ints[o + 6] = Constants.Letter + index;
        ints[o + 7] = Constants.Nul;
        ints[o + 8] = ReadChar(in Constants.CharValue);
        ints[o + 9] = Constants.Pair.First;
        ints[o + 10] = Constants.Pair.Second;
        ints[o + 11] = index % 2 == 0 ? Constants.Letter : Constants.CharValue;
        ints[o + 12] = Constants.CharValue == '\u00e9' ? 1 : 0;
        ints[o + 13] = Constants.IntValue;
        ints[o + 14] = Constants.UIntValue;
        ints[o + 15] = Constants.LongValue;
        ints[o + 16] = (long)Constants.ULongValue;
        ints[o + 17] = Constants.NIntValue;
        ints[o + 18] = (long)Constants.NUIntValue;
        ints[o + 19] = (long)Constants.SByteEnumValue;
        ints[o + 20] = (long)Constants.ByteEnumValue;
        ints[o + 21] = (long)Constants.ShortEnumValue;
        ints[o + 22] = (long)Constants.UShortEnumValue;
        ints[o + 23] = (long)Constants.IntEnumValue;
        ints[o + 24] = (long)Constants.UIntEnumValue;
        ints[o + 25] = (long)Constants.LongEnumValue +
            (long)Constants.ULongEnumValue;
        ints[o + 26] = Constants.High > 100 ? 1 : 0;
        ints[o + 27] = Constants.High / 3;
        ints[o + 28] = Constants.Mid >> 1;

        int f = index * FloatPaths;
        floats[f] = (float)Constants.HalfValue;
        floats[f + 1] = Constants.FloatValue;
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        const int Lanes = 4;
        using var ints = stream.Allocate1D<long>(Lanes * Kernels.IntPaths);
        using var floats = stream.Allocate1D<float>(Lanes * Kernels.FloatPaths);
        stream.Launch(
            (Index1D)Lanes,
            index => Kernels.StaticReadonlyConstantsKernel(
                index,
                ints.View,
                floats.View));
        stream.Synchronize();

        var intData = ints.GetAsArray1D();
        var floatData = floats.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < Lanes; ++i)
        {
            long[] expected =
            [
                Constants.Flag ? 7 : 3,
                Constants.SByteValue,
                Constants.ByteValue,
                Constants.ShortValue,
                Constants.UShortValue,
                Constants.CharValue,
                Constants.Letter + i,
                Constants.Nul,
                Constants.CharValue,
                Constants.Pair.First,
                Constants.Pair.Second,
                i % 2 == 0 ? Constants.Letter : Constants.CharValue,
                1,
                Constants.IntValue,
                Constants.UIntValue,
                Constants.LongValue,
                (long)Constants.ULongValue,
                Constants.NIntValue,
                (long)Constants.NUIntValue,
                (long)Constants.SByteEnumValue,
                (long)Constants.ByteEnumValue,
                (long)Constants.ShortEnumValue,
                (long)Constants.UShortEnumValue,
                (long)Constants.IntEnumValue,
                (long)Constants.UIntEnumValue,
                (long)Constants.LongEnumValue + (long)Constants.ULongEnumValue,
                1,
                Constants.High / 3,
                Constants.Mid >> 1,
            ];
            for (int p = 0; p < Kernels.IntPaths; ++p)
            {
                long actual = intData[i * Kernels.IntPaths + p];
                if (actual == expected[p])
                    continue;
                ++mismatches;
                Console.WriteLine(
                    $"FAIL lane {i} int path {p} exp={expected[p]} act={actual}");
            }

            float[] expectedFloats =
            [
                (float)Constants.HalfValue,
                Constants.FloatValue,
            ];
            for (int p = 0; p < Kernels.FloatPaths; ++p)
            {
                float actual = floatData[i * Kernels.FloatPaths + p];
                if (actual == expectedFloats[p])
                    continue;
                ++mismatches;
                Console.WriteLine(
                    $"FAIL lane {i} float path {p} exp={expectedFloats[p]} " +
                    $"act={actual}");
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}

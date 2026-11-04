// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedIntConversionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using ILGPU.Vectors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that every integer type converts to the fixed-point types as the
/// same number, through the explicit conversion operators and the generic math
/// interfaces, and back to the same integer.
/// </summary>
public sealed class FixedIntConversionTests
{
    /// <summary>
    /// Integer values that every fixed-point type can represent.
    /// </summary>
    public static IEnumerable<object[]> IntegerValues =>
        new[] { -2147, -21, -3, -1, 0, 1, 7, 21, 2147 }
            .Select(value => new object[] { value });

    /// <summary>
    /// Asserts that the integer value converts to the fixed-point type T from every
    /// integer type as the same number through the generic math interfaces.
    /// </summary>
    private static void AssertIntegerConversions<T>(int value)
        where T : INumber<T>
    {
        T expected = T.CreateChecked((double)value);
        Assert.Equal(value, int.CreateChecked(expected));

        Assert.Equal(expected, T.CreateChecked((short)value));
        Assert.Equal(expected, T.CreateChecked(value));
        Assert.Equal(expected, T.CreateChecked((long)value));
        Assert.Equal(expected, T.CreateChecked((Int128)value));
        Assert.Equal(expected, T.CreateChecked((nint)value));
        Assert.Equal(expected, T.CreateSaturating(value));
        Assert.Equal(expected, T.CreateTruncating(value));
        if (value is >= sbyte.MinValue and <= sbyte.MaxValue)
            Assert.Equal(expected, T.CreateChecked((sbyte)value));
        if (value < 0)
            return;

        if (value <= byte.MaxValue)
            Assert.Equal(expected, T.CreateChecked((byte)value));
        Assert.Equal(expected, T.CreateChecked((ushort)value));
        Assert.Equal(expected, T.CreateChecked((uint)value));
        Assert.Equal(expected, T.CreateChecked((ulong)value));
        Assert.Equal(expected, T.CreateChecked((UInt128)value));
        Assert.Equal(expected, T.CreateChecked((nuint)value));
    }

    [Theory]
    [MemberData(nameof(IntegerValues))]
    public void IntegersConvertToFixedInt2DP(int value) =>
        AssertIntegerConversions<FixedInt2DP>(value);

    [Theory]
    [MemberData(nameof(IntegerValues))]
    public void IntegersConvertToFixedInt4DP(int value) =>
        AssertIntegerConversions<FixedInt4DP>(value);

    [Theory]
    [MemberData(nameof(IntegerValues))]
    public void IntegersConvertToFixedInt6DP(int value) =>
        AssertIntegerConversions<FixedInt6DP>(value);

    [Theory]
    [MemberData(nameof(IntegerValues))]
    public void IntegersConvertToFixedLong2DP(int value) =>
        AssertIntegerConversions<FixedLong2DP>(value);

    [Theory]
    [MemberData(nameof(IntegerValues))]
    public void IntegersConvertToFixedLong4DP(int value) =>
        AssertIntegerConversions<FixedLong4DP>(value);

    [Theory]
    [MemberData(nameof(IntegerValues))]
    public void IntegersConvertToFixedLong6DP(int value) =>
        AssertIntegerConversions<FixedLong6DP>(value);

    [Theory]
    [MemberData(nameof(IntegerValues))]
    public void IntegersConvertToFixedLong8DP(int value) =>
        AssertIntegerConversions<FixedLong8DP>(value);

    /// <summary>
    /// The explicit conversion operators from the integer types multiply by the
    /// resolution of the target type.
    /// </summary>
    [Fact]
    public void ExplicitIntegerConversionsScaleByResolution()
    {
        Assert.Equal(-300, ((FixedInt2DP)(sbyte)-3).RawValue);
        Assert.Equal(300, ((FixedInt2DP)(byte)3).RawValue);
        Assert.Equal(-300, ((FixedInt2DP)(short)-3).RawValue);
        Assert.Equal(300, ((FixedInt2DP)(ushort)3).RawValue);
        Assert.Equal(300, ((FixedInt2DP)'\u0003').RawValue);
        Assert.Equal(-300, ((FixedInt2DP)(-3)).RawValue);
        Assert.Equal(300, ((FixedInt2DP)3u).RawValue);
        Assert.Equal(-300, ((FixedInt2DP)(-3L)).RawValue);
        Assert.Equal(300, ((FixedInt2DP)3ul).RawValue);
        Assert.Equal(-300, ((FixedInt2DP)(Int128)(-3)).RawValue);
        Assert.Equal(300, ((FixedInt2DP)(UInt128)3).RawValue);

        Assert.Equal(-7_000000, ((FixedInt6DP)(-7)).RawValue);
        Assert.Equal(7_0000, ((FixedLong4DP)7u).RawValue);
        Assert.Equal(-7_00000000, ((FixedLong8DP)(-7L)).RawValue);
        Assert.Equal(7_00000000, ((FixedLong8DP)7ul).RawValue);
        Assert.Equal(-7_00000000, ((FixedLong8DP)(Int128)(-7)).RawValue);
        Assert.Equal(7_00000000, ((FixedLong8DP)(UInt128)7).RawValue);
    }

    /// <summary>
    /// The conversions to the 64-bit fixed-point types multiply in 64 bits, so
    /// that values beyond the range of int keep their value.
    /// </summary>
    [Fact]
    public void ConversionsToFixedLongDoNotOverflowInt()
    {
        Assert.Equal(-30_00000000L, ((FixedLong8DP)(sbyte)-30).RawValue);
        Assert.Equal(200_00000000L, ((FixedLong8DP)(byte)200).RawValue);
        Assert.Equal(-30000_00000000L, ((FixedLong8DP)(short)-30000).RawValue);
        Assert.Equal(60000_00000000L, ((FixedLong8DP)(ushort)60000).RawValue);
        Assert.Equal(60000_00000000L, ((FixedLong8DP)(char)60000).RawValue);
        Assert.Equal(-2000000_00000000L, ((FixedLong8DP)(-2000000)).RawValue);
        Assert.Equal(4000000_00000000L, ((FixedLong8DP)4000000u).RawValue);
        Assert.Equal(-2147483648_00L, ((FixedLong2DP)int.MinValue).RawValue);
        Assert.Equal(4294967295_00L, ((FixedLong2DP)uint.MaxValue).RawValue);
    }

    /// <summary>
    /// Integers convert to the fixed-point types and back to the same integer.
    /// </summary>
    [Theory]
    [MemberData(nameof(IntegerValues))]
    public void IntegersRoundTrip(int value)
    {
        Assert.Equal(value, (int)(FixedInt2DP)value);
        Assert.Equal(value, (int)(FixedInt6DP)value);
        Assert.Equal(value, (int)(FixedLong8DP)value);
        Assert.Equal(value, (long)(FixedLong4DP)(long)value);
        Assert.Equal(value, (int)(FixedInt4DP)(Int128)value);
        Assert.Equal(value, (double)(FixedInt2DP)value);
    }

    /// <summary>
    /// The value One of the fixed-point vector types is one in every element.
    /// </summary>
    [Fact]
    public void VectorOneIsOne()
    {
        Assert.Equal(FixedInt2DP.One, FixedInt2DPx2.One.X);
        Assert.Equal(FixedInt6DP.One, FixedInt6DPx4.One.W);
        Assert.Equal(FixedLong4DP.One, FixedLong4DPx2.One.Y);
        Assert.Equal(FixedLong8DP.One, FixedLong8DPx8.One.L);
    }
}

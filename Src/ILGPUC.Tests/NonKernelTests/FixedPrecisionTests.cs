// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedPrecisionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using System;
using System.Globalization;
using System.Numerics;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Comprehensive correctness tests for the fixed-precision integer record structs
/// (FixedInt{2,4,6}DP and FixedLong{2,4,6,8}DP).
///
/// These tests describe the expected semantics of a fixed-point type:
///   - The semantic value is the raw value divided by 10^DecimalPlaces.
///   - Casts from integers preserve the semantic value (i.e. multiply by Resolution).
///   - Parse/ToString round-trip should hold for canonical decimal text.
///   - Cross-type conversions preserve the semantic value (with truncation).
/// Casts of integers beyond the range of a FixedInt type wrap around like the low
/// 32 bits of the 64-bit product with Resolution.
/// </summary>
public sealed class FixedPrecisionTests
{
    // -----------------------------------------------------------------------------------
    // Constants / static metadata
    // -----------------------------------------------------------------------------------

    [Fact]
    public void Constants_DecimalPlacesAndResolution_Match()
    {
        Assert.Equal(2, FixedInt2DP.DecimalPlaces);
        Assert.Equal(100, FixedInt2DP.Resolution);
        Assert.Equal(4, FixedInt4DP.DecimalPlaces);
        Assert.Equal(10000, FixedInt4DP.Resolution);
        Assert.Equal(6, FixedInt6DP.DecimalPlaces);
        Assert.Equal(1_000_000, FixedInt6DP.Resolution);

        Assert.Equal(2, FixedLong2DP.DecimalPlaces);
        Assert.Equal(100, FixedLong2DP.Resolution);
        Assert.Equal(4, FixedLong4DP.DecimalPlaces);
        Assert.Equal(10_000, FixedLong4DP.Resolution);
        Assert.Equal(6, FixedLong6DP.DecimalPlaces);
        Assert.Equal(1_000_000, FixedLong6DP.Resolution);
        Assert.Equal(8, FixedLong8DP.DecimalPlaces);
        Assert.Equal(100_000_000, FixedLong8DP.Resolution);
    }

    [Fact]
    public void OneZero_HaveExpectedRawValues()
    {
        Assert.Equal(0, FixedInt2DP.Zero.RawValue);
        Assert.Equal(100, FixedInt2DP.One.RawValue);
        Assert.Equal(-100, FixedInt2DP.NegativeOne.RawValue);

        Assert.Equal(0L, FixedLong4DP.Zero.RawValue);
        Assert.Equal(10_000L, FixedLong4DP.One.RawValue);
        Assert.Equal(-10_000L, FixedLong4DP.NegativeOne.RawValue);
    }

    [Fact]
    public void IsZero_AndIsCanonical_HoldForZero()
    {
        Assert.True(FixedInt2DP.IsZero(FixedInt2DP.Zero));
        Assert.True(FixedInt2DP.IsCanonical(FixedInt2DP.Zero));
        Assert.False(FixedInt2DP.IsZero(FixedInt2DP.One));
    }

    // -----------------------------------------------------------------------------------
    // Cast from integral primitives: semantic value preservation
    //   (FixedXxxYDP)(T)5 should equal FixedXxxYDP.One * 5,
    //   i.e. RawValue == 5 * Resolution.
    // -----------------------------------------------------------------------------------

    [Fact]
    public void CastFromSByte_ProducesSemanticValue()
    {
        var v = (FixedInt2DP)(sbyte)5;
        Assert.Equal(500, v.RawValue);
    }

    [Fact]
    public void CastFromByte_ProducesSemanticValue()
    {
        var v = (FixedInt2DP)(byte)5;
        Assert.Equal(500, v.RawValue);
    }

    [Fact]
    public void CastFromShort_ProducesSemanticValue()
    {
        var v = (FixedInt2DP)(short)5;
        Assert.Equal(500, v.RawValue);
    }

    [Fact]
    public void CastFromUShort_ProducesSemanticValue()
    {
        var v = (FixedInt2DP)(ushort)5;
        Assert.Equal(500, v.RawValue);
    }

    [Fact]
    public void CastFromInt_ProducesSemanticValue()
    {
        // (FixedInt2DP)(int)5 must equal (FixedInt2DP)(short)5
        var fromShort = (FixedInt2DP)(short)5;
        var fromInt = (FixedInt2DP)(int)5;
        Assert.Equal(fromShort, fromInt);
        Assert.Equal(500, fromInt.RawValue);
    }

    [Fact]
    public void CastFromUInt_ProducesSemanticValue()
    {
        var v = (FixedInt2DP)(uint)5;
        Assert.Equal(500, v.RawValue);
    }

    [Fact]
    public void CastFromLong_ProducesSemanticValue()
    {
        var v = (FixedInt2DP)(long)5;
        Assert.Equal(500, v.RawValue);
    }

    /// <summary>
    /// The casts of the FixedInt types multiply in 32 bits: the raw value wraps
    /// around exactly like the low 32 bits of the 64-bit product, also for the
    /// boundaries of the integer types.
    /// </summary>
    [Fact]
    public void CastFromIntegers_ToFixedInt_WrapsLikeThe64BitProduct()
    {
        foreach (int value in new[]
        {
            0, 1, -1, 21_474_836, 21_474_837, -21_474_836, -21_474_837,
            int.MaxValue, int.MinValue, short.MaxValue, short.MinValue,
        })
        {
            Assert.Equal(
                unchecked((int)(value * 100L)),
                ((FixedInt2DP)value).RawValue);
            Assert.Equal(
                unchecked((int)(value * 10_000L)),
                ((FixedInt4DP)value).RawValue);
            Assert.Equal(
                unchecked((int)(value * 1_000_000L)),
                ((FixedInt6DP)value).RawValue);
            Assert.Equal(
                unchecked((int)(value * 100L)),
                ((FixedInt2DP)(long)value).RawValue);
        }

        Assert.Equal(
            unchecked((int)(uint.MaxValue * 100L)),
            ((FixedInt2DP)uint.MaxValue).RawValue);
        Assert.Equal(
            unchecked((int)(long.MaxValue * 100L)),
            ((FixedInt2DP)long.MaxValue).RawValue);
        Assert.Equal(
            unchecked((int)(long.MinValue * 100L)),
            ((FixedInt2DP)long.MinValue).RawValue);
        Assert.Equal(
            unchecked((int)((long)ulong.MaxValue * 100L)),
            ((FixedInt2DP)ulong.MaxValue).RawValue);
        Assert.Equal(unchecked((int)(200 * 100L)), ((FixedInt2DP)(byte)200).RawValue);
        Assert.Equal(-10_000, ((FixedInt2DP)(sbyte)-100).RawValue);
        Assert.Equal(
            unchecked((int)(ushort.MaxValue * 1_000_000L)),
            ((FixedInt6DP)ushort.MaxValue).RawValue);
        Assert.Equal(-500, ((FixedInt2DP)(Int128)(-5)).RawValue);
        Assert.Equal(500, ((FixedInt2DP)(UInt128)5).RawValue);
    }

    [Fact]
    public void CastFromInt_ToFixedLong_ProducesSemanticValue()
    {
        var v = (FixedLong2DP)(int)5;
        Assert.Equal(500L, v.RawValue);
    }

    [Fact]
    public void CastFromInt_OneEqualsStaticOne()
    {
        // (FixedInt2DP)1 must equal FixedInt2DP.One semantically.
        Assert.Equal(FixedInt2DP.One, (FixedInt2DP)(int)1);
        Assert.Equal(FixedLong4DP.One, (FixedLong4DP)(int)1);
    }

    // -----------------------------------------------------------------------------------
    // Cast to integral primitives: truncation toward zero of the mantissa
    // -----------------------------------------------------------------------------------

    [Fact]
    public void CastToInt_ReturnsMantissaTruncatedTowardZero()
    {
        // 2.75 -> 2
        var v = new FixedInt2DP(275);
        Assert.Equal(2, (int)v);

        // -2.75 -> -2 (truncate, not floor)
        var vn = new FixedInt2DP(-275);
        Assert.Equal(-2, (int)vn);
    }

    [Fact]
    public void CastToFloat_RoundTripsModuloPrecision()
    {
        var v = new FixedInt2DP(1234); // 12.34
        Assert.Equal(12.34f, (float)v, 4);
    }

    [Fact]
    public void CastToDouble_RoundTripsModuloPrecision()
    {
        var v = new FixedInt4DP(123456); // 12.3456
        Assert.Equal(12.3456, (double)v, 6);
    }

    // -----------------------------------------------------------------------------------
    // Cast from floating point: rounded to the configured precision
    // -----------------------------------------------------------------------------------

    [Fact]
    public void CastFromFloat_Positive_RoundsToPrecision()
    {
        var v = (FixedInt2DP)1.50f;
        Assert.Equal(150, v.RawValue);
    }

    [Fact]
    public void CastFromFloat_Negative_RoundsToPrecision()
    {
        var v = (FixedInt2DP)(-1.50f);
        Assert.Equal(-150, v.RawValue);
    }

    [Fact]
    public void CastFromDouble_Positive_RoundsToPrecision()
    {
        var v = (FixedInt4DP)1.2345;
        Assert.Equal(12345, v.RawValue);
    }

    [Fact]
    public void CastFromDouble_Negative_RoundsToPrecision()
    {
        var v = (FixedInt4DP)(-1.2345);
        Assert.Equal(-12345, v.RawValue);
    }

    [Fact]
    public void CastFromDecimal_RoundsToPrecision()
    {
        var v = (FixedInt2DP)1.50m;
        Assert.Equal(150, v.RawValue);
    }

    // -----------------------------------------------------------------------------------
    // Arithmetic
    // -----------------------------------------------------------------------------------

    [Fact]
    public void Add_AddsRawValues()
    {
        var a = new FixedInt2DP(150);  // 1.50
        var b = new FixedInt2DP(250);  // 2.50
        Assert.Equal(new FixedInt2DP(400), a + b); // 4.00
    }

    [Fact]
    public void Sub_SubtractsRawValues()
    {
        var a = new FixedInt2DP(150);
        var b = new FixedInt2DP(250);
        Assert.Equal(new FixedInt2DP(-100), a - b);
    }

    [Fact]
    public void Mul_PreservesSemantics_FixedInt2DP()
    {
        var a = new FixedInt2DP(150); // 1.50
        var b = new FixedInt2DP(200); // 2.00
        // 1.50 * 2.00 = 3.00
        Assert.Equal(new FixedInt2DP(300), a * b);
    }

    [Fact]
    public void Mul_PreservesSemantics_FixedInt4DP()
    {
        var a = new FixedInt4DP(15000); // 1.5000
        var b = new FixedInt4DP(20000); // 2.0000
        // 1.5 * 2.0 = 3.0
        Assert.Equal(new FixedInt4DP(30000), a * b);
    }

    [Fact]
    public void Div_PreservesSemantics_FixedInt2DP()
    {
        var a = new FixedInt2DP(300); // 3.00
        var b = new FixedInt2DP(200); // 2.00
        // 3.00 / 2.00 = 1.50
        Assert.Equal(new FixedInt2DP(150), a / b);
    }

    [Fact]
    public void Mod_PreservesSemantics_FixedInt2DP()
    {
        var a = new FixedInt2DP(350); // 3.50
        var b = new FixedInt2DP(200); // 2.00
        // 3.50 % 2.00 = 1.50
        Assert.Equal(new FixedInt2DP(150), a % b);
    }

    [Fact]
    public void UnaryNeg_FlipsSign()
    {
        var a = new FixedInt2DP(150);
        Assert.Equal(new FixedInt2DP(-150), -a);
    }

    [Fact]
    public void Increment_AddsOne()
    {
        var a = new FixedInt2DP(150); // 1.50
        a++;
        // 1.50 + 1.00 = 2.50
        Assert.Equal(new FixedInt2DP(250), a);
    }

    [Fact]
    public void Decrement_SubtractsOne()
    {
        var a = new FixedInt2DP(150);
        a--;
        Assert.Equal(new FixedInt2DP(50), a);
    }

    // -----------------------------------------------------------------------------------
    // Comparisons
    // -----------------------------------------------------------------------------------

    [Fact]
    public void Comparisons_OrderByRawValue()
    {
        var small = new FixedInt2DP(150);
        var large = new FixedInt2DP(250);
        var smallCopy = new FixedInt2DP(150);
        var largeCopy = new FixedInt2DP(250);
        Assert.True(small < large);
        Assert.True(large > small);
        Assert.True(small <= smallCopy);
        Assert.True(large >= largeCopy);
        Assert.True(small != large);
        Assert.True(small == smallCopy);
    }

    [Fact]
    public void CompareTo_OrdersByRawValue()
    {
        var a = new FixedInt2DP(150);
        var b = new FixedInt2DP(250);
        Assert.True(a.CompareTo(b) < 0);
        Assert.True(b.CompareTo(a) > 0);
        Assert.Equal(0, a.CompareTo(new FixedInt2DP(150)));
    }

    // -----------------------------------------------------------------------------------
    // Cross-fixed-point conversion
    // -----------------------------------------------------------------------------------

    [Fact]
    public void Cross_FixedInt2DP_To_FixedInt4DP_PreservesSemanticValue()
    {
        var a = new FixedInt2DP(150); // 1.50
        var b = (FixedInt4DP)a;       // expected 1.5000
        Assert.Equal(new FixedInt4DP(15_000), b);
    }

    [Fact]
    public void Cross_FixedInt4DP_To_FixedInt2DP_PreservesSemanticValue()
    {
        var a = new FixedInt4DP(15_000); // 1.5000
        var b = (FixedInt2DP)a;          // expected 1.50
        Assert.Equal(new FixedInt2DP(150), b);
    }

    [Fact]
    public void Cross_FixedInt2DP_To_FixedLong8DP_PreservesSemanticValue()
    {
        var a = new FixedInt2DP(150); // 1.50
        var b = (FixedLong8DP)a;      // expected 1.50000000
        Assert.Equal(new FixedLong8DP(150_000_000L), b);
    }

    [Fact]
    public void Cross_FixedLong8DP_To_FixedInt2DP_PreservesSemanticValue()
    {
        var a = new FixedLong8DP(150_000_000L); // 1.50000000
        var b = (FixedInt2DP)a;                 // expected 1.50
        Assert.Equal(new FixedInt2DP(150), b);
    }

    // -----------------------------------------------------------------------------------
    // TryConvertFrom / TryConvertTo via the INumberBase static API
    // -----------------------------------------------------------------------------------

    [Fact]
    public void TryConvertFromChecked_FromInt_ProducesSemanticValue()
    {
        var ok = FixedInt2DP.TryConvertFromChecked<int>(5, out var v);
        Assert.True(ok);
        Assert.Equal(500, v.RawValue);
    }

    [Fact]
    public void TryConvertFromChecked_FromDouble_ProducesSemanticValue()
    {
        var ok = FixedInt2DP.TryConvertFromChecked<double>(1.5, out var v);
        Assert.True(ok);
        Assert.Equal(150, v.RawValue);
    }

    [Fact]
    public void TryConvertFromChecked_FromOtherFixedType_ProducesSemanticValue()
    {
        var src = new FixedLong4DP(15_000); // 1.5000
        var ok = FixedInt2DP.TryConvertFromChecked<FixedLong4DP>(src, out var v);
        Assert.True(ok);
        Assert.Equal(150, v.RawValue);
    }

    [Fact]
    public void TryConvertFromChecked_FromSelfType_PreservesValue()
    {
        var src = new FixedInt2DP(150);
        var ok = FixedInt2DP.TryConvertFromChecked<FixedInt2DP>(src, out var v);
        Assert.True(ok);
        Assert.Equal(src, v);
    }

    [Fact]
    public void TryConvertToChecked_ToInt_ReturnsMantissa()
    {
        var ok = FixedInt2DP.TryConvertToChecked<int>(new FixedInt2DP(250), out var v);
        Assert.True(ok);
        Assert.Equal(2, v);
    }

    [Fact]
    public void TryConvertToChecked_ToOtherFixedType_PreservesSemanticValue()
    {
        var src = new FixedInt2DP(150); // 1.50
        var ok = FixedInt2DP.TryConvertToChecked<FixedLong4DP>(src, out var v);
        Assert.True(ok);
        Assert.Equal(new FixedLong4DP(15_000), v);
    }

    // -----------------------------------------------------------------------------------
    // ToString / Parse round-trip
    // -----------------------------------------------------------------------------------

    [Fact]
    public void ToString_FormatsPositiveCorrectly()
    {
        var v = new FixedInt2DP(150); // 1.50
        Assert.Equal("1.50", v.ToString(null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ToString_FormatsPositiveWithLeadingZeroInRemainder()
    {
        var v = new FixedInt2DP(105); // 1.05
        Assert.Equal("1.05", v.ToString(null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ToString_FormatsNegativeMantissaCorrectly()
    {
        var v = new FixedInt2DP(-150); // -1.50
        Assert.Equal("-1.50", v.ToString(null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ToString_FormatsNegativeMantissalessCorrectly()
    {
        var v = new FixedInt2DP(-50); // -0.50
        Assert.Equal("-0.50", v.ToString(null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void ToString_RemainderPadsToDecimalPlaces()
    {
        var v = new FixedInt4DP(15);   // 0.0015
        Assert.Equal("0.0015", v.ToString(null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Parse_IntegerString_ProducesSemanticValue()
    {
        var v = FixedInt2DP.Parse("5", CultureInfo.InvariantCulture);
        Assert.Equal(new FixedInt2DP(500), v);
    }

    [Fact]
    public void Parse_DecimalString_ProducesSemanticValue()
    {
        var v = FixedInt2DP.Parse("1.50", CultureInfo.InvariantCulture);
        Assert.Equal(new FixedInt2DP(150), v);
    }

    [Fact]
    public void Parse_DecimalString_FewerDigits_ScalesRemainder()
    {
        // "1.5" must be interpreted as 1.50, raw 150 — not 1.05 (raw 105).
        var v = FixedInt2DP.Parse("1.5", CultureInfo.InvariantCulture);
        Assert.Equal(new FixedInt2DP(150), v);
    }

    [Fact]
    public void Parse_NegativeDecimalString_ProducesSemanticValue()
    {
        var v = FixedInt2DP.Parse("-1.50", CultureInfo.InvariantCulture);
        Assert.Equal(new FixedInt2DP(-150), v);
    }

    [Fact]
    public void ParseRoundTrip_PositiveDecimal()
    {
        var v = new FixedInt2DP(1234); // 12.34
        var s = v.ToString(null, CultureInfo.InvariantCulture);
        var parsed = FixedInt2DP.Parse(s, CultureInfo.InvariantCulture);
        Assert.Equal(v, parsed);
    }

    [Fact]
    public void ParseRoundTrip_NegativeDecimal()
    {
        var v = new FixedInt2DP(-1234); // -12.34
        var s = v.ToString(null, CultureInfo.InvariantCulture);
        var parsed = FixedInt2DP.Parse(s, CultureInfo.InvariantCulture);
        Assert.Equal(v, parsed);
    }

    [Fact]
    public void TryFormat_PositiveDecimal()
    {
        Span<char> buffer = stackalloc char[32];
        var v = new FixedInt2DP(105); // 1.05
        bool ok = v.TryFormat(
            buffer,
            out int written,
            default,
            CultureInfo.InvariantCulture);
        Assert.True(ok);
        Assert.Equal("1.05", buffer[..written].ToString());
    }

    [Fact]
    public void TryFormat_NegativeDecimal()
    {
        Span<char> buffer = stackalloc char[32];
        var v = new FixedInt2DP(-150);
        bool ok = v.TryFormat(
            buffer,
            out int written,
            default,
            CultureInfo.InvariantCulture);
        Assert.True(ok);
        Assert.Equal("-1.50", buffer[..written].ToString());
    }

    // -----------------------------------------------------------------------------------
    // INumberBase / classification methods
    // -----------------------------------------------------------------------------------

    [Fact]
    public void IsInteger_TrueOnlyWhenRemainderIsZero()
    {
        Assert.True(FixedInt2DP.IsInteger(new FixedInt2DP(500)));  // 5.00
        Assert.False(FixedInt2DP.IsInteger(new FixedInt2DP(501))); // 5.01
    }

    [Fact]
    public void IsEvenOdd_RespectsMantissaParity()
    {
        Assert.True(FixedInt2DP.IsEvenInteger(new FixedInt2DP(200)));  // 2.00
        Assert.False(FixedInt2DP.IsEvenInteger(new FixedInt2DP(300))); // 3.00
        Assert.True(FixedInt2DP.IsOddInteger(new FixedInt2DP(300)));
        Assert.False(FixedInt2DP.IsOddInteger(new FixedInt2DP(200)));
        // Non-integer values are neither even nor odd.
        Assert.False(FixedInt2DP.IsEvenInteger(new FixedInt2DP(250)));
        Assert.False(FixedInt2DP.IsOddInteger(new FixedInt2DP(250)));
    }

    [Fact]
    public void IsNegative_TrueOnlyForNegative()
    {
        Assert.True(FixedInt2DP.IsNegative(new FixedInt2DP(-1)));
        Assert.False(FixedInt2DP.IsNegative(new FixedInt2DP(0)));
        Assert.False(FixedInt2DP.IsNegative(new FixedInt2DP(1)));
    }

    [Fact]
    public void Abs_FlipsNegativeSign()
    {
        Assert.Equal(new FixedInt2DP(150), FixedInt2DP.Abs(new FixedInt2DP(-150)));
        Assert.Equal(new FixedInt2DP(150), FixedInt2DP.Abs(new FixedInt2DP(150)));
    }

    [Fact]
    public void MinMax_BehaveAsExpected()
    {
        var a = new FixedInt2DP(150);
        var b = new FixedInt2DP(250);
        Assert.Equal(a, FixedInt2DP.Min(a, b));
        Assert.Equal(b, FixedInt2DP.Max(a, b));
    }

    // -----------------------------------------------------------------------------------
    // Round-trip ToString of every special value
    // -----------------------------------------------------------------------------------

    [Fact]
    public void RoundTrip_AllVariants_PositiveOne()
    {
        AssertRoundTrip<FixedInt2DP>("1.00");
        AssertRoundTrip<FixedInt4DP>("1.0000");
        AssertRoundTrip<FixedInt6DP>("1.000000");
        AssertRoundTrip<FixedLong2DP>("1.00");
        AssertRoundTrip<FixedLong4DP>("1.0000");
        AssertRoundTrip<FixedLong6DP>("1.000000");
        AssertRoundTrip<FixedLong8DP>("1.00000000");
    }

    [Fact]
    public void RoundTrip_AllVariants_NegativeOne()
    {
        AssertRoundTrip<FixedInt2DP>("-1.00");
        AssertRoundTrip<FixedInt4DP>("-1.0000");
        AssertRoundTrip<FixedInt6DP>("-1.000000");
        AssertRoundTrip<FixedLong2DP>("-1.00");
        AssertRoundTrip<FixedLong4DP>("-1.0000");
        AssertRoundTrip<FixedLong6DP>("-1.000000");
        AssertRoundTrip<FixedLong8DP>("-1.00000000");
    }

    private static void AssertRoundTrip<T>(string text) where T : INumber<T>
    {
        var v = T.Parse(text, CultureInfo.InvariantCulture);
        var rendered = v.ToString(null, CultureInfo.InvariantCulture);
        Assert.Equal(text, rendered);
    }
}

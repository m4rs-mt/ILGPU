// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedIntParseTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using System;
using System.Globalization;
using System.Numerics;
using System.Text;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that the fixed-point types parse the strings they format,
/// negative values and leading zeros of the decimal places included, and that every
/// Parse and TryParse overload rejects the same malformed strings.
/// </summary>
public sealed class FixedIntParseTests
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>
    /// The style the overloads without a style use.
    /// </summary>
    private const NumberStyles DefaultStyle =
        NumberStyles.Integer | NumberStyles.AllowDecimalPoint;

    /// <summary>
    /// A culture with a sign and a separator that no default culture uses, so that
    /// the tests notice where each one is taken from.
    /// </summary>
    private static readonly CultureInfo Custom = CreateCustomCulture();

    private static CultureInfo CreateCustomCulture()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NegativeSign = "~";
        culture.NumberFormat.NumberDecimalSeparator = "::";
        return culture;
    }

    /// <summary>
    /// Asserts that every Parse and TryParse overload, the UTF-8 ones of the generic
    /// math interfaces included, parses the given string into the expected value.
    /// </summary>
    private static void AssertParses<T>(
        string text,
        IFormatProvider? provider,
        T expected)
        where T : INumber<T>
    {
        Assert.Equal(expected, T.Parse(text, provider));
        Assert.Equal(expected, T.Parse(text.AsSpan(), provider));
        Assert.Equal(expected, T.Parse(text, DefaultStyle, provider));
        Assert.Equal(expected, T.Parse(text.AsSpan(), DefaultStyle, provider));

        Assert.True(T.TryParse(text, provider, out var result1));
        Assert.Equal(expected, result1);
        Assert.True(T.TryParse(text.AsSpan(), provider, out var result2));
        Assert.Equal(expected, result2);
        Assert.True(T.TryParse(text, DefaultStyle, provider, out var result3));
        Assert.Equal(expected, result3);
        Assert.True(T.TryParse(text.AsSpan(), DefaultStyle, provider, out var result4));
        Assert.Equal(expected, result4);

        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        Assert.Equal(expected, T.Parse(utf8, provider));
        Assert.Equal(expected, T.Parse(utf8, DefaultStyle, provider));
        Assert.True(T.TryParse(utf8, provider, out var result5));
        Assert.Equal(expected, result5);
        Assert.True(T.TryParse(utf8, DefaultStyle, provider, out var result6));
        Assert.Equal(expected, result6);
    }

    /// <summary>
    /// Asserts that every TryParse overload rejects the given string with a default
    /// result, and that every Parse overload throws a FormatException.
    /// </summary>
    private static void AssertRejects<T>(string text, IFormatProvider? provider)
        where T : INumber<T>
    {
        Assert.Throws<FormatException>(() => T.Parse(text, provider));
        Assert.Throws<FormatException>(() => T.Parse(text.AsSpan(), provider));
        Assert.Throws<FormatException>(() => T.Parse(text, DefaultStyle, provider));
        Assert.Throws<FormatException>(
            () => T.Parse(text.AsSpan(), DefaultStyle, provider));

        Assert.False(T.TryParse(text, provider, out var result1));
        Assert.Equal(T.Zero, result1);
        Assert.False(T.TryParse(text.AsSpan(), provider, out var result2));
        Assert.Equal(T.Zero, result2);
        Assert.False(T.TryParse(text, DefaultStyle, provider, out var result3));
        Assert.Equal(T.Zero, result3);
        Assert.False(T.TryParse(text.AsSpan(), DefaultStyle, provider, out var result4));
        Assert.Equal(T.Zero, result4);

        byte[] utf8 = Encoding.UTF8.GetBytes(text);
        Assert.Throws<FormatException>(() => T.Parse(utf8, provider));
        Assert.Throws<FormatException>(() => T.Parse(utf8, DefaultStyle, provider));
        Assert.False(T.TryParse(utf8, provider, out var result5));
        Assert.Equal(T.Zero, result5);
        Assert.False(T.TryParse(utf8, DefaultStyle, provider, out var result6));
        Assert.Equal(T.Zero, result6);
    }

    /// <summary>
    /// Asserts that each value parses from the string it formats to, in the
    /// invariant culture, in the custom culture and with the current culture.
    /// </summary>
    private static void AssertRoundTrips<T>(long[] rawValues, Func<long, T> create)
        where T : INumber<T>
    {
        foreach (long raw in rawValues)
        {
            var value = create(raw);
            foreach (var culture in new[] { Invariant, Custom })
                AssertParses(value.ToString(null, culture), culture, value);

            var previous = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = Custom;
                AssertParses(value.ToString()!, null, value);
            }
            finally
            {
                CultureInfo.CurrentCulture = previous;
            }
        }
    }

    /// <summary>
    /// Asserts that the values one step beyond both boundaries of a type are
    /// rejected, as is a string with one decimal place more than the type has.
    /// </summary>
    private static void AssertRejectsOutOfRange<T>(
        long minRaw,
        long maxRaw,
        int decimalPlaces)
        where T : INumber<T>
    {
        decimal resolution = (decimal)Math.Pow(10, decimalPlaces);
        string format = "F" + decimalPlaces.ToString(Invariant);
        string aboveMax = ((maxRaw + 1m) / resolution).ToString(format, Invariant);
        string belowMin = ((minRaw - 1m) / resolution).ToString(format, Invariant);
        AssertRejects<T>(aboveMax, Invariant);
        AssertRejects<T>(belowMin, Invariant);
        string tooPrecise = (1m / resolution / 10).ToString(
            "F" + (decimalPlaces + 1).ToString(Invariant),
            Invariant);
        AssertRejects<T>(tooPrecise, Invariant);
        AssertRejects<T>("-" + tooPrecise, Invariant);
    }

    /// <summary>
    /// Raw values of all fixed-point types: zero, values below one with and without
    /// leading zeros in their decimal places, integers and both boundaries.
    /// </summary>
    private static readonly long[] IntRawValues =
    [
        0, 1, -1, 5, -5, 9, -9, 10, -10, 50, -50, 99, -99, 100, -100, 101, -101,
        105, -105, 150, -150, 12345, -12345, 999_999, -999_999, 1_000_000,
        -1_000_000, 1_000_001, -1_000_001, int.MaxValue, int.MinValue,
        int.MinValue + 1,
    ];

    /// <summary>
    /// Raw values of the FixedLong types: the raw values of the FixedInt types and
    /// values that do not fit into 32 bits, including both boundaries.
    /// </summary>
    private static readonly long[] LongRawValues =
    [
        .. IntRawValues, 0x1_0000_0000L, -0x1_0000_0000L, 123_456_789_012_345L,
        -123_456_789_012_345L, long.MaxValue, long.MinValue, long.MinValue + 1,
    ];

    [Theory]
    [InlineData("1.50", 150)]
    [InlineData("-1.50", -150)]
    [InlineData("-0.50", -50)]
    [InlineData("0.05", 5)]
    [InlineData("-0.05", -5)]
    [InlineData("1.05", 105)]
    [InlineData("1.5", 150)]
    [InlineData("1.500", 150)]
    [InlineData("1", 100)]
    [InlineData("-1", -100)]
    [InlineData("0", 0)]
    [InlineData("0.00", 0)]
    [InlineData("-0.00", 0)]
    [InlineData("+1.50", 150)]
    [InlineData("001.50", 150)]
    [InlineData(" 1.50 ", 150)]
    [InlineData("21474836.47", int.MaxValue)]
    [InlineData("-21474836.48", int.MinValue)]
    public void FixedInt2DP_Parses(string text, int raw) =>
        AssertParses(text, Invariant, new FixedInt2DP(raw));

    [Theory]
    [InlineData("-0.0001", -1)]
    [InlineData("1.0005", 10_005)]
    [InlineData("-1.5", -15_000)]
    [InlineData("214748.3647", int.MaxValue)]
    [InlineData("-214748.3648", int.MinValue)]
    public void FixedInt4DP_Parses(string text, int raw) =>
        AssertParses(text, Invariant, new FixedInt4DP(raw));

    [Theory]
    [InlineData("-0.000005", -5)]
    [InlineData("1.000001", 1_000_001)]
    [InlineData("2147.483647", int.MaxValue)]
    [InlineData("-2147.483648", int.MinValue)]
    public void FixedInt6DP_Parses(string text, int raw) =>
        AssertParses(text, Invariant, new FixedInt6DP(raw));

    [Theory]
    [InlineData("-0.05", -5L)]
    [InlineData("92233720368547758.07", long.MaxValue)]
    [InlineData("-92233720368547758.08", long.MinValue)]
    public void FixedLong2DP_Parses(string text, long raw) =>
        AssertParses(text, Invariant, new FixedLong2DP(raw));

    [Theory]
    [InlineData("-0.0050", -50L)]
    [InlineData("922337203685477.5807", long.MaxValue)]
    [InlineData("-922337203685477.5808", long.MinValue)]
    public void FixedLong4DP_Parses(string text, long raw) =>
        AssertParses(text, Invariant, new FixedLong4DP(raw));

    [Theory]
    [InlineData("-0.000001", -1L)]
    [InlineData("9223372036854.775807", long.MaxValue)]
    [InlineData("-9223372036854.775808", long.MinValue)]
    public void FixedLong6DP_Parses(string text, long raw) =>
        AssertParses(text, Invariant, new FixedLong6DP(raw));

    [Theory]
    [InlineData("-0.00000001", -1L)]
    [InlineData("1.00000005", 100_000_005L)]
    [InlineData("-1.5", -150_000_000L)]
    [InlineData("92233720368.54775807", long.MaxValue)]
    [InlineData("-92233720368.54775808", long.MinValue)]
    public void FixedLong8DP_Parses(string text, long raw) =>
        AssertParses(text, Invariant, new FixedLong8DP(raw));

    /// <summary>
    /// The sign and the separator are taken from the format provider.
    /// </summary>
    [Theory]
    [InlineData("~1::50", -150)]
    [InlineData("~0::05", -5)]
    [InlineData("1::5", 150)]
    public void FixedInt2DP_ParsesCustomCulture(string text, int raw) =>
        AssertParses(text, Custom, new FixedInt2DP(raw));

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("abc")]
    [InlineData("-")]
    [InlineData("--1")]
    [InlineData("1-")]
    [InlineData("1.2.3")]
    [InlineData("1..50")]
    [InlineData("1.-50")]
    [InlineData("-1.-50")]
    [InlineData("1.+50")]
    [InlineData("1,50")]
    [InlineData("1 50")]
    [InlineData("1.50abc")]
    [InlineData("1e2")]
    [InlineData("0x10")]
    [InlineData("1.505")]
    [InlineData("0.001")]
    [InlineData("-0.001")]
    [InlineData("21474836.48")]
    [InlineData("-21474836.49")]
    [InlineData("99999999999999999999999999999999")]
    public void FixedInt2DP_RejectsMalformed(string text) =>
        AssertRejects<FixedInt2DP>(text, Invariant);

    [Theory]
    [InlineData("-1.50")]
    [InlineData("1.50")]
    [InlineData("~1.50")]
    public void FixedInt2DP_RejectsOtherCulture(string text) =>
        AssertRejects<FixedInt2DP>(text, Custom);

    /// <summary>
    /// The overloads with a style honour it, like the parse methods of decimal.
    /// </summary>
    [Fact]
    public void FixedInt2DP_HonoursStyles()
    {
        Assert.Equal(
            new FixedInt2DP(100_050),
            FixedInt2DP.Parse("1,000.50", NumberStyles.Number, Invariant));
        Assert.Equal(
            new FixedInt2DP(12_500),
            FixedInt2DP.Parse("1.25e2", NumberStyles.Float, Invariant));
        Assert.Equal(
            new FixedInt2DP(100),
            FixedInt2DP.Parse("1", NumberStyles.Integer, Invariant));
        Assert.False(FixedInt2DP.TryParse(
            "1.50",
            NumberStyles.Integer,
            Invariant,
            out _));
        Assert.False(FixedInt2DP.TryParse(
            "1.25555e2",
            NumberStyles.Float,
            Invariant,
            out _));
    }

    /// <summary>
    /// Every value of every fixed-point type parses from the string it formats to.
    /// </summary>
    [Fact]
    public void EveryFixedIntType_RoundTrips()
    {
        AssertRoundTrips(IntRawValues, raw => new FixedInt2DP((int)raw));
        AssertRoundTrips(IntRawValues, raw => new FixedInt4DP((int)raw));
        AssertRoundTrips(IntRawValues, raw => new FixedInt6DP((int)raw));
        AssertRoundTrips(LongRawValues, raw => new FixedLong2DP(raw));
        AssertRoundTrips(LongRawValues, raw => new FixedLong4DP(raw));
        AssertRoundTrips(LongRawValues, raw => new FixedLong6DP(raw));
        AssertRoundTrips(LongRawValues, raw => new FixedLong8DP(raw));
    }

    /// <summary>
    /// Every fixed-point type rejects the values beyond its boundaries and decimal
    /// places that it cannot represent.
    /// </summary>
    [Fact]
    public void EveryFixedIntType_RejectsOutOfRange()
    {
        AssertRejectsOutOfRange<FixedInt2DP>(int.MinValue, int.MaxValue, 2);
        AssertRejectsOutOfRange<FixedInt4DP>(int.MinValue, int.MaxValue, 4);
        AssertRejectsOutOfRange<FixedInt6DP>(int.MinValue, int.MaxValue, 6);
        AssertRejectsOutOfRange<FixedLong2DP>(long.MinValue, long.MaxValue, 2);
        AssertRejectsOutOfRange<FixedLong4DP>(long.MinValue, long.MaxValue, 4);
        AssertRejectsOutOfRange<FixedLong6DP>(long.MinValue, long.MaxValue, 6);
        AssertRejectsOutOfRange<FixedLong8DP>(long.MinValue, long.MaxValue, 8);
    }
}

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
/// negative values and leading zeros of the decimal places included, that they round
/// more decimal places than they have like decimal does, and that every Parse and
/// TryParse overload rejects the same malformed and out-of-range strings.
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
    /// Asserts that every TryParse overload rejects the given string with a default
    /// result, and that every Parse overload throws an OverflowException.
    /// </summary>
    private static void AssertOverflows<T>(string text, IFormatProvider? provider)
        where T : INumber<T>
    {
        Assert.Throws<OverflowException>(() => T.Parse(text, provider));
        Assert.Throws<OverflowException>(() => T.Parse(text.AsSpan(), provider));
        Assert.Throws<OverflowException>(() => T.Parse(text, DefaultStyle, provider));
        Assert.Throws<OverflowException>(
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
        Assert.Throws<OverflowException>(() => T.Parse(utf8, provider));
        Assert.Throws<OverflowException>(() => T.Parse(utf8, DefaultStyle, provider));
        Assert.False(T.TryParse(utf8, provider, out var result5));
        Assert.Equal(T.Zero, result5);
        Assert.False(T.TryParse(utf8, DefaultStyle, provider, out var result6));
        Assert.Equal(T.Zero, result6);
    }

    /// <summary>
    /// Returns the raw value that decimal rounds the given invariant string to with
    /// the given number of decimal places, a midpoint to the even neighbour.
    /// </summary>
    private static decimal RoundLikeDecimal(string text, int decimalPlaces) =>
        Math.Round(
            decimal.Parse(text, DefaultStyle, Invariant),
            decimalPlaces,
            MidpointRounding.ToEven) * (decimal)Math.Pow(10, decimalPlaces);

    /// <summary>
    /// Asserts that decimal rounds the given invariant string to the expected raw
    /// value, and that every overload parses the string into that value.
    /// </summary>
    private static void AssertRounds<T>(
        string text,
        int decimalPlaces,
        long raw,
        Func<long, T> create)
        where T : INumber<T>
    {
        Assert.Equal(raw, RoundLikeDecimal(text, decimalPlaces));
        AssertParses(text, Invariant, create(raw));
    }

    /// <summary>
    /// Asserts that decimal rounds the given invariant string to a raw value beyond
    /// the given boundaries, and that every overload rejects the string.
    /// </summary>
    private static void AssertRoundsOutOfRange<T>(
        string text,
        int decimalPlaces,
        long minRaw,
        long maxRaw)
        where T : INumber<T>
    {
        decimal raw = RoundLikeDecimal(text, decimalPlaces);
        Assert.True(raw < minRaw || raw > maxRaw);
        AssertOverflows<T>(text, Invariant);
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
    /// Asserts that a type rounds an extra decimal place to the even neighbour, at
    /// zero and at both boundaries, and rejects the values that round beyond them.
    /// The largest raw value is odd and the smallest even, so a midpoint above the
    /// largest rounds beyond it and a midpoint below the smallest rounds to it.
    /// </summary>
    private static void AssertRoundsAtBoundaries<T>(
        long minRaw,
        long maxRaw,
        int decimalPlaces,
        Func<long, T> create)
        where T : INumber<T>
    {
        decimal resolution = (decimal)Math.Pow(10, decimalPlaces);
        string Format(decimal raw, int extraPlaces) =>
            (raw / resolution).ToString(
                "F" + (decimalPlaces + extraPlaces).ToString(Invariant),
                Invariant);

        AssertRoundsOutOfRange<T>(Format(maxRaw + 1m, 0), decimalPlaces, minRaw, maxRaw);
        AssertRoundsOutOfRange<T>(Format(minRaw - 1m, 0), decimalPlaces, minRaw, maxRaw);
        AssertRoundsOutOfRange<T>(
            Format(maxRaw + 0.5m, 1),
            decimalPlaces,
            minRaw,
            maxRaw);
        AssertRoundsOutOfRange<T>(
            Format(minRaw - 0.6m, 1),
            decimalPlaces,
            minRaw,
            maxRaw);
        AssertRounds(Format(maxRaw + 0.4m, 1), decimalPlaces, maxRaw, create);
        AssertRounds(Format(minRaw - 0.5m, 1), decimalPlaces, minRaw, create);
        AssertRounds(Format(maxRaw - 0.5m, 1), decimalPlaces, maxRaw - 1, create);

        AssertRounds(Format(0.5m, 1), decimalPlaces, 0, create);
        AssertRounds(Format(-0.5m, 1), decimalPlaces, 0, create);
        AssertRounds(Format(0.51m, 2), decimalPlaces, 1, create);
        AssertRounds(Format(1.5m, 1), decimalPlaces, 2, create);
        AssertRounds(Format(-2.5m, 1), decimalPlaces, -2, create);
        AssertRounds(Format(-0.4m, 1), decimalPlaces, 0, create);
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
    [InlineData("~1::505", -150)]
    [InlineData("~1::515", -152)]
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
    [InlineData("1.50 5")]
    [InlineData("1.505-")]
    public void FixedInt2DP_RejectsMalformed(string text) =>
        AssertRejects<FixedInt2DP>(text, Invariant);

    /// <summary>
    /// More decimal places than the type has are rounded to the nearest value, a
    /// midpoint to the even neighbour, like decimal rounds.
    /// </summary>
    [Theory]
    [InlineData("1.505", 150)]
    [InlineData("1.515", 152)]
    [InlineData("-1.505", -150)]
    [InlineData("-1.515", -152)]
    [InlineData("1.5050", 150)]
    [InlineData("1.5050000001", 151)]
    [InlineData("1.5049999999", 150)]
    [InlineData("0.995", 100)]
    [InlineData("-0.995", -100)]
    [InlineData("9.995", 1000)]
    [InlineData("99.995", 10000)]
    [InlineData("0.005", 0)]
    [InlineData("-0.005", 0)]
    [InlineData("0.015", 2)]
    [InlineData("0.025", 2)]
    [InlineData("0.001", 0)]
    [InlineData("-0.001", 0)]
    [InlineData("21474836.474", int.MaxValue)]
    [InlineData("21474836.465", int.MaxValue - 1)]
    [InlineData("-21474836.485", int.MinValue)]
    public void FixedInt2DP_Rounds(string text, int raw) =>
        AssertRounds(text, 2, raw, r => new FixedInt2DP((int)r));

    [Theory]
    [InlineData("1.00005", 10_000)]
    [InlineData("1.00015", 10_002)]
    [InlineData("-0.99995", -10_000)]
    [InlineData("214748.36465", int.MaxValue - 1)]
    public void FixedInt4DP_Rounds(string text, int raw) =>
        AssertRounds(text, 4, raw, r => new FixedInt4DP((int)r));

    [Theory]
    [InlineData("-92233720368547758.085", long.MinValue)]
    [InlineData("0.125", 12L)]
    public void FixedLong2DP_Rounds(string text, long raw) =>
        AssertRounds(text, 2, raw, r => new FixedLong2DP(r));

    [Theory]
    [InlineData("0.000000005", 0L)]
    [InlineData("0.000000015", 2L)]
    [InlineData("92233720368.547758065", long.MaxValue - 1)]
    public void FixedLong8DP_Rounds(string text, long raw) =>
        AssertRounds(text, 8, raw, r => new FixedLong8DP(r));

    /// <summary>
    /// Values beyond the boundaries, before or after rounding, overflow like decimal.
    /// </summary>
    [Theory]
    [InlineData("21474836.475")]
    [InlineData("21474836.48")]
    [InlineData("-21474836.49")]
    [InlineData("-21474836.4851")]
    public void FixedInt2DP_Overflows(string text) =>
        AssertRoundsOutOfRange<FixedInt2DP>(text, 2, int.MinValue, int.MaxValue);

    [Theory]
    [InlineData("92233720368547758.075")]
    [InlineData("-92233720368547758.09")]
    public void FixedLong2DP_Overflows(string text) =>
        AssertRoundsOutOfRange<FixedLong2DP>(text, 2, long.MinValue, long.MaxValue);

    [Theory]
    [InlineData("92233720368.547758075")]
    public void FixedLong8DP_Overflows(string text) =>
        AssertRoundsOutOfRange<FixedLong8DP>(text, 8, long.MinValue, long.MaxValue);

    /// <summary>
    /// Strings beyond the range of decimal overflow like decimal.
    /// </summary>
    [Fact]
    public void FixedInt2DP_OverflowsBeyondDecimal()
    {
        const string Text = "99999999999999999999999999999999";
        Assert.Throws<OverflowException>(() => decimal.Parse(Text, Invariant));
        AssertOverflows<FixedInt2DP>(Text, Invariant);
        Assert.Throws<OverflowException>(
            () => FixedInt2DP.Parse("1e30", NumberStyles.Float, Invariant));
        Assert.False(
            FixedInt2DP.TryParse("1e30", NumberStyles.Float, Invariant, out _));
    }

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
        Assert.Equal(
            new FixedInt2DP(12_556),
            FixedInt2DP.Parse("1.25555e2", NumberStyles.Float, Invariant));
        Assert.Equal(
            new FixedInt2DP(12_552),
            FixedInt2DP.Parse("1.25525e2", NumberStyles.Float, Invariant));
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
    /// Asserts that the Parse overloads of a type for strings throw an
    /// ArgumentNullException for a null string, as the parsers of the numeric
    /// types of .NET do, and that TryParse returns false. The overloads are passed
    /// as delegates, as a call through the generic math interfaces of a type
    /// parameter does not select the overloads for strings.
    /// </summary>
    private static void AssertRejectsNull<T>(
        Func<string, IFormatProvider?, T> parse,
        Func<string, NumberStyles, IFormatProvider?, T> parseWithStyle)
        where T : INumber<T>
    {
        Assert.Throws<ArgumentNullException>(() => parse(null!, null));
        Assert.Throws<ArgumentNullException>(
            () => parseWithStyle(null!, DefaultStyle, null));
        Assert.False(T.TryParse((string?)null, null, out var result1));
        Assert.Equal(T.Zero, result1);
        Assert.False(T.TryParse((string?)null, DefaultStyle, null, out var result2));
        Assert.Equal(T.Zero, result2);
    }

    /// <summary>
    /// Every fixed-point type throws an ArgumentNullException when parsing a null
    /// string instead of a FormatException.
    /// </summary>
    [Fact]
    public void EveryFixedIntType_ParseOfNullThrowsArgumentNullException()
    {
        AssertRejectsNull<FixedInt2DP>(FixedInt2DP.Parse, FixedInt2DP.Parse);
        AssertRejectsNull<FixedInt4DP>(FixedInt4DP.Parse, FixedInt4DP.Parse);
        AssertRejectsNull<FixedInt6DP>(FixedInt6DP.Parse, FixedInt6DP.Parse);
        AssertRejectsNull<FixedLong2DP>(FixedLong2DP.Parse, FixedLong2DP.Parse);
        AssertRejectsNull<FixedLong4DP>(FixedLong4DP.Parse, FixedLong4DP.Parse);
        AssertRejectsNull<FixedLong6DP>(FixedLong6DP.Parse, FixedLong6DP.Parse);
        AssertRejectsNull<FixedLong8DP>(FixedLong8DP.Parse, FixedLong8DP.Parse);
    }

    /// <summary>
    /// Every fixed-point type rounds an extra decimal place to the even neighbour and
    /// rejects the values that are or round beyond its boundaries.
    /// </summary>
    [Fact]
    public void EveryFixedIntType_RoundsAtBoundaries()
    {
        AssertRoundsAtBoundaries(
            int.MinValue, int.MaxValue, 2,
            r => new FixedInt2DP((int)r));
        AssertRoundsAtBoundaries(
            int.MinValue, int.MaxValue, 4,
            r => new FixedInt4DP((int)r));
        AssertRoundsAtBoundaries(
            int.MinValue, int.MaxValue, 6,
            r => new FixedInt6DP((int)r));
        AssertRoundsAtBoundaries(
            long.MinValue, long.MaxValue, 2,
            r => new FixedLong2DP(r));
        AssertRoundsAtBoundaries(
            long.MinValue, long.MaxValue, 4,
            r => new FixedLong4DP(r));
        AssertRoundsAtBoundaries(
            long.MinValue, long.MaxValue, 6,
            r => new FixedLong6DP(r));
        AssertRoundsAtBoundaries(
            long.MinValue, long.MaxValue, 8,
            r => new FixedLong8DP(r));
    }
}

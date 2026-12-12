// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedIntFormattingTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using ILGPU.Vectors;
using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that the fixed-point types format negative values with a single
/// leading sign and all decimal places padded with zeros, through ToString and
/// through TryFormat, which string interpolation uses.
/// </summary>
public sealed class FixedIntFormattingTests
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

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
    /// Returns the given invariant string as the custom culture writes it.
    /// </summary>
    private static string ToCustom(string invariant) =>
        invariant.Replace("-", "~", StringComparison.Ordinal)
            .Replace(".", "::", StringComparison.Ordinal);

    /// <summary>
    /// Asserts that ToString, TryFormat and string interpolation write the expected
    /// invariant string, and the same string with the sign and the separator of
    /// the custom culture, with a destination that is larger than, exactly as large
    /// as and smaller than the text, and with the number format of the culture as
    /// the provider.
    /// </summary>
    private static void AssertFormats<T>(T value, string expected)
        where T : INumber<T>
    {
        foreach (var (culture, text) in new[]
        {
            (Invariant, expected),
            (Custom, ToCustom(expected)),
        })
        {
            Assert.Equal(text, value.ToString(null, culture));
            Assert.Equal(text, string.Create(culture, $"{value}"));

            var buffer = new char[text.Length + 4];
            Assert.True(value.TryFormat(buffer, out int written, default, culture));
            Assert.Equal(text, new string(buffer, 0, written));
            Assert.False(value.TryFormat(
                buffer.AsSpan(0, text.Length - 1),
                out _,
                default,
                culture));

            // A destination of exactly the size of the text is enough
            var exact = new char[text.Length];
            Assert.True(value.TryFormat(exact, out written, default, culture));
            Assert.Equal(text.Length, written);
            Assert.Equal(text, new string(exact));

            // A plain NumberFormatInfo as the provider takes the same sign and
            // separator as the culture that it belongs to
            var numberFormat = culture.NumberFormat;
            Assert.Equal(text, value.ToString(null, numberFormat));
            Assert.True(value.TryFormat(buffer, out written, default, numberFormat));
            Assert.Equal(text, new string(buffer, 0, written));
        }
    }

    /// <summary>
    /// Asserts for each raw value that the fixed-point value formats like the
    /// decimal number raw / 10^decimalPlaces with all decimal places.
    /// </summary>
    private static void AssertFormatsLikeDecimal<T>(
        long[] rawValues,
        Func<long, T> create,
        int decimalPlaces)
        where T : INumber<T>
    {
        decimal resolution = (decimal)Math.Pow(10, decimalPlaces);
        string format = "F" + decimalPlaces.ToString(Invariant);
        foreach (long raw in rawValues)
        {
            string expected = (raw / resolution).ToString(format, Invariant);
            AssertFormats(create(raw), expected);
        }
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
    [InlineData(150, "1.50")]
    [InlineData(-150, "-1.50")]
    [InlineData(-50, "-0.50")]
    [InlineData(-5, "-0.05")]
    [InlineData(5, "0.05")]
    [InlineData(105, "1.05")]
    [InlineData(-105, "-1.05")]
    [InlineData(0, "0.00")]
    [InlineData(int.MaxValue, "21474836.47")]
    [InlineData(int.MinValue, "-21474836.48")]
    public void FixedInt2DP_Formats(int raw, string expected) =>
        AssertFormats(new FixedInt2DP(raw), expected);

    [Theory]
    [InlineData(-15_000, "-1.5000")]
    [InlineData(-1, "-0.0001")]
    [InlineData(10_005, "1.0005")]
    [InlineData(int.MaxValue, "214748.3647")]
    [InlineData(int.MinValue, "-214748.3648")]
    public void FixedInt4DP_Formats(int raw, string expected) =>
        AssertFormats(new FixedInt4DP(raw), expected);

    [Theory]
    [InlineData(-5, "-0.000005")]
    [InlineData(-1_500_000, "-1.500000")]
    [InlineData(1_000_001, "1.000001")]
    [InlineData(int.MaxValue, "2147.483647")]
    [InlineData(int.MinValue, "-2147.483648")]
    public void FixedInt6DP_Formats(int raw, string expected) =>
        AssertFormats(new FixedInt6DP(raw), expected);

    [Theory]
    [InlineData(-150L, "-1.50")]
    [InlineData(-50L, "-0.50")]
    [InlineData(105L, "1.05")]
    [InlineData(long.MaxValue, "92233720368547758.07")]
    [InlineData(long.MinValue, "-92233720368547758.08")]
    public void FixedLong2DP_Formats(long raw, string expected) =>
        AssertFormats(new FixedLong2DP(raw), expected);

    [Theory]
    [InlineData(-50L, "-0.0050")]
    [InlineData(-15_000L, "-1.5000")]
    [InlineData(long.MaxValue, "922337203685477.5807")]
    [InlineData(long.MinValue, "-922337203685477.5808")]
    public void FixedLong4DP_Formats(long raw, string expected) =>
        AssertFormats(new FixedLong4DP(raw), expected);

    [Theory]
    [InlineData(-1L, "-0.000001")]
    [InlineData(-1_500_000L, "-1.500000")]
    [InlineData(long.MaxValue, "9223372036854.775807")]
    [InlineData(long.MinValue, "-9223372036854.775808")]
    public void FixedLong6DP_Formats(long raw, string expected) =>
        AssertFormats(new FixedLong6DP(raw), expected);

    [Theory]
    [InlineData(-1L, "-0.00000001")]
    [InlineData(-150_000_000L, "-1.50000000")]
    [InlineData(100_000_005L, "1.00000005")]
    [InlineData(long.MaxValue, "92233720368.54775807")]
    [InlineData(long.MinValue, "-92233720368.54775808")]
    public void FixedLong8DP_Formats(long raw, string expected) =>
        AssertFormats(new FixedLong8DP(raw), expected);

    /// <summary>
    /// Every fixed-point type formats like the decimal number of the same value.
    /// </summary>
    [Fact]
    public void EveryFixedIntType_FormatsLikeDecimal()
    {
        AssertFormatsLikeDecimal(
            IntRawValues,
            raw => new FixedInt2DP((int)raw),
            FixedInt2DP.DecimalPlaces);
        AssertFormatsLikeDecimal(
            IntRawValues,
            raw => new FixedInt4DP((int)raw),
            FixedInt4DP.DecimalPlaces);
        AssertFormatsLikeDecimal(
            IntRawValues,
            raw => new FixedInt6DP((int)raw),
            FixedInt6DP.DecimalPlaces);
        AssertFormatsLikeDecimal(
            LongRawValues,
            raw => new FixedLong2DP(raw),
            FixedLong2DP.DecimalPlaces);
        AssertFormatsLikeDecimal(
            LongRawValues,
            raw => new FixedLong4DP(raw),
            FixedLong4DP.DecimalPlaces);
        AssertFormatsLikeDecimal(
            LongRawValues,
            raw => new FixedLong6DP(raw),
            FixedLong6DP.DecimalPlaces);
        AssertFormatsLikeDecimal(
            LongRawValues,
            raw => new FixedLong8DP(raw),
            FixedLong8DP.DecimalPlaces);
    }

    /// <summary>
    /// ToString() and string interpolation without a format provider use the sign
    /// and the separator of the current culture, and so do the fixed-point vectors,
    /// which interpolate their components.
    /// </summary>
    [Fact]
    public void ToString_UsesCurrentCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = Custom;
            var value = new FixedInt2DP(-150);
            Assert.Equal("~1::50", value.ToString());
            Assert.Equal("~1::50", $"{value}");
            Assert.Equal("~0::0050", new FixedLong4DP(-50).ToString());
            Assert.Equal(
                "~0::50, 1::05",
                new FixedInt2DPx2(new FixedInt2DP(-50), new FixedInt2DP(105))
                    .ToString());
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    /// <summary>
    /// Format strings are ignored, by ToString and by TryFormat alike.
    /// </summary>
    [Theory]
    [InlineData("N2")]
    [InlineData("D3")]
    [InlineData("X")]
    public void FormatStrings_AreIgnored(string format)
    {
        foreach (int raw in IntRawValues.Select(raw => (int)raw))
        {
            var value = new FixedInt2DP(raw);
            string expected = value.ToString(null, Invariant);
            Assert.Equal(expected, value.ToString(format, Invariant));

            var buffer = new char[64];
            Assert.True(value.TryFormat(buffer, out int written, format, Invariant));
            Assert.Equal(expected, new string(buffer, 0, written));
        }
    }
}

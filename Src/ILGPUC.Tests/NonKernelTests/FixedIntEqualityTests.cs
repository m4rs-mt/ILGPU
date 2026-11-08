// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedIntEqualityTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using System;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that the equality members of the fixed-point types behave
/// exactly like the members a record generates: each fixed-point value is compared
/// with a record of the same raw value that keeps the generated members.
/// </summary>
public sealed class FixedIntEqualityTests
{
    private readonly record struct IntRecord(int RawValue)
        : IEqualityOperators<IntRecord, IntRecord, bool>;
    private readonly record struct LongRecord(long RawValue)
        : IEqualityOperators<LongRecord, LongRecord, bool>;

    /// <summary>
    /// The raw values of the FixedInt types: zero, negative and boundary values.
    /// </summary>
    private static readonly int[] IntValues =
        [0, 1, -1, 2, 100, -100, int.MinValue, int.MaxValue, int.MinValue + 1];

    /// <summary>
    /// The raw values of the FixedLong types: zero, negative and boundary values,
    /// and values that differ only in their upper 32 bits.
    /// </summary>
    private static readonly long[] LongValues =
    [
        0L, 1L, -1L, 2L, long.MinValue, long.MaxValue, 0x1_0000_0000L,
        0x1_0000_0001L, 0xFFFF_FFFFL, int.MinValue, int.MaxValue,
    ];

    /// <summary>
    /// Compares ==, !=, Equals(T), Equals(object) and GetHashCode of every pair of
    /// fixed-point values with the same members of the corresponding records.
    /// </summary>
    private static void AssertRecordEquality<TFixed, TRecord>(
        TFixed[] values,
        TRecord[] records)
        where TFixed : struct, IEquatable<TFixed>,
            IEqualityOperators<TFixed, TFixed, bool>
        where TRecord : struct, IEquatable<TRecord>,
            IEqualityOperators<TRecord, TRecord, bool>
    {
        Assert.Equal(records.Length, values.Length);
        for (int i = 0; i < values.Length; ++i)
        {
            var value = values[i];
            var record = records[i];
            Assert.Equal(record.GetHashCode(), value.GetHashCode());
            Assert.False(value.Equals((object?)null));
            Assert.False(value.Equals((object)record));
            for (int j = 0; j < values.Length; ++j)
            {
                var expected = record.Equals(records[j]);
                Assert.Equal(expected, value.Equals(values[j]));
                Assert.Equal(expected, value.Equals((object)values[j]));
                Assert.Equal(record == records[j], value == values[j]);
                Assert.Equal(record != records[j], value != values[j]);
                Assert.Equal(expected, value == values[j]);
            }
        }
    }

    private static void AssertIntRecordEquality<TFixed>(Func<int, TFixed> create)
        where TFixed : struct, IEquatable<TFixed>,
            IEqualityOperators<TFixed, TFixed, bool> =>
        AssertRecordEquality(
            IntValues.Select(create).ToArray(),
            IntValues.Select(v => new IntRecord(v)).ToArray());

    private static void AssertLongRecordEquality<TFixed>(Func<long, TFixed> create)
        where TFixed : struct, IEquatable<TFixed>,
            IEqualityOperators<TFixed, TFixed, bool> =>
        AssertRecordEquality(
            LongValues.Select(create).ToArray(),
            LongValues.Select(v => new LongRecord(v)).ToArray());

    [Fact]
    public void FixedInt2DP_MatchesRecordEquality() =>
        AssertIntRecordEquality(v => new FixedInt2DP(v));

    [Fact]
    public void FixedInt4DP_MatchesRecordEquality() =>
        AssertIntRecordEquality(v => new FixedInt4DP(v));

    [Fact]
    public void FixedInt6DP_MatchesRecordEquality() =>
        AssertIntRecordEquality(v => new FixedInt6DP(v));

    [Fact]
    public void FixedLong2DP_MatchesRecordEquality() =>
        AssertLongRecordEquality(v => new FixedLong2DP(v));

    [Fact]
    public void FixedLong4DP_MatchesRecordEquality() =>
        AssertLongRecordEquality(v => new FixedLong4DP(v));

    [Fact]
    public void FixedLong6DP_MatchesRecordEquality() =>
        AssertLongRecordEquality(v => new FixedLong6DP(v));

    [Fact]
    public void FixedLong8DP_MatchesRecordEquality() =>
        AssertLongRecordEquality(v => new FixedLong8DP(v));

    /// <summary>
    /// The fixed-point types stay records: Deconstruct, with expressions, ToString
    /// and the comparison members are unchanged.
    /// </summary>
    [Fact]
    public void FixedIntTypes_StayRecords()
    {
        var value = new FixedInt2DP(-150);
        value.Deconstruct(out int rawValue);
        Assert.Equal(-150, rawValue);
        Assert.Equal(new FixedInt2DP(7), value with { RawValue = 7 });
        Assert.Equal(
            "1.50",
            new FixedInt2DP(150).ToString(null, NumberFormatInfo.InvariantInfo));
        Assert.True(value < FixedInt2DP.Zero);
        Assert.Equal(-1, value.CompareTo(FixedInt2DP.Zero));
        Assert.Equal(0, value.CompareTo((object)new FixedInt2DP(-150)));

        var longValue = new FixedLong8DP(0x1_0000_0000L);
        Assert.Equal(new FixedLong8DP(0x1_0000_0000L), longValue);
        Assert.NotEqual(new FixedLong8DP(0L), longValue);
    }

    /// <summary>
    /// Every fixed-point type declares Equals(T) and GetHashCode itself, so that no
    /// fixed-point type falls back to the generated equality, which uses
    /// EqualityComparer{T}.Default and does not compile in kernels. Both members
    /// are marked for aggressive inlining.
    /// </summary>
    [Fact]
    public void EveryFixedIntType_DeclaresEquality()
    {
        var fixedIntTypes = typeof(FixedInt2DP).Assembly.GetTypes()
            .Where(type => type.IsValueType &&
                type.Namespace == "ILGPU.FixedPrecision" &&
                type.GetProperty("RawValue") is not null &&
                type.GetInterfaces().Any(i => i.IsGenericType &&
                    i.GetGenericTypeDefinition() == typeof(INumber<>)))
            .ToArray();
        Assert.Equal(7, fixedIntTypes.Length);
        foreach (var type in fixedIntTypes)
        {
            var equals = type.GetMethod(
                nameof(Equals),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                [type]);
            Assert.NotNull(equals);
            Assert.Null(equals.GetCustomAttribute<CompilerGeneratedAttribute>());
            Assert.True(equals.GetMethodImplementationFlags().HasFlag(
                MethodImplAttributes.AggressiveInlining));
            var hashCode = type.GetMethod(
                nameof(GetHashCode),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                Type.EmptyTypes);
            Assert.NotNull(hashCode);
            Assert.Null(hashCode.GetCustomAttribute<CompilerGeneratedAttribute>());
            Assert.True(hashCode.GetMethodImplementationFlags().HasFlag(
                MethodImplAttributes.AggressiveInlining));
        }
    }
}

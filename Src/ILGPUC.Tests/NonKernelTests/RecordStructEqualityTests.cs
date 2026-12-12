// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RecordStructEqualityTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that the equality members of KernelIndex, KernelSize and
/// XMath.IntegerParts behave exactly like the members a record generates: each value
/// is compared with a record of the same fields that keeps the generated members.
/// </summary>
public sealed class RecordStructEqualityTests
{
    private readonly record struct LongIntRecord(long First, int Second);
    private readonly record struct UIntUIntRecord(uint Lower, uint Upper);

    /// <summary>
    /// The long fields: zero, negative and boundary values, values that differ only
    /// in their upper 32 bits and values with equal hash codes.
    /// </summary>
    private static readonly long[] LongValues =
    [
        0L, 1L, -1L, 2L, long.MinValue, long.MaxValue, 0x1_0000_0000L,
        0x1_0000_0001L, 0xFFFF_FFFFL, int.MinValue, int.MaxValue,
        0x1_0000_0002L, 0x2_0000_0001L,
    ];

    /// <summary>
    /// The int fields: zero, negative and boundary values.
    /// </summary>
    private static readonly int[] IntValues =
        [0, 1, -1, 2, 7, int.MinValue, int.MaxValue];

    /// <summary>
    /// The uint fields: zero and boundary values.
    /// </summary>
    private static readonly uint[] UIntValues =
        [0U, 1U, 2U, 0x8000_0000U, uint.MaxValue, 0xFFFF_FFFEU];

    private static readonly (long, int)[] LongIntPairs =
        LongValues.SelectMany(l => IntValues.Select(i => (l, i))).ToArray();

    private static readonly (uint, uint)[] UIntPairs =
        UIntValues.SelectMany(l => UIntValues.Select(u => (l, u))).ToArray();

    /// <summary>
    /// Compares Equals(T), Equals(object) and GetHashCode of every pair of values
    /// with the same members of the corresponding records, and == and != through
    /// the given operators.
    /// </summary>
    private static void AssertRecordEquality<T, TRecord>(
        T[] values,
        TRecord[] records,
        Func<T, T, bool> equal,
        Func<T, T, bool> notEqual)
        where T : struct, IEquatable<T>
        where TRecord : struct, IEquatable<TRecord>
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
                Assert.Equal(expected, equal(value, values[j]));
                Assert.Equal(!expected, notEqual(value, values[j]));
            }
        }
    }

    [Fact]
    public void KernelIndex_MatchesRecordEquality() =>
        AssertRecordEquality(
            LongIntPairs.Select(p => new KernelIndex(p.Item1, p.Item2)).ToArray(),
            LongIntPairs.Select(p => new LongIntRecord(p.Item1, p.Item2)).ToArray(),
            (a, b) => a == b,
            (a, b) => a != b);

    [Fact]
    public void KernelSize_MatchesRecordEquality() =>
        AssertRecordEquality(
            LongIntPairs.Select(p => new KernelSize(p.Item1, p.Item2)).ToArray(),
            LongIntPairs.Select(p => new LongIntRecord(p.Item1, p.Item2)).ToArray(),
            (a, b) => a == b,
            (a, b) => a != b);

    [Fact]
    public void IntegerParts_MatchesRecordEquality() =>
        AssertRecordEquality(
            UIntPairs.Select(p => new XMath.IntegerParts(p.Item1, p.Item2)).ToArray(),
            UIntPairs.Select(p => new UIntUIntRecord(p.Item1, p.Item2)).ToArray(),
            (a, b) => a == b,
            (a, b) => a != b);

    /// <summary>
    /// The types stay records: Deconstruct, with expressions, ToString and the
    /// comparison members are unchanged.
    /// </summary>
    [Fact]
    public void RecordStructs_StayRecords()
    {
        var index = new KernelIndex(3L, -2);
        index.Deconstruct(out long gridIndex, out int groupIndex);
        Assert.Equal((3L, -2), (gridIndex, groupIndex));
        Assert.Equal(new KernelIndex(3L, 5), index with { GroupIndex = 5 });
        Assert.Equal("(3, -2)", index.ToString());
        Assert.True(index < new KernelIndex(4L, -5));
        Assert.Equal(0, index.CompareTo(new KernelIndex(3L, -2)));

        var size = new KernelSize(4L, 32);
        size.Deconstruct(out long gridSize, out int groupSize);
        Assert.Equal((4L, 32), (gridSize, groupSize));
        Assert.Equal(new KernelSize(8L, 32), size with { GridSize = 8L });
        Assert.Equal("4x32", size.ToString());
        Assert.Equal(0, size.CompareTo(new KernelSize(2L, 64)));
        Assert.NotEqual(new KernelSize(2L, 64), size);

        var parts = XMath.Decompose(0x1_0000_0002L);
        parts.Deconstruct(out uint lower, out uint upper);
        Assert.Equal((2U, 1U), (lower, upper));
        Assert.Equal(new XMath.IntegerParts(2U, 1U), parts);
        Assert.Equal(new XMath.IntegerParts(7U, 1U), parts with { Lower = 7U });
        Assert.Equal(0x1_0000_0002UL, parts.ToULong());
        Assert.Equal(
            new UIntUIntRecord(2U, 1U).ToString().Replace(
                nameof(UIntUIntRecord),
                nameof(XMath.IntegerParts)),
            parts.ToString());
    }

    /// <summary>
    /// KernelIndex, KernelSize and XMath.IntegerParts declare Equals(T) and
    /// GetHashCode themselves, so that none of them falls back to the generated
    /// equality, which uses EqualityComparer{T}.Default and does not compile in
    /// kernels. The test guards that the explicit members stay declared, as it
    /// checks the declaration and not the result; the behavior of the members is
    /// covered by the host tests above and by the RecordStructEquality execution
    /// program, which runs them in kernels.
    /// </summary>
    [Theory]
    [InlineData(typeof(KernelIndex))]
    [InlineData(typeof(KernelSize))]
    [InlineData(typeof(XMath.IntegerParts))]
    public void RecordStruct_DeclaresEquality(Type type)
    {
        const BindingFlags Flags =
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var equals = type.GetMethod(nameof(Equals), Flags, [type]);
        Assert.NotNull(equals);
        Assert.Null(equals.GetCustomAttribute<CompilerGeneratedAttribute>());
        var hashCode = type.GetMethod(nameof(GetHashCode), Flags, Type.EmptyTypes);
        Assert.NotNull(hashCode);
        Assert.Null(hashCode.GetCustomAttribute<CompilerGeneratedAttribute>());
        Assert.Contains(typeof(IEquatable<>).MakeGenericType(type), type.GetInterfaces());
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelSizeComparisonTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that CompareTo and the comparison operators of KernelSize and
/// KernelIndex order their values ascending, as documented: KernelSize by its number
/// of threads, KernelIndex by its grid index first and its group index second.
/// </summary>
public sealed class KernelSizeComparisonTests
{
    /// <summary>
    /// Kernel sizes with distinct, equal and boundary thread counts, including sizes
    /// that differ in their grid and group sizes but launch the same number of
    /// threads.
    /// </summary>
    private static readonly KernelSize[] Sizes =
    [
        new(0, 0), new(1, 1), new(1, 2), new(2, 1), new(1, 32), new(4, 32),
        new(32, 4), new(2, 64), new(-1, 1), new(1, -1), new(-2, 3),
        new(int.MaxValue, 1), new(1, int.MaxValue), new(0x1_0000_0000L, 1),
        new(0x8000_0000L, 2), new(long.MaxValue, 1), new(long.MinValue, 1),
        new(0, int.MinValue),
    ];

    /// <summary>
    /// Kernel indices with zero, negative and boundary components, including indices
    /// that differ only in their grid or only in their group index.
    /// </summary>
    private static readonly KernelIndex[] Indices =
    [
        new(0, 0), new(0, 1), new(1, 0), new(1, 1), new(0, -1), new(-1, 0),
        new(-1, int.MaxValue), new(1, int.MinValue), new(0, int.MaxValue),
        new(0, int.MinValue), new(long.MaxValue, 0), new(long.MinValue, 0),
        new(long.MaxValue, int.MaxValue), new(long.MinValue, int.MinValue),
        new(0x1_0000_0000L, 0), new(0xFFFF_FFFFL, int.MaxValue),
    ];

    /// <summary>
    /// Checks every operator of every ordered pair against the sign of the given
    /// expected comparison.
    /// </summary>
    private static void AssertOrder<T>(
        T[] values,
        Func<T, T, int> expected,
        Func<T, T, bool> greater,
        Func<T, T, bool> greaterEqual,
        Func<T, T, bool> less,
        Func<T, T, bool> lessEqual)
        where T : IComparable<T>
    {
        foreach (var left in values)
        {
            foreach (var right in values)
            {
                int sign = Math.Sign(expected(left, right));
                string pair = $"{left} vs {right}";
                Assert.True(
                    sign == Math.Sign(left.CompareTo(right)),
                    $"CompareTo: {pair}");
                Assert.True((sign > 0) == greater(left, right), $">: {pair}");
                Assert.True((sign >= 0) == greaterEqual(left, right), $">=: {pair}");
                Assert.True((sign < 0) == less(left, right), $"<: {pair}");
                Assert.True((sign <= 0) == lessEqual(left, right), $"<=: {pair}");
            }
        }
    }

    [Fact]
    public void KernelSize_OperatorsCompareByNumThreadsAscending() =>
        AssertOrder(
            Sizes,
            (left, right) => left.NumThreads.CompareTo(right.NumThreads),
            (left, right) => left > right,
            (left, right) => left >= right,
            (left, right) => left < right,
            (left, right) => left <= right);

    [Fact]
    public void KernelSize_MoreThreadsIsGreater()
    {
        var small = new KernelSize(1, 32);
        var large = new KernelSize(4, 32);

        Assert.True(large > small);
        Assert.True(large >= small);
        Assert.False(large < small);
        Assert.False(large <= small);
        Assert.True(small < large);
        Assert.True(small <= large);
        Assert.False(small > large);
        Assert.False(small >= large);
        Assert.True(large.CompareTo(small) > 0);
        Assert.True(small.CompareTo(large) < 0);
    }

    [Fact]
    public void KernelSize_EqualThreadCountsCompareEqual()
    {
        var wide = new KernelSize(32, 4);
        var tall = new KernelSize(4, 32);

        Assert.Equal(0, wide.CompareTo(tall));
        Assert.Equal(0, tall.CompareTo(wide));
        Assert.False(wide > tall);
        Assert.False(wide < tall);
        Assert.True(wide >= tall);
        Assert.True(wide <= tall);
        Assert.NotEqual(wide, tall);
    }

    /// <summary>
    /// The order by thread count is not consistent with equality: 4x32 and 8x16
    /// compare as 0 and are neither greater nor less, but they are not equal.
    /// </summary>
    [Fact]
    public void KernelSize_SameThreadCountComparesZeroButIsNotEqual()
    {
        var left = new KernelSize(4, 32);
        var right = new KernelSize(8, 16);

        Assert.Equal(0, left.CompareTo(right));
        Assert.False(left.Equals(right));
        Assert.True(left != right);
        Assert.False(left == right);
        Assert.False(left > right);
        Assert.False(left < right);
    }

    [Fact]
    public void KernelSize_SortsAscending()
    {
        var sorted = new List<KernelSize>(Sizes);
        sorted.Sort();
        var expected = Sizes.OrderBy(size => size.NumThreads).Select(s => s.NumThreads);

        Assert.Equal(expected, sorted.Select(size => size.NumThreads));
        Assert.True(Comparer<KernelSize>.Default.Compare(
            new KernelSize(2, 1),
            new KernelSize(1, 1)) > 0);
    }

    [Fact]
    public void KernelIndex_OperatorsCompareGridIndexFirst() =>
        AssertOrder(
            Indices,
            (left, right) => left.GridIndex != right.GridIndex
                ? left.GridIndex.CompareTo(right.GridIndex)
                : left.GroupIndex.CompareTo(right.GroupIndex),
            (left, right) => left > right,
            (left, right) => left >= right,
            (left, right) => left < right,
            (left, right) => left <= right);

    [Fact]
    public void KernelIndex_GridIndexDominatesGroupIndex()
    {
        var first = new KernelIndex(0, int.MaxValue);
        var second = new KernelIndex(1, 0);

        Assert.True(first < second);
        Assert.True(second > first);
        Assert.True(new KernelIndex(1, 1) > new KernelIndex(1, 0));
        Assert.True(new KernelIndex(1, 1) >= new KernelIndex(1, 1));
        Assert.True(new KernelIndex(1, 1) <= new KernelIndex(1, 1));
        Assert.False(new KernelIndex(1, 1) < new KernelIndex(1, 1));
        Assert.Equal(0, new KernelIndex(-1, -1).CompareTo(new KernelIndex(-1, -1)));
    }
}

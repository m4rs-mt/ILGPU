// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IntIndexRangeTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Pins the host behavior of the 32-bit index range checks: sizes, lengths, extents
/// and strides that do not fit into a 32-bit integer throw an
/// <see cref="OverflowException"/> instead of failing a trace assertion, which
/// terminates the process with the default trace listeners and wraps silently
/// without them. Values at the limits of the 32-bit range are accepted.
/// </summary>
public sealed class IntIndexRangeTests
{
    private const long TwoPow31 = 1L << 31;
    private const long TwoPow32 = 1L << 32;
    private const long BelowMin = int.MinValue - 1L;
    private const int Max = int.MaxValue;
    private const int Min = int.MinValue;

    /// <summary>
    /// A view without a buffer: the checked properties only read its length.
    /// </summary>
    private static ArrayView<int> View(long length) => new(null!, 0, length);

    public static TheoryData<string, long, Func<object>> OutOfRange => new()
    {
        { "AssertIntIndex", TwoPow31, () => Check(TwoPow31, range: false) },
        { "AssertIntIndex min", BelowMin, () => Check(BelowMin, range: false) },
        { "AssertIntIndexRange", TwoPow31, () => Check(TwoPow31, range: true) },
        { "AssertIntIndexRange min", BelowMin, () => Check(BelowMin, range: true) },
        { "Index2D.Size", TwoPow32, () => new Index2D(65536, 65536).Size },
        { "Index2D.Size 2^31", TwoPow31, () => new Index2D(65536, 32768).Size },
        { "Index3D.Size", TwoPow32, () => new Index3D(2048, 2048, 1024).Size },
        { "Index3D.Size < 0", -TwoPow32, () => new Index3D(-65536, 65536, 1).Size },
        {
            "LongIndex1D.ToIntIndex",
            TwoPow32,
            () => new LongIndex1D(TwoPow32).ToIntIndex()
        },
        {
            "LongIndex2D.ToIntIndex",
            TwoPow31,
            () => new LongIndex2D(1, TwoPow31).ToIntIndex()
        },
        {
            "LongIndex3D.ToIntIndex",
            BelowMin,
            () => new LongIndex3D(1, 1, BelowMin).ToIntIndex()
        },
        { "GetIntSize", TwoPow32, () => new LongIndex2D(65536, 65536).GetIntSize() },
        { "ArrayView.IntLength", TwoPow31, () => View(TwoPow31).IntLength },
        { "ArrayView.IntExtent", TwoPow31, () => View(TwoPow31).IntExtent },
        {
            "ArrayView2D.IntLength",
            TwoPow32,
            () => new ArrayView2D<int, Stride2D.DenseX>(
                View(TwoPow32),
                new LongIndex2D(65536, 65536),
                new Stride2D.DenseX(65536)).IntLength
        },
        {
            "ArrayView2D.IntExtent",
            TwoPow31,
            () => new ArrayView2D<int, Stride2D.DenseX>(
                View(TwoPow31),
                new LongIndex2D(TwoPow31, 1),
                new Stride2D.DenseX(int.MaxValue)).IntExtent
        },
        {
            "Stride2D.DenseX.FromExtent",
            TwoPow31,
            () => Stride2D.DenseX.FromExtent(new LongIndex2D(TwoPow31, 1))
        },
        {
            "Stride2D.DenseY.FromExtent",
            TwoPow31,
            () => Stride2D.DenseY.FromExtent(new LongIndex2D(1, TwoPow31))
        },
        {
            "Stride3D.DenseXY.FromExtent",
            TwoPow32,
            () => Stride3D.DenseXY.FromExtent(new Index3D(65536, 65536, 1))
        },
        {
            "Stride3D.DenseZY.FromExtent",
            TwoPow32,
            () => Stride3D.DenseZY.FromExtent(new LongIndex3D(1, 65536, 65536))
        },
        {
            "Stride2D.General.FromExtent",
            TwoPow31,
            () => Stride2D.General.FromExtent(new LongIndex2D(1, TwoPow31))
        },
    };

    /// <summary>
    /// Calls one of the range checks and returns the value.
    /// </summary>
    private static object Check(long value, bool range)
    {
        if (range)
            IndexTypeExtensions.AssertIntIndexRange(value);
        else
            IndexTypeExtensions.AssertIntIndex(value);
        return value;
    }

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void OutOfRange_ThrowsOverflowException(
        string name,
        long value,
        Func<object> check)
    {
        var exception = Assert.Throws<OverflowException>(check);
        Assert.Equal(
            $"The value {value} is out of the range of a 32-bit index " +
            $"({int.MinValue} to {int.MaxValue})",
            exception.Message);
        Assert.NotEmpty(name);
    }

    public static TheoryData<string, long, Func<long>> InRange => new()
    {
        { "AssertIntIndex max", int.MaxValue, () => (long)Check(Max, false) },
        { "AssertIntIndex min", int.MinValue, () => (long)Check(Min, false) },
        { "AssertIntIndexRange max", int.MaxValue, () => (long)Check(Max, true) },
        { "AssertIntIndexRange min", int.MinValue, () => (long)Check(Min, true) },
        { "Index2D.Size", 46340L * 46340, () => new Index2D(46340, 46340).Size },
        { "Index2D.Size max", int.MaxValue, () => new Index2D(int.MaxValue, 1).Size },
        { "Index3D.Size", 1290L * 1290 * 1290, () => new Index3D(1290, 1290, 1290).Size },
        { "Index3D.Size min", int.MinValue, () => new Index3D(int.MinValue, 1, 1).Size },
        {
            "LongIndex3D.ToIntIndex",
            int.MaxValue,
            () => new LongIndex3D(1, int.MinValue, int.MaxValue).ToIntIndex().Z
        },
        { "GetIntSize", int.MaxValue, () => new LongIndex1D(int.MaxValue).GetIntSize() },
        { "ArrayView.IntLength", int.MaxValue, () => View(int.MaxValue).IntLength },
        { "ArrayView.IntExtent", int.MaxValue, () => View(int.MaxValue).IntExtent.X },
        {
            "ArrayView2D.IntLength",
            int.MaxValue,
            () => new ArrayView2D<int, Stride2D.DenseX>(
                View(int.MaxValue),
                new LongIndex2D(int.MaxValue, 1),
                new Stride2D.DenseX(int.MaxValue)).IntLength
        },
        {
            "Stride3D.DenseXY.FromExtent",
            46340L * 46340,
            () => Stride3D.DenseXY.FromExtent(new Index3D(46340, 46340, 1)).ZStride
        },
    };

    [Theory]
    [MemberData(nameof(InRange))]
    public void InRange_ReturnsExactValue(string name, long expected, Func<long> check)
    {
        Assert.Equal(expected, check());
        Assert.NotEmpty(name);
    }
}

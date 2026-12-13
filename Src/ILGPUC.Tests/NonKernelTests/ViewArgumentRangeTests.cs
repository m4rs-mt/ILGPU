// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ViewArgumentRangeTests.cs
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
/// Pins the host behavior of the argument checks of views and strides: view
/// constructors, sub views, dense, 2D and 3D view conversions and stride constructors
/// throw an <see cref="ArgumentOutOfRangeException"/> that names the argument,
/// instead of failing a trace assertion, which terminates the process with the
/// default trace listeners. Arguments at the limits are accepted.
/// </summary>
public sealed class ViewArgumentRangeTests
{
    private const string Negative = "The value must not be negative";
    private const string SubView = "The sub view is out of the range of the view";
    private const string Dense =
        "The stride of the view is not compatible with a dense view";
    private const string Extent = "The extent needs more elements than the view has";
    private const string Stride = "The stride must be at least 1";
    private const string BelowY =
        "The stride must not be less than the stride of the Y dimension";

    /// <summary>
    /// A view without a buffer: the checks only read its index and length.
    /// </summary>
    private static ArrayView<int> View(long length) => new(null!, 0, length);

    private static ArrayView1D<int, Stride1D.Dense> View1D(long length) =>
        new(View(length), new LongIndex1D(length), default);

    private static ArrayView2D<int, Stride2D.DenseX> View2D(long x, long y) =>
        new(View(x * y), new LongIndex2D(x, y), new Stride2D.DenseX((int)x));

    private static ArrayView1D<int, Stride1D.General> General1D(
        long length,
        int stride) =>
        new(View(length), new LongIndex1D(length), new Stride1D.General(stride));

    private static ArrayView2D<int, Stride2D.General> General2D(int x, int y) =>
        new(View(16), new LongIndex2D(2, 2), new Stride2D.General(new Index2D(x, y)));

    private static ArrayView3D<int, Stride3D.General> General3D(int x, int y, int z) =>
        new(
            View(64),
            new LongIndex3D(2, 2, 2),
            new Stride3D.General(new Index3D(x, y, z)));

    private static ArrayView3D<int, Stride3D.DenseXY> View3D(long x, long y, long z) =>
        new(
            View(x * y * z),
            new LongIndex3D(x, y, z),
            new Stride3D.DenseXY((int)x, (int)(x * y)));

    public static TheoryData<string, string, string, Func<object>> OutOfRange => new()
    {
        { "ArrayView index", "index", Negative, () => new ArrayView<int>(null!, -1, 1) },
        {
            "ArrayView length",
            "length",
            Negative,
            () => new ArrayView<int>(null!, 0, -1)
        },
        { "SubView(long)", "index", SubView, () => View(4).SubView(5L) },
        { "SubView(long) = Length", "index", SubView, () => View(4).SubView(4L) },
        { "SubView(long) < 0", "index", SubView, () => View(4).SubView(-1L) },
        { "SubView(long, long) index", "index", SubView, () => View(4).SubView(5L, 0L) },
        {
            "SubView(long, long) length",
            "subViewLength",
            SubView,
            () => View(4).SubView(1L, 4L)
        },
        { "SubView(int, int) index", "index", SubView, () => View(4).SubView(-1, 1) },
        {
            "SubView(int, int) length",
            "subViewLength",
            SubView,
            () => View(4).SubView(1, 4)
        },
        {
            "SubView(long, long) length overflow",
            "subViewLength",
            SubView,
            () => View(4).SubView(1L, long.MaxValue)
        },
        {
            "SubView(long, long) negative length",
            "subViewLength",
            SubView,
            () => View(4).SubView(1L, -1L)
        },
        {
            "SubView(int, int) negative length",
            "subViewLength",
            SubView,
            () => View(4).SubView(1, -1)
        },
        {
            "ArrayView1D.AsDense",
            "stride",
            Dense,
            () => General1D(4, 2).AsDense()
        },
        { "AsDenseX", "stride", Dense, () => General2D(2, 4).AsDenseX() },
        { "AsDenseY", "stride", Dense, () => General2D(4, 2).AsDenseY() },
        { "AsDenseXY", "stride", Dense, () => General3D(2, 1, 4).AsDenseXY() },
        { "AsDenseZY", "stride", Dense, () => General3D(4, 1, 2).AsDenseZY() },
        {
            "ArrayView1D.SubView(Index1D)",
            "extent",
            SubView,
            () => View1D(4).SubView(new Index1D(1), new Index1D(4))
        },
        {
            "ArrayView1D.SubView(LongIndex1D)",
            "index",
            SubView,
            () => View1D(4).SubView(new LongIndex1D(-1), new LongIndex1D(1))
        },
        {
            "ArrayView1D.SubView(Index1D) extent overflow",
            "extent",
            SubView,
            () => View1D(4).SubView(new Index1D(1), new Index1D(int.MaxValue))
        },
        {
            "ArrayView1D.SubView(LongIndex1D) extent overflow",
            "extent",
            SubView,
            () => View1D(4).SubView(new LongIndex1D(1), new LongIndex1D(long.MaxValue))
        },
        {
            "ArrayView1D.SubView(LongIndex1D) negative extent",
            "extent",
            SubView,
            () => View1D(4).SubView(new LongIndex1D(1), new LongIndex1D(-1))
        },
        {
            "ArrayView2D.SubView(LongIndex2D) extent overflow",
            "extent",
            SubView,
            () => View2D(2, 2).SubView(
                new LongIndex2D(0, 1),
                new LongIndex2D(1, long.MaxValue))
        },
        {
            "ArrayView2D.SubView(Index2D) negative extent",
            "extent",
            SubView,
            () => View2D(2, 2).SubView(new Index2D(0, 0), new Index2D(1, -1))
        },
        {
            "ArrayView2D.SubView(Index2D)",
            "extent",
            SubView,
            () => View2D(2, 2).SubView(new Index2D(0, 1), new Index2D(1, 2))
        },
        {
            "ArrayView2D.SubView(LongIndex2D)",
            "index",
            SubView,
            () => View2D(2, 2).SubView(new LongIndex2D(-1, 0), new LongIndex2D(1, 1))
        },
        {
            "ArrayView3D.SubView(Index3D)",
            "extent",
            SubView,
            () => View3D(1, 2, 2).SubView(new Index3D(0, 0, 1), new Index3D(1, 1, 2))
        },
        {
            "ArrayView3D.SubView(LongIndex3D)",
            "index",
            SubView,
            () => View3D(1, 2, 2).SubView(
                new LongIndex3D(2, 0, 0),
                new LongIndex3D(0, 1, 1))
        },
        {
            "As2DView",
            "extent",
            Extent,
            () => View1D(4).As2DView(new LongIndex2D(4, 4), new Stride2D.DenseX(4))
        },
        {
            "As2DDenseXView",
            "extent",
            Extent,
            () => View1D(4).As2DDenseXView(new LongIndex2D(2, 3))
        },
        {
            "As3DView",
            "extent",
            Extent,
            () => View1D(4).As3DView(
                new LongIndex3D(2, 2, 2),
                new Stride3D.DenseXY(2, 4))
        },
        { "Stride2D.DenseX", "yStride", Stride, () => new Stride2D.DenseX(0) },
        { "Stride2D.DenseY", "xStride", Stride, () => new Stride2D.DenseY(-1) },
        {
            "Stride3D.DenseXY yStride",
            "yStride",
            Stride,
            () => new Stride3D.DenseXY(0, 1)
        },
        {
            "Stride3D.DenseXY zStride",
            "zStride",
            Stride,
            () => new Stride3D.DenseXY(1, 0)
        },
        { "Stride3D.DenseXY order", "zStride", BelowY, () => new Stride3D.DenseXY(2, 1) },
        {
            "Stride3D.DenseZY xStride",
            "xStride",
            Stride,
            () => new Stride3D.DenseZY(0, 1)
        },
        {
            "Stride3D.DenseZY yStride",
            "yStride",
            Stride,
            () => new Stride3D.DenseZY(1, 0)
        },
        { "Stride3D.DenseZY order", "xStride", BelowY, () => new Stride3D.DenseZY(1, 2) },
        {
            "Stride1D.General",
            "stride",
            Negative,
            () => new Stride1D.General(new Index1D(-1))
        },
        {
            "Stride2D.General",
            "stride",
            Negative,
            () => new Stride2D.General(new Index2D(1, -1))
        },
        {
            "Stride3D.General",
            "stride",
            Negative,
            () => new Stride3D.General(new Index3D(-1, 1, 1))
        },
    };

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void OutOfRange_ThrowsArgumentOutOfRangeException(
        string name,
        string paramName,
        string message,
        Func<object> check)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(check);
        Assert.Equal(paramName, exception.ParamName);
        Assert.StartsWith($"{message} (Parameter '{paramName}')", exception.Message);
        Assert.NotEmpty(name);
    }

    public static TheoryData<string, long, Func<long>> InRange => new()
    {
        { "ArrayView", 0, () => new ArrayView<int>(null!, 0, 0).Length },
        { "SubView(long) last", 1, () => View(4).SubView(3L).Length },
        { "SubView(long) empty", 0, () => View(0).SubView(0L).Length },
        { "SubView(long, long) all", 4, () => View(4).SubView(0L, 4L).Length },
        { "SubView(long, long) empty", 0, () => View(0).SubView(0L, 0L).Length },
        {
            "SubView(long, long) overflowing length at the end",
            1,
            () => View(long.MaxValue).SubView(long.MaxValue - 1L, 1L).Length
        },
        { "SubView(int, int) tail", 1, () => View(4).SubView(3, 1).Length },
        {
            "ArrayView1D.SubView",
            3,
            () => View1D(4).SubView(new Index1D(1), new Index1D(3)).Length
        },
        {
            "ArrayView1D.SubView empty",
            0,
            () => View1D(0).SubView(new Index1D(0), new Index1D(0)).Length
        },
        {
            "ArrayView2D.SubView",
            2,
            () => View2D(2, 2).SubView(new Index2D(1, 0), new Index2D(1, 2)).Extent.Size
        },
        {
            "ArrayView3D.SubView",
            4,
            () => View3D(1, 2, 2).SubView(
                new LongIndex3D(0, 0, 0),
                new LongIndex3D(1, 2, 2)).Extent.Size
        },
        {
            "As2DView",
            4,
            () => View1D(4).As2DView(
                new LongIndex2D(2, 2),
                new Stride2D.DenseX(2)).Extent.Size
        },
        {
            "As3DView",
            8,
            () => View1D(8).As3DView(
                new LongIndex3D(2, 2, 2),
                new Stride3D.DenseXY(2, 4)).Extent.Size
        },
        { "ArrayView1D.AsDense", 4, () => General1D(4, 1).AsDense().Length },
        { "AsDenseX", 4, () => General2D(1, 2).AsDenseX().Extent.Size },
        { "AsDenseY", 4, () => General2D(2, 1).AsDenseY().Extent.Size },
        { "AsDenseXY", 8, () => General3D(1, 2, 4).AsDenseXY().Extent.Size },
        { "AsDenseZY", 8, () => General3D(4, 2, 1).AsDenseZY().Extent.Size },
        { "Stride2D.DenseX", 1, () => new Stride2D.DenseX(1).YStride },
        { "Stride2D.DenseY", 1, () => new Stride2D.DenseY(1).XStride },
        { "Stride3D.DenseXY", 1, () => new Stride3D.DenseXY(1, 1).ZStride },
        { "Stride3D.DenseZY", 1, () => new Stride3D.DenseZY(1, 1).XStride },
        { "Stride2D.General", 0, () => new Stride2D.General(new Index2D(0, 0)).YStride },
    };

    [Theory]
    [MemberData(nameof(InRange))]
    public void InRange_ReturnsValue(string name, long expected, Func<long> check)
    {
        Assert.Equal(expected, check());
        Assert.NotEmpty(name);
    }
}

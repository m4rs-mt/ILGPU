// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ViewIndexRangeTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Random;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Vectors;
using System;
using System.Globalization;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Pins the host behavior of the element indexers of views, the alignment arguments
/// of <c>AlignTo</c> and <c>AsAligned</c>, and the state and shift arguments of the
/// random number generators: an index out of range throws an
/// <see cref="IndexOutOfRangeException"/> (as the indexers of arrays and spans do),
/// an invalid argument throws an <see cref="ArgumentOutOfRangeException"/> that names
/// it, instead of failing a trace assertion, which terminates the process with the
/// default trace listeners. Indices and arguments at the limits are accepted. The
/// expected messages are formatted with the current culture like the checks
/// (<c>ArgumentChecks.IndexOutOfRange</c>), so the tests do not depend on the culture
/// of the machine. The zero length dimension rule of the multidimensional indexers
/// only serves sub views: indexing an empty view is rejected.
/// </summary>
public sealed class ViewIndexRangeTests : IDisposable
{
    private const string Index =
        "The index {0} is out of the range of the view of length {1}";
    private const string Dimension = "The {0} index is out of the range of the view";
    private const string Element =
        "The element index is out of the range of the vector";
    private const string Alignment =
        "The alignment must be 1 or a positive multiple of 2 bytes";
    private const string State = "The state must not be zero";
    private const string Shift = "The shift must be in the range 0 to 127";

    private readonly Context context;
    private readonly Accelerator accelerator;
    private readonly MemoryBuffer1D<int, Stride1D.Dense> buffer;

    public ViewIndexRangeTests()
    {
        context = Context.Create(builder => builder.CPU());
        accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        buffer = accelerator.DefaultStream.Allocate1D<int>(8);
        for (int i = 0; i < 8; ++i)
            buffer.View[i] = i;
    }

    public void Dispose()
    {
        buffer.Dispose();
        accelerator.Dispose();
        context.Dispose();
    }

    /// <summary>
    /// A view of the first four elements of the CPU buffer.
    /// </summary>
    private ArrayView<int> View => buffer.View.AsContiguous().SubView(0L, 4L);

    private ArrayView1D<int, Stride1D.Dense> View1D =>
        new(View, new LongIndex1D(4), default);

    private ArrayView2D<int, Stride2D.DenseX> View2D =>
        new(View, new LongIndex2D(2, 2), new Stride2D.DenseX(2));

    private ArrayView3D<int, Stride3D.DenseXY> View3D =>
        new(
            buffer.View.AsContiguous(),
            new LongIndex3D(2, 2, 2),
            new Stride3D.DenseXY(2, 4));

    private SingleVectorView<int> Vector =>
        new(View, new LongIndex1D(2), new Index1D(2), new LongIndex1D(1));

    /// <summary>
    /// An empty view without a buffer: sub views only read its index and length.
    /// </summary>
    private static ArrayView<int> Empty => new(null!, 0, 0);

    private static ArrayView1D<int, Stride1D.Dense> Empty1D =>
        new(Empty, new LongIndex1D(0), default);

    private static ArrayView2D<int, Stride2D.DenseX> Empty2D =>
        new(Empty, new LongIndex2D(0, 0), new Stride2D.DenseX(1));

    private static ArrayView3D<int, Stride3D.DenseXY> Empty3D =>
        new(Empty, new LongIndex3D(0, 0, 0), new Stride3D.DenseXY(1, 1));

    [Theory]
    [InlineData(-1L)]
    [InlineData(4L)]
    [InlineData(long.MinValue)]
    [InlineData(long.MaxValue)]
    public void ArrayView_LongIndexer_ThrowsIndexOutOfRangeException(long index)
    {
        var view = View;
        var exception = Assert.Throws<IndexOutOfRangeException>(() => view[index]);
        Assert.Equal(I(index), exception.Message);
    }

    public static TheoryData<string, string, Func<ViewIndexRangeTests, int>>
        OutOfRange => new()
    {
        { "ArrayView[int]", I(4), t => t.View[4] },
        { "ArrayView[Index1D]", I(-1), t => t.View[new Index1D(-1)] },
        {
            "ArrayView[LongIndex1D]",
            I(4),
            t => t.View[new LongIndex1D(4)]
        },
        { "ArrayView1D[Index1D]", D("X"), t => t.View1D[new Index1D(4)] },
        {
            "ArrayView1D[LongIndex1D]",
            D("X"),
            t => t.View1D[new LongIndex1D(-1)]
        },
        { "ArrayView2D[Index2D] X", D("X"), t => t.View2D[new Index2D(2, 0)] },
        { "ArrayView2D[Index2D] Y", D("Y"), t => t.View2D[new Index2D(0, 2)] },
        {
            "ArrayView2D[LongIndex2D] Y",
            D("Y"),
            t => t.View2D[new LongIndex2D(0, -1)]
        },
        { "ArrayView2D[long, long] X", D("X"), t => t.View2D[2L, 0L] },
        { "ArrayView3D[int, int, int] X", D("X"), t => t.View3D[-1, 0, 0] },
        { "ArrayView3D[Index3D] Y", D("Y"), t => t.View3D[new Index3D(0, 2, 0)] },
        {
            "ArrayView3D[LongIndex3D] Z",
            D("Z"),
            t => t.View3D[new LongIndex3D(0, 0, 2)]
        },
        {
            "ArrayView2D.ComputeLinearIndex",
            D("Y"),
            t => (int)t.View2D.ComputeLinearIndex(new LongIndex2D(0, 2))
        },
        { "SingleVectorView[Index1D]", Element, t => t.Vector[new Index1D(2)] },
        { "SingleVectorView[Index1D] < 0", Element, t => t.Vector[new Index1D(-1)] },
        { "empty ArrayView[long]", I(0, 0), _ => Empty[0L] },
        { "empty ArrayView1D[Index1D]", I(0, 0), _ => Empty1D[new Index1D(0)] },
        {
            "empty ArrayView1D[LongIndex1D]",
            I(0, 0),
            _ => Empty1D[new LongIndex1D(0)]
        },
        { "empty ArrayView2D[Index2D]", I(0, 0), _ => Empty2D[new Index2D(0, 0)] },
        {
            "empty ArrayView2D[LongIndex2D]",
            I(0, 0),
            _ => Empty2D[new LongIndex2D(0, 0)]
        },
        { "empty ArrayView2D[long, long]", I(0, 0), _ => Empty2D[0L, 0L] },
        {
            "empty ArrayView2D[LongIndex2D] X",
            D("X"),
            _ => Empty2D[new LongIndex2D(1, 0)]
        },
        {
            "empty ArrayView2D[Index2D] Y",
            D("Y"),
            _ => Empty2D[new Index2D(0, -1)]
        },
        {
            "empty ArrayView3D[Index3D]",
            I(0, 0),
            _ => Empty3D[new Index3D(0, 0, 0)]
        },
        {
            "empty ArrayView3D[LongIndex3D]",
            I(0, 0),
            _ => Empty3D[new LongIndex3D(0, 0, 0)]
        },
        { "empty ArrayView3D[long, long, long]", I(0, 0), _ => Empty3D[0L, 0L, 0L] },
        {
            "empty ArrayView3D[LongIndex3D] Z",
            D("Z"),
            _ => Empty3D[new LongIndex3D(0, 0, 1)]
        },
    };

    // The checks format their messages with the current culture
    private static string I(long index, long length = 4) =>
        string.Format(CultureInfo.CurrentCulture, Index, index, length);

    private static string D(string dimension) =>
        string.Format(CultureInfo.CurrentCulture, Dimension, dimension);

    [Theory]
    [MemberData(nameof(OutOfRange))]
    public void OutOfRange_ThrowsIndexOutOfRangeException(
        string name,
        string message,
        Func<ViewIndexRangeTests, int> access)
    {
        var exception = Assert.Throws<IndexOutOfRangeException>(() => access(this));
        Assert.Equal(message, exception.Message);
        Assert.NotEmpty(name);
    }

    public static TheoryData<string, string, string, Func<object>> InvalidArgument =>
        new()
    {
        {
            "AlignTo(0)",
            "alignmentInBytes",
            Alignment,
            () => Empty.AlignTo(0).Main.Length
        },
        {
            "AlignTo(3)",
            "alignmentInBytes",
            Alignment,
            () => Empty.AlignTo(3).Main.Length
        },
        {
            "ArrayView1D.AlignTo(-2)",
            "alignmentInBytes",
            Alignment,
            () => new ArrayView1D<int, Stride1D.Dense>(Empty, new LongIndex1D(0), default)
                .AlignTo(-2).Main.Length
        },
        {
            "AsAligned(0)",
            "alignmentInBytes",
            Alignment,
            () => Empty.AsAligned(0).Length
        },
        {
            "ArrayView1D.AsAligned(5)",
            "alignmentInBytes",
            Alignment,
            () => new ArrayView1D<int, Stride1D.Dense>(Empty, new LongIndex1D(0), default)
                .AsAligned(5).Length
        },
        { "XorShift32", "state", State, () => new XorShift32(0) },
        { "XorShift64Star", "state", State, () => new XorShift64Star(0) },
        { "XorShift128", "state0", State, () => new XorShift128(0, 0, 0, 0) },
        { "XorShift128Plus", "state0", State, () => new XorShift128Plus(0, 0) },
        {
            "XorShift32.ShiftPeriod(128)",
            "shift",
            Shift,
            () => ShiftPeriod(new XorShift32(1), 128)
        },
        {
            "XorShift64Star.ShiftPeriod(-1)",
            "shift",
            Shift,
            () => ShiftPeriod(new XorShift64Star(1), -1)
        },
        {
            "XorShift128.ShiftPeriod(128)",
            "shift",
            Shift,
            () => ShiftPeriod(new XorShift128(1, 2, 3, 4), 128)
        },
        {
            "XorShift128Plus.ShiftPeriod(-1)",
            "shift",
            Shift,
            () => ShiftPeriod(new XorShift128Plus(1, 2), -1)
        },
    };

    [Theory]
    [MemberData(nameof(InvalidArgument))]
    public void InvalidArgument_ThrowsArgumentOutOfRangeException(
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

    public static TheoryData<string, long, Func<ViewIndexRangeTests, long>> InRange =>
        new()
    {
        { "ArrayView[long] first", 0, t => t.View[0L] },
        { "ArrayView[int] last", 3, t => t.View[3] },
        { "ArrayView1D[LongIndex1D] last", 3, t => t.View1D[new LongIndex1D(3)] },
        { "ArrayView2D[Index2D] last", 3, t => t.View2D[new Index2D(1, 1)] },
        { "ArrayView2D[long, long]", 2, t => t.View2D[0L, 1L] },
        { "ArrayView3D[LongIndex3D] last", 7, t => t.View3D[new LongIndex3D(1, 1, 1)] },
        { "ArrayView3D[int, int, int]", 5, t => t.View3D[1, 0, 1] },
        { "SingleVectorView[Index1D] last", 3, t => t.Vector[new Index1D(1)] },
        {
            "ArrayView1D.SubView(Index1D) empty",
            0,
            _ => new ArrayView1D<int, Stride1D.Dense>(Empty, new LongIndex1D(0), default)
                .SubView(new Index1D(0), new Index1D(0)).Length
        },
        {
            "ArrayView1D.SubView(LongIndex1D) empty",
            0,
            _ => new ArrayView1D<int, Stride1D.Dense>(Empty, new LongIndex1D(0), default)
                .SubView(new LongIndex1D(0), new LongIndex1D(0)).Length
        },
        {
            "ArrayView2D.SubView(LongIndex2D) empty",
            0,
            _ => new ArrayView2D<int, Stride2D.DenseX>(
                    Empty,
                    new LongIndex2D(0, 0),
                    new Stride2D.DenseX(1))
                .SubView(new LongIndex2D(0, 0), new LongIndex2D(0, 0)).Length
        },
        {
            "ArrayView3D.SubView(LongIndex3D) empty",
            0,
            _ => new ArrayView3D<int, Stride3D.DenseXY>(
                    Empty,
                    new LongIndex3D(0, 0, 0),
                    new Stride3D.DenseXY(1, 1))
                .SubView(new LongIndex3D(0, 0, 0), new LongIndex3D(0, 0, 0)).Length
        },
        { "AlignTo(1)", 4, t => t.View.AlignTo(1).Main.Length },
        {
            "AlignTo(16)",
            4,
            t => t.View.AlignTo(16).Prefix.Length + t.View.AlignTo(16).Main.Length
        },
        { "AsAligned(4)", 4, t => t.View.AsAligned(4).Length },
        { "XorShift128 one state", 0, _ => new XorShift128(0, 0, 0, 1).State0 },
        { "XorShift128Plus one state", 1, _ => (long)new XorShift128Plus(0, 1).State1 },
        {
            "XorShift32.ShiftPeriod(127)",
            1,
            _ => ShiftPeriod(new XorShift32(1), 127) >= 0 ? 1 : 0
        },
        {
            "XorShift64Star.ShiftPeriod(0)",
            1,
            _ => ShiftPeriod(new XorShift64Star(1), 0) >= 0 ? 1 : 0
        },
    };

    [Theory]
    [MemberData(nameof(InRange))]
    public void InRange_ReturnsValue(
        string name,
        long expected,
        Func<ViewIndexRangeTests, long> check)
    {
        Assert.Equal(expected, check(this));
        Assert.NotEmpty(name);
    }

    private static long ShiftPeriod<TRandom>(TRandom random, int shift)
        where TRandom : struct, IRandomProvider
    {
        random.ShiftPeriod(shift);
        return random.NextLong();
    }
}

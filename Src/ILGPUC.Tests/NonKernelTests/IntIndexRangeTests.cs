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
using ILGPU.Runtime.CPU;
using ILGPUC.Backends;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Pins the host behavior of the 32-bit index range checks: sizes, lengths, extents
/// and strides that do not fit into a 32-bit integer throw an
/// <see cref="OverflowException"/> instead of failing a trace assertion, which
/// terminates the process with the default trace listeners and wraps silently
/// without them. Values at the limits of the 32-bit range are accepted. Kernels keep
/// the debug assertions of the checks instead (see
/// <see cref="Kernels_KeepDebugAssertions"/>).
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

    /// <summary>
    /// A dense 1D view without a buffer, which the conversions only check.
    /// </summary>
    private static ArrayView1D<int, Stride1D.Dense> View1D(long length) =>
        new(View(length), length, default);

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
        {
            "As2DDenseXView",
            TwoPow31,
            () => View1D(1).As2DDenseXView(new LongIndex2D(TwoPow31, 0))
        },
        {
            "As2DDenseYView",
            TwoPow31,
            () => View1D(1).As2DDenseYView(new LongIndex2D(0, TwoPow31))
        },
        {
            "As3DDenseXYView",
            TwoPow32,
            () => View1D(1).As3DDenseXYView(new LongIndex3D(65536, 65536, 0))
        },
        {
            "As3DDenseZYView",
            TwoPow32,
            () => View1D(1).As3DDenseZYView(new LongIndex3D(0, 65536, 65536))
        },
        {
            "GetRawData offset",
            TwoPow31,
            () => View(1).GetRawData(null!, TwoPow31, 4)
        },
        {
            "GetRawData extent",
            TwoPow32,
            () => View(1).GetRawData(null!, 0, TwoPow32)
        },
        {
            "Allocate3DDenseXY",
            TwoPow31,
            () => Allocate(stream => stream.Allocate3DDenseXY<int>(
                new LongIndex3D(TwoPow31, 0, 1)))
        },
        {
            "Allocate3DDenseZY",
            TwoPow31,
            () => Allocate(stream => stream.Allocate3DDenseZY<int>(
                new LongIndex3D(1, 0, TwoPow31)))
        },
        {
            "Allocate3DPitchedXY",
            TwoPow31,
            () => Allocate(stream => stream.Allocate3DPitchedXY<int>(
                new LongIndex3D(TwoPow31, 0, 1), 4))
        },
        {
            "Allocate3DPitchedZY",
            TwoPow31,
            () => Allocate(stream => stream.Allocate3DPitchedZY<int>(
                new LongIndex3D(1, 0, TwoPow31), 4))
        },
    };

    /// <summary>
    /// Runs the given allocation on the default stream of a CPU accelerator. The
    /// range checks of the allocations run before any memory is allocated.
    /// </summary>
    private static object Allocate(Func<AcceleratorStream, object> allocate)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        return allocate(accelerator.DefaultStream);
    }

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

    #region Kernels

    // Defined here (not in Kernels/) to avoid auto-discovery by KernelRegistry.

    /// <summary>
    /// Uses the 32-bit index range checks of the index sizes and conversions.
    /// </summary>
    internal static void IndexRangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        Index2D extent2D,
        LongIndex2D longIndex2D)
    {
        data[index] = extent2D.Size + longIndex2D.ToIntIndex().X;
    }

    /// <summary>
    /// The kernel compiler remaps the range checks to their kernel implementations,
    /// which keep the debug assertions of the library: the code of the host
    /// methods, which throw, is never compiled, so that no helper fails to compile
    /// and the checks remain in the module as library assertions.
    /// </summary>
    [Fact]
    public void Kernels_KeepDebugAssertions()
    {
        var kernel = typeof(IntIndexRangeTests).GetMethod(
            nameof(IndexRangeKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;
        using var helper = new CompilationHelper(BackendType.CPU);

        var module = helper.CompileToModule(
            kernel,
            props: null,
            backendType: null,
            frontendCache: null,
            out var failedMethods);

        Assert.Empty(failedMethods);
        var assertions = new List<DebugAssertOperation>();
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var entry in block)
                {
                    if (entry.Value is DebugAssertOperation assertion)
                        assertions.Add(assertion);
                }
            }
        }

        // Index2D.Size and LongIndex2D.ToIntIndex check the 32-bit range with the
        // messages of the kernel implementations of the range checks, which the
        // bounds check of the view access does not use (the module keeps one of the
        // equal checks)
        int rangeChecks = assertions.Count(assertion =>
            assertion.Message is StringValue message &&
            message.String.StartsWith("32-bit index", StringComparison.Ordinal));
        Assert.True(rangeChecks >= 1, "no 32-bit range check in the module");
        Assert.All(assertions, assertion => Assert.True(assertion.IsLibraryCheck));
    }

    #endregion
}

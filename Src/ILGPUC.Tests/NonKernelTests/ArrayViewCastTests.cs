// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayViewCastTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPUC.Tests.Framework;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies that <see cref="ArrayView{T}.Cast{TOther}"/> on the host rejects views
/// whose start in bytes cannot be represented in the target element type.
/// </summary>
public sealed class ArrayViewCastTests
{
    private static long OffsetInBytes<T>(ArrayView<T> view) where T : unmanaged =>
        ((IContiguousArrayView)view).IndexInBytes;

    /// <summary>
    /// Runs <paramref name="action"/> and returns the messages of the assertions it
    /// tripped.
    /// </summary>
    private static string[] RecordAssertions(Action action)
    {
        using var recorder = AssertionRecorder.Start();
        try
        {
            action();
        }
        catch (Exception)
        {
            // The test host may turn a failed assertion into an exception
        }
        return [.. recorder.Failures];
    }

    /// <summary>
    /// Casts of views that start at a multiple of the target element size keep the
    /// start in bytes and assert nothing.
    /// </summary>
    [Theory]
    [InlineData(0, 8)]
    [InlineData(8, 8)]
    [InlineData(4, 4)]
    [InlineData(6, 2)]
    [InlineData(5, 1)]
    public void Cast_AlignedStart_KeepsOffset(int start, int targetSize)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);
        var view = buffer.View.AsContiguous().SubView(start, 16);

        long offset = -1;
        var failures = RecordAssertions(() => offset = targetSize switch
        {
            8 => OffsetInBytes(view.Cast<long>()),
            4 => OffsetInBytes(view.Cast<int>()),
            2 => OffsetInBytes(view.Cast<short>()),
            _ => OffsetInBytes(view.Cast<byte>()),
        });

        Assert.Empty(failures);
        Assert.Equal(start, offset);
    }

    /// <summary>
    /// A cast of a view that starts at a byte offset that is not a multiple of the
    /// target element size trips an assertion, instead of silently moving the start
    /// of the view.
    /// </summary>
    [Theory]
    [InlineData(5, 8)]
    [InlineData(4, 8)]
    [InlineData(3, 4)]
    [InlineData(1, 2)]
    public void Cast_UnalignedStart_Asserts(int start, int targetSize)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);
        var view = buffer.View.AsContiguous().SubView(start, 16);

        var failures = RecordAssertions(() => _ = targetSize switch
        {
            8 => view.Cast<long>().Length,
            4 => view.Cast<int>().Length,
            _ => view.Cast<short>().Length,
        });

        Assert.Equal(
            "Cannot cast a view whose start in bytes is not a multiple of the size " +
                "of the target element type",
            Assert.Single(failures));
    }

    /// <summary>
    /// A cast of an empty view asserts nothing, whatever its start.
    /// </summary>
    [Theory]
    [InlineData(3, 4)]
    [InlineData(5, 8)]
    public void Cast_EmptyUnalignedView_AssertsNothing(int start, int targetSize)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);
        var view = buffer.View.AsContiguous().SubView(start, 0);

        long length = -1;
        var failures = RecordAssertions(() => length = targetSize switch
        {
            8 => view.Cast<long>().Length,
            _ => view.Cast<int>().Length,
        });

        Assert.Empty(failures);
        Assert.Equal(0, length);
    }

    /// <summary>
    /// A cast of an int view whose start is not a multiple of the size of long trips
    /// the assertion as well.
    /// </summary>
    [Fact]
    public void Cast_UnalignedElementView_Asserts()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<int>(16);
        var view = buffer.View.AsContiguous().SubView(1, 8);

        var failures = RecordAssertions(() => _ = view.Cast<long>().Length);

        Assert.Single(failures);
        Assert.Empty(RecordAssertions(() => _ = view.SubView(1).Cast<long>().Length));
    }
}

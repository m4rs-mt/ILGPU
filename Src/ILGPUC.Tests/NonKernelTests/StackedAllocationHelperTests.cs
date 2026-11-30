// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StackedAllocationHelperTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPUC.Tests.Framework;
using System;
using System.Numerics;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies that <see cref="StackedAllocationHelper"/> places each allocation at the
/// next aligned offset after the previous one, on the host.
/// </summary>
public sealed class StackedAllocationHelperTests
{
    private static long OffsetInBytes<T>(ArrayView<T> view) where T : unmanaged =>
        ((IContiguousArrayView)view).IndexInBytes;

    /// <summary>
    /// Allocations of different element types follow each other, each aligned to
    /// the size of its element type.
    /// </summary>
    [Fact]
    public void Allocate_PlacesViewsAfterEachOther()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(256);

        var helper = new StackedAllocationHelper(buffer.View);
        var ints = helper.Allocate<int>(2);
        Assert.Equal(8, helper.Allocated);
        var longs = helper.Allocate<long>(1);
        Assert.Equal(16, helper.Allocated);
        var shorts = helper.Allocate<short>(3);
        Assert.Equal(22, helper.Allocated);
        var last = helper.Allocate<int>(1);
        Assert.Equal(28, helper.Allocated);

        Assert.Equal(
            [0L, 8L, 16L, 24L],
            [
                OffsetInBytes(ints),
                OffsetInBytes(longs),
                OffsetInBytes(shorts),
                OffsetInBytes(last),
            ]);
        Assert.Equal(
            [2L, 1L, 3L, 1L],
            [ints.Length, longs.Length, shorts.Length, last.Length]);
    }

    /// <summary>
    /// Values written through the allocated views land in disjoint regions of the
    /// underlying buffer, and nothing is written past the allocated bytes.
    /// </summary>
    [Fact]
    public void Allocate_ViewsDoNotOverlap()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<byte>(256);
        buffer.View.MemSetToZero(stream);
        stream.Synchronize();

        var helper = new StackedAllocationHelper(buffer.View);
        var first = helper.Allocate<int>(2);
        var second = helper.Allocate<int>(2);
        var third = helper.Allocate<int>(2);
        first[0] = 1;
        first[1] = 2;
        second[0] = 3;
        second[1] = 4;
        third[0] = 5;
        third[1] = 6;

        Assert.Equal(24, helper.Allocated);
        var words = buffer.View.AsContiguous().Cast<int>();
        for (int i = 0; i < 6; ++i)
            Assert.Equal(i + 1, words[i]);
        for (int i = 6; i < words.IntLength; ++i)
            Assert.Equal(0, words[i]);
    }

    /// <summary>
    /// Allocations that fill the view exactly are accepted.
    /// </summary>
    [Fact]
    public void Allocate_FillsViewExactly()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);

        // Only the first 24 bytes are handed to the helper
        var helper = new StackedAllocationHelper(buffer.View.SubView(0, 24));
        var bytes = helper.Allocate<byte>(3);
        var longs = helper.Allocate<long>(2);

        Assert.Equal(24, helper.Allocated);
        Assert.Equal(0, OffsetInBytes(bytes));
        Assert.Equal(8, OffsetInBytes(longs));
        Assert.Equal(2, longs.Length);
    }

    /// <summary>
    /// A view that starts at an odd address places each allocation at the next
    /// address that is aligned to the size of its element type, instead of at the
    /// next offset relative to the start of the view.
    /// </summary>
    [Fact]
    public void Allocate_UnalignedViewStart_AlignsAddresses()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);

        var helper = new StackedAllocationHelper(buffer.View.SubView(3, 32));
        var bytes = helper.Allocate<byte>(1);
        var ints = helper.Allocate<int>(2);
        var longs = helper.Allocate<long>(1);
        var shorts = helper.Allocate<short>(1);

        Assert.Equal(
            [3L, 4L, 16L, 24L],
            [
                OffsetInBytes(bytes),
                OffsetInBytes(ints),
                OffsetInBytes(longs),
                OffsetInBytes(shorts),
            ]);
        Assert.Equal(
            [1L, 2L, 1L, 1L],
            [bytes.Length, ints.Length, longs.Length, shorts.Length]);
        Assert.Equal(23, helper.Allocated);
    }

    /// <summary>
    /// For every start of the view, the allocations are aligned to the size of their
    /// element types, lie in the view, do not overlap and keep the values stored
    /// through them.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    public void Allocate_AnyViewStart_AlignsAddresses(int start)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<byte>(64);
        buffer.View.MemSetToZero(stream);
        stream.Synchronize();

        var helper = new StackedAllocationHelper(buffer.View.SubView(start, 40));
        var bytes = helper.Allocate<byte>(1);
        var shorts = helper.Allocate<short>(1);
        var ints = helper.Allocate<int>(1);
        var longs = helper.Allocate<long>(2);
        bytes[0] = 0x11;
        shorts[0] = 0x2222;
        ints[0] = 0x33333333;
        longs[0] = 0x4444444444444444L;
        longs[1] = 0x5555555555555555L;

        (long Start, long Size, int Alignment)[] views =
        [
            (OffsetInBytes(bytes), 1, 1),
            (OffsetInBytes(shorts), 2, 2),
            (OffsetInBytes(ints), 4, 4),
            (OffsetInBytes(longs), 16, 8),
        ];
        for (int i = 0; i < views.Length; ++i)
        {
            Assert.Equal(0, views[i].Start % views[i].Alignment);
            Assert.InRange(views[i].Start, start, start + 40 - views[i].Size);
            if (i > 0)
                Assert.True(views[i - 1].Start + views[i - 1].Size <= views[i].Start);
        }
        Assert.Equal(views[^1].Start + 16 - start, helper.Allocated);

        Assert.Equal(0x11, bytes[0]);
        Assert.Equal(0x2222, shorts[0]);
        Assert.Equal(0x33333333, ints[0]);
        Assert.Equal(0x4444444444444444L, longs[0]);
        Assert.Equal(0x5555555555555555L, longs[1]);
    }

    /// <summary>
    /// A host view of a 12-byte structure can only start at a multiple of 12 bytes.
    /// An allocation whose address is aligned to 4 bytes, the alignment of the
    /// structure, but not to its size still trips the cast assertion on the host.
    /// </summary>
    [Fact]
    public void Allocate_UnalignedStructStart_Asserts()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);

        var helper = new StackedAllocationHelper(buffer.View.SubView(3, 32));
        using var recorder = AssertionRecorder.Start();
        try
        {
            helper.Allocate<Vector3>(1);
        }
        catch (Exception)
        {
            // The test host turns a failed assertion into an exception
        }

        Assert.Equal(
            "Cannot cast a view whose start in bytes is not a multiple of the size " +
                "of the target element type",
            Assert.Single(recorder.Failures));
    }

    /// <summary>
    /// A zero-length allocation returns an empty view and leaves the number of
    /// allocated bytes unchanged, also when the view is full.
    /// </summary>
    [Fact]
    public void Allocate_ZeroLengthReturnsEmptyView()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);

        var helper = new StackedAllocationHelper(buffer.View.SubView(0, 8));
        helper.Allocate<byte>(1);
        var middle = helper.Allocate<long>(0);
        Assert.Equal(0, middle.Length);
        Assert.Equal(1, helper.Allocated);

        helper.Allocate<byte>(7);
        var end = helper.Allocate<int>(0);
        Assert.Equal(0, end.Length);
        Assert.Equal(8, helper.Allocated);
    }
}

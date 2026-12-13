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
using System.Runtime.InteropServices;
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
    /// A negative length and a length whose size in bytes overflows return an empty
    /// view and leave the allocated bytes unchanged.
    /// </summary>
    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(0x4000_0000_0000_0001L)]
    [InlineData(long.MaxValue)]
    public void Allocate_NegativeOrOverflowingLength_ReturnsEmptyView(long length)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);

        var helper = new StackedAllocationHelper(buffer.View);
        helper.Allocate<byte>(3);
        var view = helper.Allocate<int>(length);

        Assert.Equal(0, view.Length);
        Assert.Equal(3, helper.Allocated);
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
    /// A host view of a 12-byte structure can only start at a multiple of 12 bytes in
    /// its buffer, so the allocation starts at the next such offset, and nothing
    /// asserts.
    /// </summary>
    [Fact]
    public void Allocate_UnalignedStructStart_StartsAtMultipleOfSize()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);

        var helper = new StackedAllocationHelper(buffer.View.SubView(3, 32));
        using var recorder = AssertionRecorder.Start();
        var vectors = helper.Allocate<Vector3>(1);
        vectors[0] = new Vector3(1, 2, 3);

        Assert.Empty(recorder.Failures);
        Assert.Equal(12, OffsetInBytes(vectors));
        Assert.Equal(1, vectors.Length);
        Assert.Equal(21, helper.Allocated);
        Assert.Equal(new Vector3(1, 2, 3), vectors[0]);
    }

    /// <summary>
    /// A 32-byte element, which is larger than the 16-byte alignment of CPU buffers.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Size = 32)]
    private struct Element32 { }

    /// <summary>
    /// A 64-byte element.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct Element64 { }

    /// <summary>
    /// Allocations of 16-, 32- and 64-byte elements start at multiples of their size
    /// in the buffer, also if the buffer starts at an address that is not a multiple
    /// of their size, and nothing asserts.
    /// </summary>
    [Fact]
    public void Allocate_Element16_StartsAtMultipleOfSizeInBuffer() =>
        VerifyLargeElements<Vector4>();

    /// <inheritdoc cref="Allocate_Element16_StartsAtMultipleOfSizeInBuffer"/>
    [Fact]
    public void Allocate_Element32_StartsAtMultipleOfSizeInBuffer() =>
        VerifyLargeElements<Element32>();

    /// <inheritdoc cref="Allocate_Element16_StartsAtMultipleOfSizeInBuffer"/>
    [Fact]
    public void Allocate_Element64_StartsAtMultipleOfSizeInBuffer() =>
        VerifyLargeElements<Element64>();

    /// <summary>
    /// Allocates one element of type <typeparamref name="T"/> at the start of a buffer
    /// whose address is 16 bytes past a multiple of 64 (so not a multiple of 32 or
    /// 64), and one behind a byte allocation in a view that starts at byte 1.
    /// </summary>
    private static void VerifyLargeElements<T>() where T : unmanaged
    {
        int size = Interop.SizeOf<T>();
        var memory = Marshal.AllocHGlobal(1024);
        try
        {
            // Wrap 512 bytes that start 16 bytes past a multiple of 64
            long address = ((memory.ToInt64() + 63) & ~63L) + 16;
            using var buffer = CPUMemoryBuffer.Create(new IntPtr(address), 512, 1);
            var view = new ArrayView<byte>(buffer, 0, 512);

            using var recorder = AssertionRecorder.Start();
            var first = new StackedAllocationHelper(view).Allocate<T>(1);
            var helper = new StackedAllocationHelper(view.SubView(1, 4 * size));
            var bytes = helper.Allocate<byte>(1);
            var second = helper.Allocate<T>(1);

            Assert.Empty(recorder.Failures);
            Assert.Equal(0, OffsetInBytes(first));
            Assert.Equal(1, OffsetInBytes(bytes));
            Assert.Equal(size, OffsetInBytes(second));
            Assert.Equal(1, second.Length);
            Assert.Equal(2 * size - 1, helper.Allocated);
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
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

    /// <summary>
    /// An allocation that does not fit behind the padding to its aligned start
    /// returns an empty view, does not assert and leaves the number of allocated
    /// bytes unchanged. A later allocation that fits is placed behind the previous
    /// one, and nothing is written outside the view.
    /// </summary>
    [Fact]
    public void Allocate_PaddedAllocationDoesNotFit_ReturnsEmptyView()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<byte>(64);
        buffer.View.MemSetToZero(stream);
        stream.Synchronize();

        // The long would start at byte 8 and end at byte 16, behind the view's end 13
        using var recorder = AssertionRecorder.Start();
        var helper = new StackedAllocationHelper(buffer.View.SubView(1, 12));
        var bytes = helper.Allocate<byte>(1);
        var longs = helper.Allocate<long>(1);
        Assert.Equal(0, longs.Length);
        Assert.Equal(1, helper.Allocated);
        var shorts = helper.Allocate<short>(1);
        for (int i = 0; i < longs.Length; ++i)
            longs[i] = -1L;
        bytes[0] = 0x11;
        shorts[0] = 0x2222;

        Assert.Empty(recorder.Failures);
        Assert.Equal(2, OffsetInBytes(shorts));
        Assert.Equal(1, shorts.Length);
        Assert.Equal(3, helper.Allocated);
        var data = buffer.GetAsArray1D();
        for (int i = 0; i < data.Length; ++i)
            Assert.Equal(i switch { 1 => 0x11, 2 or 3 => 0x22, _ => 0 }, data[i]);
    }

    /// <summary>
    /// An allocation that is larger than the remaining bytes returns an empty view,
    /// and every later allocation is checked the same way.
    /// </summary>
    [Fact]
    public void Allocate_AllocationLargerThanView_ReturnsEmptyView()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);

        using var recorder = AssertionRecorder.Start();
        var helper = new StackedAllocationHelper(buffer.View.SubView(0, 8));
        var tooLarge = helper.Allocate<int>(3);
        var ints = helper.Allocate<int>(1);
        var longs = helper.Allocate<long>(1);
        var last = helper.Allocate<int>(1);
        var full = helper.Allocate<byte>(1);

        Assert.Empty(recorder.Failures);
        Assert.Equal(
            [0L, 1L, 0L, 1L, 0L],
            [tooLarge.Length, ints.Length, longs.Length, last.Length, full.Length]);
        Assert.Equal(4, OffsetInBytes(last));
        Assert.Equal(8, helper.Allocated);
    }

    /// <summary>
    /// A 12-byte structure behind byte 3 starts at byte 12, so it needs 21 bytes of
    /// the view: a view of 20 bytes returns an empty view.
    /// </summary>
    [Fact]
    public void Allocate_PaddedStructDoesNotFit_ReturnsEmptyView()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);

        using var recorder = AssertionRecorder.Start();
        var helper = new StackedAllocationHelper(buffer.View.SubView(3, 20));
        var vectors = helper.Allocate<Vector3>(1);

        Assert.Empty(recorder.Failures);
        Assert.Equal(0, vectors.Length);
        Assert.Equal(0, helper.Allocated);
    }
}

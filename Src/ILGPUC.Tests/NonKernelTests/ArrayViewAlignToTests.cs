// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayViewAlignToTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies <see cref="ArrayViewExtensions.AlignTo{T}(ArrayView{T}, int)"/> on the
/// host and the temporary allocations of <see cref="AllocationManager"/> that rely on
/// it.
/// </summary>
public sealed class ArrayViewAlignToTests
{
    private static long OffsetInBytes<T>(ArrayView<T> view) where T : unmanaged =>
        ((IContiguousArrayView)view).IndexInBytes;

    /// <summary>
    /// The prefix starts at the start of the view and the main view at the first
    /// aligned element of the view, also for views that do not start at the start
    /// of their buffer. The buffer itself is at least 16-byte aligned.
    /// </summary>
    [Theory]
    [InlineData(3, 16, 4, 1, 4, 15)]
    [InlineData(5, 32, 16, 11, 16, 21)]
    [InlineData(8, 8, 8, 0, 8, 8)]
    [InlineData(1, 2, 16, 2, 3, 0)]
    [InlineData(0, 16, 16, 0, 0, 16)]
    public void AlignTo_ByteView_SplitsAtAlignedAddress(
        int start,
        int length,
        int alignment,
        int prefixLength,
        int mainOffset,
        int mainLength)
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<byte>(64);
        var view = buffer.View.AsContiguous().SubView(start, length);

        var (prefix, main) = view.AlignTo(alignment);

        Assert.Equal(start, OffsetInBytes(prefix));
        Assert.Equal(prefixLength, prefix.Length);
        Assert.Equal(mainOffset, OffsetInBytes(main));
        Assert.Equal(mainLength, main.Length);
    }

    /// <summary>
    /// The views of a split int view count elements, not bytes.
    /// </summary>
    [Fact]
    public void AlignTo_IntView_SplitsAtAlignedElement()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var buffer = accelerator.DefaultStream.Allocate1D<int>(16);
        var view = buffer.View.AsContiguous().SubView(1, 6);

        var (prefix, main) = view.AlignTo(16);

        Assert.Equal(4, OffsetInBytes(prefix));
        Assert.Equal(3, prefix.Length);
        Assert.Equal(16, OffsetInBytes(main));
        Assert.Equal(3, main.Length);
    }

    /// <summary>
    /// Temporary allocations of an allocation manager occupy disjoint parts of its
    /// buffer, start at addresses aligned to their element size and keep the values
    /// stored through them.
    /// </summary>
    [Fact]
    public void AllocationManager_Allocations_DoNotOverlap()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var builder = accelerator.DefaultStream.CreateAllocationBuilder();
        builder.AddBuffer<byte>(3);
        builder.AddBuffer<long>(2);
        builder.AddBuffer<int>(4);
        builder.AddBuffer<int>(4);
        using var manager = builder.ToManager();

        using var bytes = manager.Allocate<byte>(3)!.Value;
        using var longs = manager.Allocate<long>(2)!.Value;
        using var ints = manager.Allocate<int>(4)!.Value;
        using var moreInts = manager.Allocate<int>(4)!.Value;

        (long Start, long End)[] ranges =
        [
            (OffsetInBytes(bytes.View), OffsetInBytes(bytes.View) + 3),
            (OffsetInBytes(ints.View), OffsetInBytes(ints.View) + 4 * 4),
            (OffsetInBytes(longs.View), OffsetInBytes(longs.View) + 2 * 8),
            (OffsetInBytes(moreInts.View), OffsetInBytes(moreInts.View) + 4 * 4),
        ];
        for (int i = 0; i < ranges.Length; ++i)
        {
            for (int j = i + 1; j < ranges.Length; ++j)
            {
                Assert.True(
                    ranges[i].End <= ranges[j].Start || ranges[j].End <= ranges[i].Start,
                    $"Allocations {i} [{ranges[i].Start}, {ranges[i].End}) and " +
                        $"{j} [{ranges[j].Start}, {ranges[j].End}) overlap");
            }
        }
        Assert.Equal(0, OffsetInBytes(ints.View) % 4);
        Assert.Equal(0, OffsetInBytes(longs.View) % 8);
        Assert.Equal(0, OffsetInBytes(moreInts.View) % 4);

        for (int i = 0; i < 3; ++i)
            bytes.View[i] = (byte)(0xA0 + i);
        for (int i = 0; i < 4; ++i)
        {
            ints.View[i] = 100 + i;
            moreInts.View[i] = 200 + i;
        }
        for (int i = 0; i < 2; ++i)
            longs.View[i] = 0x1000_0000_0000L + i;

        for (int i = 0; i < 3; ++i)
            Assert.Equal((byte)(0xA0 + i), bytes.View[i]);
        for (int i = 0; i < 4; ++i)
        {
            Assert.Equal(100 + i, ints.View[i]);
            Assert.Equal(200 + i, moreInts.View[i]);
        }
        for (int i = 0; i < 2; ++i)
            Assert.Equal(0x1000_0000_0000L + i, longs.View[i]);
    }
}

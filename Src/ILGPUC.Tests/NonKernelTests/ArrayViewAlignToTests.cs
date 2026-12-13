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
using System.Collections.Generic;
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
    /// A 32-byte element, which is larger than the 16-byte alignment of CPU buffers.
    /// </summary>
    private struct Element32
    {
        public double A, B, C, D;
    }

    /// <summary>
    /// A 64-byte element.
    /// </summary>
    private struct Element64
    {
        public Element32 Low, High;
    }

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

    /// <summary>
    /// A temporary allocation exposes exactly the requested number of elements,
    /// whether or not skipping bytes up to a multiple of the element size was
    /// necessary.
    /// </summary>
    [Fact]
    public void AllocationManager_Allocations_HaveRequestedLength()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var builder = accelerator.DefaultStream.CreateAllocationBuilder();
        builder.AddBuffer<byte>(3);
        builder.AddBuffer<long>(2);
        builder.AddBuffer<int>(5);
        using var manager = builder.ToManager();

        // The first allocation starts at offset 0 and needs no padding, the later
        // ones start behind it
        using var ints = manager.Allocate<int>(5)!.Value;
        using var bytes = manager.Allocate<byte>(3)!.Value;
        using var longs = manager.Allocate<long>(2)!.Value;

        Assert.Equal(5, ints.View.Length);
        Assert.Equal(3, bytes.View.Length);
        Assert.Equal(2, longs.View.Length);
    }

    /// <summary>
    /// A temporary allocation of an element type that is larger than the alignment of
    /// the address of the pool buffer starts at a multiple of its element size in the
    /// buffer, behind the allocation in front of it. The tests are skipped if none of
    /// the pools starts at such an address.
    /// </summary>
    [SkippableFact]
    public void AllocationManager_Element32_DoesNotOverlapPreviousAllocation() =>
        VerifyAllocationAfterLong<Element32>(new() { A = 1, B = 2, C = 3, D = 4 });

    /// <inheritdoc cref="AllocationManager_Element32_DoesNotOverlapPreviousAllocation"/>
    [SkippableFact]
    public void AllocationManager_Element64_DoesNotOverlapPreviousAllocation() =>
        VerifyAllocationAfterLong<Element64>(new()
        {
            Low = new() { A = 1, B = 2, C = 3, D = 4 },
            High = new() { A = 5, B = 6, C = 7, D = 8 },
        });

    /// <summary>
    /// Allocates a long and then one element of type <typeparamref name="T"/> from a
    /// pool buffer whose address is not a multiple of the size of
    /// <typeparamref name="T"/>, and verifies that the two allocations are disjoint
    /// and keep the values stored through them.
    /// </summary>
    private static void VerifyAllocationAfterLong<T>(T value) where T : unmanaged
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        int elementSize = Interop.SizeOf<T>();

        // CPU buffers are aligned to 16 bytes, so pools are created until one does
        // not start at a multiple of the element size
        var managers = new List<AllocationManager>();
        try
        {
            AllocationManager? manager = null;
            for (int i = 0; i < 256 && manager is null; ++i)
            {
                var builder = accelerator.DefaultStream.CreateAllocationBuilder();
                builder.AddBuffer<long>(1);
                builder.AddBuffer<T>(1);
                var candidate = builder.ToManager();
                managers.Add(candidate);

                using var probe = candidate.Allocate<byte>(1)!.Value;
                long address = ((IArrayView)probe.View).Buffer.NativePtr.ToInt64();
                if (address % elementSize != 0)
                    manager = candidate;
            }
            Skip.If(
                manager is null,
                $"No pool buffer starts at an address that is not a multiple of " +
                    $"{elementSize}");

            using var longs = manager!.Allocate<long>(1)!.Value;
            using var elements = manager.Allocate<T>(1)!.Value;

            Assert.Equal(0, OffsetInBytes(longs.View));
            Assert.True(
                OffsetInBytes(elements.View) >= sizeof(long),
                $"The {elementSize}-byte allocation at byte " +
                    $"{OffsetInBytes(elements.View)} overlaps the long at byte 0");
            Assert.Equal(0, OffsetInBytes(elements.View) % elementSize);

            longs.View[0] = 0x1234_5678_9ABC_DEF0L;
            elements.View[0] = value;
            Assert.Equal(0x1234_5678_9ABC_DEF0L, longs.View[0]);
            Assert.Equal(value, elements.View[0]);
        }
        finally
        {
            foreach (var manager in managers)
                manager.Dispose();
        }
    }
}

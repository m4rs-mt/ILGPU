// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalLargeCopyTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Runtime.InteropServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies that Metal copies and memsets of 4 GiB or more cover the whole view
/// instead of the length modulo 2^32.
/// </summary>
public sealed unsafe class MetalLargeCopyTests
{
    /// <summary>
    /// One page more than 4 GiB: a 32-bit length wraps around to the page.
    /// </summary>
    private static readonly long Length = (1L << 32) + TailLength;

    /// <summary>
    /// The bytes at the end of the views that the tests check.
    /// </summary>
    private const int TailLength = 4096;

    /// <summary>
    /// Creates the accelerator and skips the test if the device cannot hold the
    /// given number of buffers of <see cref="Length"/> bytes at once (the working set
    /// is shared with the host on unified memory devices) or if it has no buffers of
    /// 4 GiB at all.
    /// </summary>
    private static Accelerator CreateAccelerator(Context context, int numBuffers)
    {
        var accelerator = context.GetMetalDevice(0).CreateAccelerator(context);
        if (accelerator.MaxBufferSize < Length)
        {
            accelerator.Dispose();
            Skip.If(true, "The Metal device has no buffers of 4 GiB yet");
        }
        if (accelerator.Device.MemorySize < numBuffers * Length)
        {
            accelerator.Dispose();
            Skip.If(true, "The Metal device has no memory for the buffers yet");
        }
        return accelerator;
    }

    /// <summary>
    /// Skips the test if the host memory cannot hold a block of
    /// <see cref="Length"/> bytes next to the Metal buffer.
    /// </summary>
    private static void SkipIfHostMemoryIsTooSmall() =>
        Skip.If(
            GC.GetGCMemoryInfo().TotalAvailableMemoryBytes < 2 * Length,
            "The host has no memory for the copy block yet");

    private static void SkipIfUnavailable() =>
        Skip.IfNot(
            Availability.IsRuntimeAvailable(BackendType.Metal),
            "No Metal device is available yet");

    private static ArrayView<byte> Tail(ArrayView<byte> view) =>
        view.SubView(Length - TailLength, TailLength);

    private static void Fill(ArrayView<byte> view, AcceleratorStream stream, byte value)
    {
        var data = new byte[TailLength];
        data.AsSpan().Fill(value);
        Tail(view).CopyFromCPU(stream, ref data[0], TailLength);
    }

    private static void AssertTail(
        ArrayView<byte> view,
        AcceleratorStream stream,
        byte expected)
    {
        var data = new byte[TailLength];
        Tail(view).CopyToCPU(stream, ref data[0], TailLength);
        Assert.Equal(TailLength, data.AsSpan().Count(expected));
    }

    [SkippableFact]
    public void Metal_MemSet_CoversMoreThan4GiB()
    {
        SkipIfUnavailable();
        using var context = Context.Create(builder => builder.Metal());
        using var accelerator = CreateAccelerator(context, 1);
        var stream = accelerator.DefaultStream;

        using var buffer = stream.Allocate1D<byte>(Length);
        ArrayView<byte> view = buffer.View;
        Fill(view, stream, 0);
        view.MemSet(stream, 0x5A);
        stream.Synchronize();
        AssertTail(view, stream, 0x5A);
    }

    /// <summary>
    /// A memset of a sub view that starts one page into the buffer covers the sub
    /// view up to its end, and leaves the first page of the buffer alone.
    /// </summary>
    [SkippableFact]
    public void Metal_MemSetOfSubView_CoversMoreThan4GiB()
    {
        SkipIfUnavailable();
        using var context = Context.Create(builder => builder.Metal());
        using var accelerator = CreateAccelerator(context, 1);
        var stream = accelerator.DefaultStream;

        using var buffer = stream.Allocate1D<byte>(Length);
        ArrayView<byte> view = buffer.View;
        var head = view.SubView(0, TailLength);
        var data = new byte[TailLength];
        data.AsSpan().Fill(0x11);
        head.CopyFromCPU(stream, ref data[0], TailLength);
        Fill(view, stream, 0);
        view.SubView(TailLength, Length - TailLength).MemSet(stream, 0x5A);
        stream.Synchronize();
        AssertTail(view, stream, 0x5A);
        head.CopyToCPU(stream, ref data[0], TailLength);
        Assert.Equal(TailLength, data.AsSpan().Count((byte)0x11));
    }

    [SkippableFact]
    public void Metal_CopyToMetal_CoversMoreThan4GiB()
    {
        SkipIfUnavailable();
        using var context = Context.Create(builder => builder.Metal());
        using var accelerator = CreateAccelerator(context, 2);
        var stream = accelerator.DefaultStream;

        using var source = stream.Allocate1D<byte>(Length);
        using var target = stream.Allocate1D<byte>(Length);
        ArrayView<byte> sourceView = source.View;
        ArrayView<byte> targetView = target.View;
        Fill(sourceView, stream, 0xC3);
        Fill(targetView, stream, 0);
        sourceView.CopyTo(stream, targetView);
        stream.Synchronize();
        AssertTail(targetView, stream, 0xC3);
    }

    [SkippableFact]
    public void Metal_CopyToAndFromCPU_CoverMoreThan4GiB()
    {
        SkipIfUnavailable();
        SkipIfHostMemoryIsTooSmall();
        using var context = Context.Create(builder => builder.Metal());
        using var accelerator = CreateAccelerator(context, 1);
        var stream = accelerator.DefaultStream;

        using var buffer = stream.Allocate1D<byte>(Length);
        ArrayView<byte> view = buffer.View;
        byte* host = (byte*)NativeMemory.Alloc((nuint)Length);
        try
        {
            var hostTail = new Span<byte>(host + Length - TailLength, TailLength);

            // CPU to Metal (CopyFrom of the Metal buffer)
            hostTail.Fill(0x3C);
            Fill(view, stream, 0);
            view.CopyFromCPU(stream, ref host[0], Length);
            AssertTail(view, stream, 0x3C);

            // Metal to CPU (CopyTo of the Metal buffer)
            hostTail.Clear();
            Fill(view, stream, 0xA5);
            view.CopyToCPU(stream, ref host[0], Length);
            Assert.Equal(TailLength, hostTail.Count((byte)0xA5));
        }
        finally
        {
            NativeMemory.Free(host);
        }
    }
}

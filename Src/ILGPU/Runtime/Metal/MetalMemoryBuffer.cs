// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalMemoryBuffer.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime.CPU;
using System;

namespace ILGPU.Runtime.Metal;

/// <summary>
/// Represents a Metal GPU memory buffer backed by an MTLBuffer with shared
/// storage mode (unified memory on Apple Silicon).
/// </summary>
public sealed class MetalMemoryBuffer : MemoryBuffer
{
    /// <summary>
    /// Returns the native MTLBuffer handle.
    /// </summary>
    internal IntPtr MetalBuffer { get; private set; }

    /// <summary>
    /// Returns the GPU address of the buffer, or the CPU address of its contents
    /// on versions of macOS without <c>MTLBuffer.gpuAddress</c>.
    /// </summary>
    internal override long DeviceAddress { get; }

    /// <summary>
    /// The page size of Apple silicon, up to which the CPU address of the
    /// contents of a buffer is aligned like its GPU address.
    /// </summary>
    private const int PageSize = 16 * 1024;

    /// <summary>
    /// Returns <see cref="int.MaxValue"/> if <see cref="DeviceAddress"/> is the
    /// GPU address, and the page size if it is the CPU address of the contents
    /// (macOS before version 13), which only agrees with the GPU address up to
    /// the page size.
    /// </summary>
    internal override int MaxDeviceAlignmentInBytes { get; } = int.MaxValue;

    /// <summary>
    /// Creates a new Metal memory buffer.
    /// </summary>
    /// <param name="accelerator">The parent Metal accelerator.</param>
    /// <param name="length">Number of elements.</param>
    /// <param name="elementSize">Size of each element in bytes.</param>
    internal MetalMemoryBuffer(
        MetalAccelerator accelerator,
        long length,
        int elementSize)
        : base(accelerator, length, elementSize)
    {
        if (LengthInBytes == 0)
        {
            MetalBuffer = IntPtr.Zero;
            NativePtr = IntPtr.Zero;
        }
        else
        {
            // Releases the objects Metal autoreleases while allocating the buffer
            using var autoreleasePool = MetalAutoreleasePool.Push();
            MetalBuffer = MetalAPI.NewBuffer(
                accelerator.DeviceHandle,
                (ulong)LengthInBytes,
                MetalResourceOptions.StorageModeShared);

            MetalException.ThrowIfNull(
                MetalBuffer,
                IntPtr.Zero,
                MetalError.BufferAllocationFailed,
                $"Failed to allocate Metal buffer of {LengthInBytes} bytes");

            // For shared storage mode, contents returns a CPU-accessible pointer
            // that is also accessible by the GPU (unified memory).
            NativePtr = MetalAPI.GetBufferContents(MetalBuffer);

            // Kernels see the GPU address, which differs from the CPU address
            // of the contents above the page size (16 KiB on Apple silicon).
            // Without gpuAddress (before macOS 13), fall back to the latter.
            if (MetalAPI.TryGetBufferGPUAddress(MetalBuffer, out ulong gpuAddress))
            {
                DeviceAddress = (long)gpuAddress;
            }
            else
            {
                DeviceAddress = NativePtr.ToInt64();
                MaxDeviceAlignmentInBytes = PageSize;
            }
        }
    }

    /// <summary>
    /// Resolves an <see cref="IArrayView"/> to its underlying MTLBuffer handle
    /// and byte offset. Used by generated Metal launcher code to convert
    /// ArrayView parameters into the (buffer, offset) pair required by
    /// <c>[encoder setBuffer:offset:atIndex:]</c>.
    /// </summary>
    /// <param name="view">The array view whose underlying buffer to resolve.</param>
    /// <param name="effectivePtr">
    /// The effective address of the view (from ViewImplementation.Ptr),
    /// used to compute the byte offset within the buffer.
    /// </param>
    /// <param name="mtlBuffer">The MTLBuffer handle that backs the view.</param>
    /// <param name="byteOffset">Byte offset from the start of the buffer.</param>
    public static void ResolveView(
        IArrayView view,
        IntPtr effectivePtr,
        out IntPtr mtlBuffer,
        out ulong byteOffset)
    {
        var metalBuf = (MetalMemoryBuffer)view.Buffer;
        mtlBuffer = metalBuf.MetalBuffer;
        byteOffset = (ulong)((nint)effectivePtr - (nint)metalBuf.NativePtr);
    }

    /// <inheritdoc/>
    protected internal override void MemSet(
        AcceleratorStream stream,
        byte value,
        in ArrayView<byte> targetView)
    {
        if (targetView.Length == 0)
            return;

        // Synchronize to ensure no in-flight GPU work on this buffer.
        stream.Synchronize();

        // The CPU helper sets views of 4 GiB or more in chunks
        CPUMemoryBuffer.CPUMemSet(
            targetView.LoadEffectiveAddressAsPtr(),
            value,
            0L,
            targetView.Length);
    }

    /// <inheritdoc/>
    protected internal override void CopyTo(
        AcceleratorStream stream,
        in ArrayView<byte> sourceView,
        in ArrayView<byte> targetView)
    {
        if (sourceView.Length == 0)
            return;

        // Synchronize to ensure GPU is done with the source buffer.
        stream.Synchronize();

        // Copy with a 64-bit length: views of 4 GiB or more are not truncated
        CPUMemoryBuffer.CPUCopyToCPU(
            ref sourceView.LoadEffectiveAddress(),
            ref targetView.LoadEffectiveAddress(),
            sourceView.Length,
            targetView.Length);
    }

    /// <inheritdoc/>
    protected internal override void CopyFrom(
        AcceleratorStream stream,
        in ArrayView<byte> sourceView,
        in ArrayView<byte> targetView)
    {
        if (sourceView.Length == 0)
            return;

        // Synchronize to ensure GPU is done with the target buffer.
        stream.Synchronize();

        // Copy with a 64-bit length: views of 4 GiB or more are not truncated
        CPUMemoryBuffer.CPUCopyToCPU(
            ref sourceView.LoadEffectiveAddress(),
            ref targetView.LoadEffectiveAddress(),
            sourceView.Length,
            targetView.Length);
    }

    /// <inheritdoc/>
    protected override void DisposeAcceleratorObject(bool disposing)
    {
        if (MetalBuffer != IntPtr.Zero)
        {
            // Releases the objects Metal autoreleases while freeing large buffers
            using var autoreleasePool = MetalAutoreleasePool.Push();
            MetalAPI.Release(MetalBuffer);
            MetalBuffer = IntPtr.Zero;
            NativePtr = IntPtr.Zero;
        }
    }
}

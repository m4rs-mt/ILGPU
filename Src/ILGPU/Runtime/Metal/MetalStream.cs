// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalStream.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Diagnostics.CodeAnalysis;

namespace ILGPU.Runtime.Metal;

/// <summary>
/// Represents a Metal command queue stream for compute dispatch.
/// Each stream owns a command queue. Command buffers are created transiently
/// per operation and tracked for synchronization.
/// </summary>
[SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "Matches base class AcceleratorStream naming convention.")]
public sealed class MetalStream : AcceleratorStream
{
    /// <summary>
    /// Whether this stream is responsible for releasing the command queue.
    /// </summary>
    private readonly bool _responsibleForHandle;

    /// <summary>
    /// Tracks the committed command buffers for synchronization until they are
    /// known to have completed without an error.
    /// </summary>
    private readonly MetalCommandBufferTracker _commandBuffers =
        new(MetalNativeCommandBufferApi.Instance);

    /// <summary>
    /// Creates a new Metal stream from an existing command queue.
    /// </summary>
    /// <param name="accelerator">The parent accelerator.</param>
    /// <param name="commandQueue">The command queue handle.</param>
    /// <param name="responsible">
    /// Whether this stream owns the command queue handle.
    /// </param>
    internal MetalStream(
        Accelerator accelerator,
        IntPtr commandQueue,
        bool responsible)
        : base(accelerator, AcceleratorStreamFlags.None)
    {
        CommandQueue = commandQueue;
        _responsibleForHandle = responsible;
    }

    /// <summary>
    /// Creates a new Metal stream by creating a new command queue.
    /// </summary>
    /// <param name="accelerator">The parent Metal accelerator.</param>
    /// <param name="flags">Stream creation flags.</param>
    internal MetalStream(
        MetalAccelerator accelerator,
        AcceleratorStreamFlags flags)
        : base(accelerator, flags)
    {
        // Releases the objects Metal autoreleases while creating the command queue
        using var autoreleasePool = MetalAutoreleasePool.Push();
        CommandQueue = MetalAPI.NewCommandQueue(
            accelerator.DeviceHandle,
            accelerator.LogState);
        MetalException.ThrowIfNull(
            CommandQueue,
            IntPtr.Zero,
            MetalError.CommandQueueCreationFailed,
            "Failed to create Metal command queue for stream");
        _responsibleForHandle = true;
    }

    /// <summary>
    /// Returns the Metal command queue handle.
    /// </summary>
    internal IntPtr CommandQueue { get; private set; }

    /// <summary>
    /// Creates a new command buffer from this stream's command queue.
    /// </summary>
    /// <returns>
    /// Handle to the new command buffer. The command buffer and its encoders are
    /// autoreleased: create, encode and commit it in a
    /// <see cref="MetalAutoreleasePool"/>, as kernel launches do, so that they are
    /// released once they have completed instead of when the thread exits.
    /// </returns>
    public IntPtr CreateCommandBuffer() =>
        MetalAPI.NewCommandBuffer(CommandQueue);

    /// <summary>
    /// Commits a command buffer for execution and tracks it for synchronization.
    /// </summary>
    /// <param name="commandBuffer">The command buffer to commit.</param>
    public void CommitCommandBuffer(IntPtr commandBuffer)
    {
        // Retain and track the command buffer before committing it
        _commandBuffers.Track(commandBuffer);

        MetalAPI.Commit(commandBuffer);
    }

    /// <summary>
    /// Commits a command buffer and waits for it to complete (synchronous).
    /// </summary>
    /// <param name="commandBuffer">The command buffer to commit and wait on.</param>
    internal void CommitAndWait(IntPtr commandBuffer)
    {
        MetalAPI.Commit(commandBuffer);
        MetalAPI.WaitUntilCompleted(commandBuffer);

        string? error = _commandBuffers.WaitForAll();
        ThrowIfFailed(error ?? _commandBuffers.GetError(commandBuffer));
    }

    /// <inheritdoc/>
    /// <exception cref="MetalException">
    /// A command buffer committed since the last synchronization failed.
    /// </exception>
    public override void Synchronize() => ThrowIfFailed(_commandBuffers.WaitForAll());

    /// <summary>
    /// Throws a <see cref="MetalException"/> for a failed command buffer.
    /// </summary>
    /// <param name="error">The error message, or null if nothing failed.</param>
    private static void ThrowIfFailed(string? error)
    {
        if (error is not null)
            throw new MetalException(MetalError.CommandBufferFailed, error);
    }

    /// <inheritdoc/>
    protected override ProfilingMarker AddProfilingMarkerInternal() =>
        new MetalProfilingMarker(Accelerator!);

    /// <inheritdoc/>
    protected override void DisposeAcceleratorObject(bool disposing)
    {
        // Failed command buffers are reported by Synchronize, not when disposing
        _commandBuffers.WaitForAll();

        if (_responsibleForHandle && CommandQueue != IntPtr.Zero)
        {
            MetalAPI.Release(CommandQueue);
            CommandQueue = IntPtr.Zero;
        }
    }
}

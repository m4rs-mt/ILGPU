// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalCommandBufferTracker.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Globalization;

namespace ILGPU.Runtime.Metal;

/// <summary>
/// The native operations on command buffers that the
/// <see cref="MetalCommandBufferTracker"/> needs.
/// </summary>
internal interface IMetalCommandBufferApi
{
    /// <summary>
    /// Returns the status of a command buffer (MTLCommandBufferStatus).
    /// </summary>
    ulong GetStatus(IntPtr commandBuffer);

    /// <summary>
    /// Returns the code of the error of a failed command buffer.
    /// </summary>
    long GetErrorCode(IntPtr commandBuffer);

    /// <summary>
    /// Returns the description of the error of a failed command buffer.
    /// </summary>
    string? GetErrorDescription(IntPtr commandBuffer);

    /// <summary>
    /// Blocks until the command buffer completed.
    /// </summary>
    void WaitUntilCompleted(IntPtr commandBuffer);

    /// <summary>
    /// Retains the command buffer.
    /// </summary>
    void Retain(IntPtr commandBuffer);

    /// <summary>
    /// Releases the command buffer.
    /// </summary>
    void Release(IntPtr commandBuffer);
}

/// <summary>
/// Tracks the committed command buffers of a stream until they are known to have
/// completed without an error.
/// </summary>
internal sealed class MetalCommandBufferTracker
{
    /// <summary>
    /// MTLCommandBufferStatusCompleted.
    /// </summary>
    internal const ulong StatusCompleted = 4;

    /// <summary>
    /// MTLCommandBufferStatusError.
    /// </summary>
    internal const ulong StatusError = 5;

    private readonly IMetalCommandBufferApi _api;

    /// <summary>
    /// The tracked command buffers in commit order.
    /// </summary>
    private readonly List<IntPtr> _commandBuffers = [];

    /// <summary>
    /// Lock for all operations.
    /// </summary>
    private readonly object _syncLock = new();

    /// <summary>
    /// Creates a new tracker.
    /// </summary>
    /// <param name="api">The native command buffer operations.</param>
    public MetalCommandBufferTracker(IMetalCommandBufferApi api)
    {
        _api = api;
    }

    /// <summary>
    /// Returns the number of tracked command buffers.
    /// </summary>
    public int Count
    {
        get
        {
            lock (_syncLock)
                return _commandBuffers.Count;
        }
    }

    /// <summary>
    /// Retains a command buffer that is about to be committed and tracks it. The
    /// tracked command buffers are scanned in commit order, and every one that
    /// completed successfully is released, also behind a failed one, so that a
    /// failed command buffer does not keep the later completed ones alive. Failed
    /// command buffers stay tracked until <see cref="WaitForAll"/> reports them. The
    /// scan stops at the first command buffer that neither completed nor failed:
    /// the queue completes command buffers in commit order, so no later one has
    /// completed, and a stream with many command buffers in flight asks for the
    /// status of only the command buffers up to the first pending one and of the
    /// retained failed ones.
    /// </summary>
    /// <param name="commandBuffer">The command buffer to track.</param>
    public void Track(IntPtr commandBuffer)
    {
        lock (_syncLock)
        {
            int kept = 0;
            int scanned = 0;
            for (; scanned < _commandBuffers.Count; ++scanned)
            {
                var tracked = _commandBuffers[scanned];
                var status = _api.GetStatus(tracked);
                if (status == StatusCompleted)
                    _api.Release(tracked);
                else if (status == StatusError)
                    _commandBuffers[kept++] = tracked;
                else
                    break;
            }

            // Move the unscanned command buffers behind the failed ones
            int pending = _commandBuffers.Count - scanned;
            for (int i = 0; i < pending; ++i)
                _commandBuffers[kept + i] = _commandBuffers[scanned + i];
            _commandBuffers.RemoveRange(kept + pending, scanned - kept);

            _api.Retain(commandBuffer);
            _commandBuffers.Add(commandBuffer);
        }
    }

    /// <summary>
    /// Waits for all tracked command buffers to complete and releases them.
    /// </summary>
    /// <returns>
    /// The error of the first command buffer that failed, or null.
    /// </returns>
    public string? WaitForAll()
    {
        lock (_syncLock)
        {
            string? error = null;
            foreach (var commandBuffer in _commandBuffers)
            {
                _api.WaitUntilCompleted(commandBuffer);
                error ??= GetError(commandBuffer);
                _api.Release(commandBuffer);
            }
            _commandBuffers.Clear();
            return error;
        }
    }

    /// <summary>
    /// Returns the error of a completed command buffer that failed.
    /// </summary>
    /// <param name="commandBuffer">The completed command buffer.</param>
    /// <returns>The error message, or null if the command buffer succeeded.</returns>
    public string? GetError(IntPtr commandBuffer)
    {
        if (_api.GetStatus(commandBuffer) != StatusError)
            return null;
        var code = _api.GetErrorCode(commandBuffer).ToString(
            CultureInfo.InvariantCulture);
        var description = _api.GetErrorDescription(commandBuffer) ?? "unknown error";
        return $"Metal command buffer failed (error {code}): {description}";
    }
}

/// <summary>
/// The command buffer operations of the Metal API.
/// </summary>
internal sealed class MetalNativeCommandBufferApi : IMetalCommandBufferApi
{
    /// <summary>
    /// The shared instance.
    /// </summary>
    public static readonly MetalNativeCommandBufferApi Instance = new();

    private MetalNativeCommandBufferApi() { }

    /// <inheritdoc/>
    public ulong GetStatus(IntPtr commandBuffer) =>
        MetalAPI.GetCommandBufferStatus(commandBuffer);

    /// <inheritdoc/>
    public long GetErrorCode(IntPtr commandBuffer)
    {
        // Releases the autoreleased error
        using var autoreleasePool = MetalAutoreleasePool.Push();
        return MetalAPI.GetNSErrorCode(MetalAPI.GetCommandBufferError(commandBuffer));
    }

    /// <inheritdoc/>
    public string? GetErrorDescription(IntPtr commandBuffer)
    {
        // Releases the autoreleased error and its description
        using var autoreleasePool = MetalAutoreleasePool.Push();
        return MetalAPI.GetNSErrorDescription(
            MetalAPI.GetCommandBufferError(commandBuffer));
    }

    /// <inheritdoc/>
    public void WaitUntilCompleted(IntPtr commandBuffer) =>
        MetalAPI.WaitUntilCompleted(commandBuffer);

    /// <inheritdoc/>
    public void Retain(IntPtr commandBuffer) => MetalAPI.Retain(commandBuffer);

    /// <inheritdoc/>
    public void Release(IntPtr commandBuffer) => MetalAPI.Release(commandBuffer);
}

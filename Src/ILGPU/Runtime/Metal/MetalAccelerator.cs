// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalAccelerator.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.Threading;

namespace ILGPU.Runtime.Metal;

/// <summary>
/// Represents a Metal compute accelerator backed by an MTLDevice.
/// </summary>
public sealed class MetalAccelerator : Accelerator
{
    /// <summary>
    /// The default command queue handle.
    /// </summary>
    private IntPtr _commandQueue;

    /// <summary>
    /// The log state that writes the device output of all command queues.
    /// </summary>
    private IntPtr _logState;

    /// <summary>
    /// Set to 1 once a warning about missing device output has been traced.
    /// </summary>
    private static int s_deviceOutputWarned;

    /// <summary>
    /// Creates a new Metal accelerator from a device descriptor.
    /// </summary>
    /// <param name="context">The ILGPU context.</param>
    /// <param name="device">The Metal device descriptor.</param>
    internal MetalAccelerator(Context context, MetalDevice device)
        : base(context, device)
    {
        // Releases the objects Metal autoreleases while creating the command queue
        using var autoreleasePool = MetalAutoreleasePool.Push();
        DeviceHandle = device.DeviceHandle;
        MetalAPI.Retain(DeviceHandle);
        NativePtr = DeviceHandle;

        // Create the default command queue, which writes the device output of
        // kernels to the console.
        _logState = MetalAPI.NewLogState(DeviceHandle);
        if (_logState == IntPtr.Zero &&
            Interlocked.Exchange(ref s_deviceOutputWarned, 1) == 0)
        {
            Trace.WriteLine(
                $"The Metal device '{Name}' cannot create a log state, so the " +
                "device output of kernels (Interop.Write and Interop.WriteLine) " +
                "is lost. Metal virtual devices, such as the Apple Paravirtual " +
                "device of macOS virtual machines, do not support it.");
        }
        _commandQueue = MetalAPI.NewCommandQueue(DeviceHandle, _logState);
        MetalException.ThrowIfNull(
            _commandQueue,
            IntPtr.Zero,
            MetalError.CommandQueueCreationFailed,
            "Failed to create default Metal command queue");

        Bind();
        DefaultStream = new MetalStream(this, _commandQueue, false);

        OnAcceleratorCreated();
    }

    /// <summary>
    /// Returns the Metal device descriptor.
    /// </summary>
    public new MetalDevice Device =>
        (MetalDevice)base.Device;

    /// <summary>
    /// Returns true if the device output of kernels (<c>Interop.Write</c> and
    /// <c>Interop.WriteLine</c>) reaches the console. It does not on devices that
    /// cannot create a log state, such as the Apple Paravirtual device of macOS
    /// virtual machines, where kernels run but their output is lost.
    /// </summary>
    public bool SupportsDeviceOutput => _logState != IntPtr.Zero;

    /// <summary>
    /// Returns the native Metal device handle.
    /// </summary>
    internal IntPtr DeviceHandle { get; private set; }

    /// <summary>
    /// Returns the log state of the command queues, or <see cref="IntPtr.Zero"/>
    /// if the device does not support log states.
    /// </summary>
    internal IntPtr LogState => _logState;

    /// <inheritdoc/>
    protected override AcceleratorStream CreateStreamInternal(
        AcceleratorStreamFlags flags = AcceleratorStreamFlags.Async) =>
        new MetalStream(this, flags);

    /// <inheritdoc/>
    protected override void SynchronizeInternal() =>
        DefaultStream.Synchronize();

    /// <inheritdoc/>
    protected override MemoryBuffer AllocateRawInternal(
        long length,
        int elementSize) =>
        new MetalMemoryBuffer(this, length, elementSize);

    /// <inheritdoc/>
    protected override Kernel LoadKernel(CompiledKernel compiledKernel) =>
        new MetalKernel(this, (MetalCompiledKernel)compiledKernel);

    /// <inheritdoc/>
    /// <remarks>
    /// The compute pipeline of a kernel can allow fewer threads per threadgroup
    /// than the device, for example when the kernel uses many registers. Metal runs
    /// no threads of a dispatch with larger threadgroups and reports no error.
    /// </remarks>
    protected override int GetKernelMaxNumThreadsPerGroup(Kernel kernel) =>
        GetPipelineMaxNumThreadsPerGroup(kernel);

    /// <inheritdoc/>
    protected override void OnBind()
    {
        // Metal has no thread-local context model. MTLDevice is thread-safe.
    }

    /// <inheritdoc/>
    protected override void OnUnbind()
    {
        // Metal has no thread-local context model. MTLDevice is thread-safe.
    }

    /// <inheritdoc/>
    protected internal override int
        EstimateMaxActiveGroupsPerMultiprocessorInternal(
            Kernel kernel,
            int groupSize,
            int dynamicSharedMemorySizeInBytes)
    {
        // Metal has no occupancy API. Use a simple heuristic based on the
        // device's max threads per threadgroup.
        if (groupSize <= 0)
            return 1;
        return Math.Max(1, MaxNumThreadsPerGroup / groupSize);
    }

    /// <inheritdoc/>
    protected internal override int EstimateGroupSizeInternal(
        Kernel kernel,
        Func<int, int> computeSharedMemorySize,
        int maxGroupSize,
        out int minGridSize)
    {
        // Use pipeline state's maxTotalThreadsPerThreadgroup if available,
        // otherwise fall back to device limits.
        int groupSize = GetOptimalGroupSize(kernel, maxGroupSize);
        minGridSize = Device.NumMultiprocessors;
        return groupSize;
    }

    /// <inheritdoc/>
    protected internal override int EstimateGroupSizeInternal(
        Kernel kernel,
        int dynamicSharedMemorySizeInBytes,
        int maxGroupSize,
        out int minGridSize)
    {
        int groupSize = GetOptimalGroupSize(kernel, maxGroupSize);
        minGridSize = Device.NumMultiprocessors;
        return groupSize;
    }

    /// <inheritdoc/>
    protected override bool CanAccessPeerInternal(Accelerator otherAccelerator) =>
        false;

    /// <inheritdoc/>
    protected override void EnablePeerAccessInternal(Accelerator otherAccelerator) =>
        throw new NotSupportedException("Metal does not support peer access");

    /// <inheritdoc/>
    protected override void DisablePeerAccessInternal(Accelerator otherAccelerator) =>
        throw new NotSupportedException("Metal does not support peer access");

    /// <inheritdoc/>
    protected override PageLockScope<T> CreatePageLockFromPinnedInternal<T>(
        IntPtr pinned,
        long numElements) =>
        new NullPageLockScope<T>(this, pinned, numElements);

    /// <inheritdoc/>
    protected override void DisposeAccelerator_Locked(bool disposing)
    {
        // Releases the objects Metal autoreleases while deallocating the log
        // state, which autoreleases its device
        using var autoreleasePool = MetalAutoreleasePool.Push();
        if (_commandQueue != IntPtr.Zero)
        {
            MetalAPI.Release(_commandQueue);
            _commandQueue = IntPtr.Zero;
        }

        if (_logState != IntPtr.Zero)
        {
            MetalAPI.Release(_logState);
            _logState = IntPtr.Zero;
        }

        if (DeviceHandle != IntPtr.Zero)
            MetalAPI.Release(DeviceHandle);
    }

    /// <summary>
    /// Returns the maximum number of threads per threadgroup of the compute pipeline
    /// of a kernel, which is at most the device limit.
    /// </summary>
    private int GetPipelineMaxNumThreadsPerGroup(Kernel kernel)
    {
        int limit = MaxNumThreadsPerGroup;

        // If we have a Metal kernel, use pipeline state limits.
        if (kernel is MetalKernel metalKernel &&
            metalKernel.PipelineState != IntPtr.Zero)
        {
            var pipelineMax = (int)Math.Min(
                MetalAPI.GetPipelineMaxThreadsPerThreadgroup(metalKernel.PipelineState),
                int.MaxValue);
            limit = Math.Min(limit, pipelineMax);
        }
        return limit;
    }

    /// <summary>
    /// Computes an optimal group size for a kernel, rounded to a warp multiple.
    /// </summary>
    private int GetOptimalGroupSize(Kernel kernel, int maxGroupSize)
    {
        int limit = GetPipelineMaxNumThreadsPerGroup(kernel);
        if (maxGroupSize > 0)
            limit = Math.Min(limit, maxGroupSize);

        // Round down to a warp size multiple, unless the limit is smaller.
        int warpSize = WarpSize;
        return limit < warpSize ? limit : limit / warpSize * warpSize;
    }
}

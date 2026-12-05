// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HostViewDeviceAlignmentTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.Metal;
using ILGPU.Runtime.OpenCL;
using ILGPU.Runtime.ROCm;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies that AlignTo and AsAligned on the host align views at the address at
/// which kernels see them: on Metal, they aligned the CPU address of the buffer
/// contents, which differs from the GPU address above the page size, and on
/// OpenCL, the <c>cl_mem</c> handle.
/// </summary>
public sealed class HostViewDeviceAlignmentTests
{
    /// <summary>
    /// The size of the buffers: consecutive buffers start at different offsets
    /// modulo 64 KiB, so that some of their CPU and GPU addresses differ there.
    /// </summary>
    private const int BufferSize = 80 << 10;

    private static Accelerator CreateAccelerator(Context context, BackendType backend)
    {
        Device device = backend switch
        {
            BackendType.CPU => context.GetDevices<CPUDevice>()[0],
            BackendType.Cuda => context.GetDevices<CudaDevice>()[0],
            BackendType.ROCm => context.GetDevices<ROCmDevice>()[0],
            BackendType.Metal => context.GetDevices<MetalDevice>()[0],
            BackendType.OpenCL => context.GetDevices<CLDevice>()[0],
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };
        return device.CreateAccelerator(context);
    }

    /// <summary>
    /// Returns the address at which kernels see the given view, from the public
    /// API of each accelerator, and the largest alignment it is known for.
    /// </summary>
    private static (long Address, long MaxAlignment) GetDeviceAddress(
        BackendType backend,
        ArrayView<byte> view)
    {
        long offset = ((IContiguousArrayView)view).IndexInBytes;
        var buffer = ((IArrayView)view).Buffer;
        switch (backend)
        {
            case BackendType.Metal:
                // Kernels see the GPU address of the MTLBuffer plus the offset
                MetalMemoryBuffer.ResolveView(
                    view,
                    view.LoadEffectiveAddressAsPtr(),
                    out IntPtr mtlBuffer,
                    out ulong byteOffset);
                Skip.IfNot(
                    MetalAPI.TryGetBufferGPUAddress(mtlBuffer, out ulong gpuAddress),
                    "MTLBuffer.gpuAddress needs macOS 13 or later.");
                return ((long)(gpuAddress + byteOffset), long.MaxValue);
            case BackendType.OpenCL:
                // The host knows only that buffers are aligned to the base
                // address alignment of the device (in bits)
                var device = (CLDevice)buffer.Accelerator!.Device;
                int alignInBits = device.GetDeviceInfo<int>(
                    CLDeviceInfoType.CL_DEVICE_MEM_BASE_ADDR_ALIGN);
                return (offset, alignInBits / 8);
            default:
                // The native pointer is the device pointer
                return (buffer.NativePtr.ToInt64() + offset, long.MaxValue);
        }
    }

    [SkippableTheory]
    [InlineData(BackendType.CPU)]
    public void AlignTo_AlignsTheDeviceAddress(BackendType backend)
    {
        Skip.IfNot(
            Availability.IsRuntimeAvailable(backend),
            $"No {backend} device available.");
        using var context = Context.Create(builder => builder.AllAccelerators());
        using var accelerator = CreateAccelerator(context, backend);

        var buffers = new List<MemoryBuffer1D<byte, Stride1D.Dense>>();
        try
        {
            for (int i = 0; i < 4; ++i)
                buffers.Add(accelerator.DefaultStream.Allocate1D<byte>(BufferSize));
            foreach (var buffer in buffers)
            {
                foreach (int offset in new[] { 0, 1, 4093, 40000 })
                {
                    var view = buffer.AsContiguous().SubView(
                        offset,
                        BufferSize - offset - 1);
                    var (address, maxAlignment) = GetDeviceAddress(backend, view);

                    // Views of the buffer object, such as those the allocation
                    // manager hands out, are split at the same element
                    var bufferView = ((MemoryBuffer)buffer).AsArrayView<byte>(
                        offset,
                        view.Length);
                    foreach (int alignment in new[] { 16, 128, 4096, 32768, 65536 })
                    {
                        if (alignment > maxAlignment)
                        {
                            // The host cannot align views of OpenCL buffers above
                            // the alignment of their device address
                            Assert.Throws<NotSupportedException>(
                                () => view.AlignTo(alignment));
                            Assert.Throws<NotSupportedException>(
                                () => bufferView.AlignTo(alignment));
                            continue;
                        }

                        var (prefix, main) = view.AlignTo(alignment);
                        long skip = Math.Min(
                            (alignment - address % alignment) % alignment,
                            view.Length);
                        string message = $"{backend} {offset} {alignment}";
                        Assert.True(skip == prefix.Length, message);
                        Assert.True(view.Length - skip == main.Length, message);
                        Assert.True(
                            skip == bufferView.AlignTo(alignment).Prefix.Length,
                            message);
                        if (main.Length < 1)
                            continue;
                        Assert.Equal(
                            0,
                            GetDeviceAddress(backend, main).Address % alignment);
                        main.AsAligned(alignment);
                    }
                }
            }
        }
        finally
        {
            foreach (var buffer in buffers)
                buffer.Dispose();
        }
    }

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    [Trait("Category", "Execution")]
    public void Cuda_AlignTo_AlignsTheDeviceAddress() =>
        AlignTo_AlignsTheDeviceAddress(BackendType.Cuda);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    [Trait("Category", "Execution")]
    public void ROCm_AlignTo_AlignsTheDeviceAddress() =>
        AlignTo_AlignsTheDeviceAddress(BackendType.ROCm);

    [SkippableFact]
    [Trait("Backend", "Metal")]
    [Trait("Category", "Execution")]
    public void Metal_AlignTo_AlignsTheDeviceAddress() =>
        AlignTo_AlignsTheDeviceAddress(BackendType.Metal);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    [Trait("Category", "Execution")]
    public void OpenCL_AlignTo_AlignsTheDeviceAddress() =>
        AlignTo_AlignsTheDeviceAddress(BackendType.OpenCL);
}

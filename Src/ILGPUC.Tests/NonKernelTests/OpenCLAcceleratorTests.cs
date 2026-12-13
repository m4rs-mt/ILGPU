// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLAcceleratorTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Creates accelerators directly on every OpenCL device of this machine, including
/// the devices that the default context does not register, and checks accelerator
/// creation, copies between host and device memory and a kernel launch.
/// </summary>
[Trait("Backend", "OpenCL")]
[Trait("Category", "Execution")]
public sealed class OpenCLAcceleratorTests(ITestOutputHelper output)
{
    /// <summary>
    /// Creates a context with every OpenCL device of this machine and, if
    /// requested, the CPU accelerator, or skips the test if there is no OpenCL
    /// device.
    /// </summary>
    private static Context CreateContext(bool withCPU = false)
    {
        Skip.IfNot(
            Availability.IsRuntimeAvailable(BackendType.OpenCL),
            "No OpenCL runtime or device is available on this machine");
        var context = Context.Create(builder =>
        {
            builder.OpenCL(_ => true);
            if (withCPU)
                builder.CPU();
        });
        if (context.GetCLDevices().Count < 1)
        {
            context.Dispose();
            Skip.If(true, "No OpenCL device is available on this machine");
        }
        return context;
    }

    /// <summary>
    /// Creates an accelerator on the given device. OpenCL accelerators require the
    /// generic address space on every device yet, which OpenCL 1.2 devices do not
    /// provide; nothing in these tests uses it, so the requirement is lifted for
    /// the device instance of the test context. This reaches a state that the
    /// product cannot reach on such devices, where creating an accelerator throws
    /// <see cref="CapabilityNotSupportedException"/> by design.
    /// </summary>
    private static CLAccelerator CreateAccelerator(Context context, CLDevice device)
    {
        if (!device.Capabilities.GenericAddressSpace)
        {
            device.SetCapabilities(
                device.Capabilities with { GenericAddressSpace = true });
        }
        return device.CreateCLAccelerator(context);
    }

    /// <summary>
    /// Returns all OpenCL devices of the given context.
    /// </summary>
    private static List<CLDevice> GetDevices(Context context)
    {
        var devices = new List<CLDevice>();
        foreach (var device in context.GetCLDevices())
            devices.Add(device);
        return devices;
    }

    /// <summary>
    /// Devices of vendors other than NVIDIA and AMD report no warp size, which the
    /// accelerator resolves when it is created. The default stream needs it, so the
    /// accelerator has to resolve it first, and it must never be zero.
    /// </summary>
    [SkippableFact]
    public void CreateAccelerator_ResolvesAWarpSizeBeforeTheDefaultStream()
    {
        using var context = CreateContext();
        foreach (var device in GetDevices(context))
        {
            output.WriteLine(
                $"{device.Name}: vendor {device.Vendor}, OpenCL C {device.CVersion}, " +
                $"device warp size {device.WarpSize}");

            using var accelerator = CreateAccelerator(context, device);
            output.WriteLine($"  accelerator warp size {accelerator.WarpSize}");

            Assert.True(accelerator.WarpSize > 0, device.Name);
            Assert.Equal(accelerator.WarpSize, accelerator.DefaultStream.WarpSize);
            int groupSize = accelerator.OptimalKernelSize.GroupSize;
            Assert.Equal(
                (groupSize + accelerator.WarpSize - 1) / accelerator.WarpSize,
                accelerator.DefaultStream.NumWarpsPerOptimalGroupSize);

            using var stream = accelerator.CreateStream();
            Assert.Equal(accelerator.WarpSize, stream.WarpSize);
        }
    }

    /// <summary>
    /// A device that reports no warp size, a zero sub-group size or an invalid size
    /// gets a warp size of 1, and every positive size is kept. This needs no device.
    /// </summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, 1)]
    [InlineData(16, 16)]
    [InlineData(32, 32)]
    public void ResolveWarpSize_FallsBackToOne(int reported, int expected) =>
        Assert.Equal(expected, CLAccelerator.ResolveWarpSize(reported));

    /// <summary>
    /// The host-memory copies wrap the host array in a buffer of no accelerator,
    /// which the OpenCL copies have to accept like a CPU buffer.
    /// </summary>
    [SkippableFact]
    public void BufferRoundTrip_CopiesFromAndToHostMemory()
    {
        using var context = CreateContext();
        foreach (var device in GetDevices(context))
        {
            using var accelerator = CreateAccelerator(context, device);
            var stream = accelerator.DefaultStream;
            var data = Enumerable.Range(0, 64).Select(i => 3 * i + 1).ToArray();

            // Whole buffers: CopyFromCPU and GetAsArray1D
            using var buffer = stream.Allocate1D(data);
            Assert.Equal(data, buffer.GetAsArray1D());

            // Sub views on the device side: reads and writes at an offset
            var part = new int[8];
            buffer.View.SubView(5, 8).CopyToCPU(part);
            Assert.Equal(data[5..13], part);

            int[] update = [-1, -2, -3, -4];
            buffer.View.SubView(10, 4).CopyFromCPU(update);
            var expected = (int[])data.Clone();
            update.CopyTo(expected, 10);
            Assert.Equal(expected, buffer.GetAsArray1D());

            // Device to device, then back to the host
            using var copy = stream.Allocate1D<int>(data.Length);
            buffer.View.CopyTo(copy.View);
            Assert.Equal(expected, copy.GetAsArray1D());
        }
    }

    /// <summary>
    /// Runs a kernel that ILGPU compiled to OpenCL C source and that is built for
    /// OpenCL C 1.2, the version every OpenCL device supports. The kernel arguments
    /// are bound like the generated launcher binds them.
    /// </summary>
    [SkippableFact]
    public void ScaleKernel_BuiltForOpenCLC12_Runs()
    {
        using var context = CreateContext();

        var method = typeof(MemoryBufferKernels).GetMethod(
            nameof(MemoryBufferKernels.ScaleKernel))!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var generated = helper.GenerateBackendCode(method, BackendType.OpenCL);
        var source = generated.SourceCode;
        output.WriteLine(source);

        // The entry point comes from the metadata of the generated code. The scalar
        // scale comes first, then the input and output views and the user extent;
        // a dense 1D view is passed as cl_mem, byte offset, length, extent and
        // stride (see the ABI of the OpenCL launcher emitter)
        const int ViewParameters = 5;
        const int ScaleIndex = 0;
        const int InputIndex = ScaleIndex + 1;
        const int OutputIndex = InputIndex + ViewParameters;
        const int ExtentIndex = OutputIndex + ViewParameters;
        var signature = Regex.Match(
            source,
            $@"__kernel\s+void\s+{Regex.Escape(generated.EntryPointName)}" +
            @"\s*\(([^)]*)\)");
        Assert.True(signature.Success, source);
        var parameterTypes = signature.Groups[1].Value
            .Split(',')
            .Select(p => p.Trim())
            .Select(p => p[..p.LastIndexOf(' ')])
            .ToArray();
        string[] viewTypes = ["global int*", "long", "long", "long", "char"];
        Assert.Equal(ViewParameters, viewTypes.Length);
        string[] expectedTypes = ["int", .. viewTypes, .. viewTypes, "long"];
        Assert.Equal(expectedTypes, parameterTypes);

        foreach (var device in GetDevices(context))
        {
            using var accelerator = CreateAccelerator(context, device);
            var compiledKernel = new CLCompiledKernel(
                Guid.NewGuid(),
                generated.EntryPointName,
                CompiledKernelType.Auto,
                CompiledKernelSharedMemoryMode.Static,
                CLCVersion.CL12,
                source);
            using var kernel = new CLKernel(accelerator, compiledKernel);
            var stream = (CLStream)accelerator.DefaultStream;

            const int Scale = 7;
            var data = Enumerable.Range(0, 100).Select(i => i - 50).ToArray();
            using var input = stream.Allocate1D(data);
            using var result = stream.Allocate1D<int>(data.Length);

            SetArgument(kernel, ScaleIndex, Scale);
            BindView(kernel, InputIndex, input.View);
            BindView(kernel, OutputIndex, result.View);
            SetArgument(kernel, ExtentIndex, (long)data.Length);

            int groupSize = Math.Min(32, accelerator.MaxNumThreadsPerGroup);
            int numGroups = (data.Length + groupSize - 1) / groupSize;
            CLException.ThrowIfFailed(
                CLAPI.CurrentAPI.LaunchKernelWithStreamBinding3D(
                    stream, kernel, numGroups, 1, 1, groupSize, 1, 1));
            stream.Synchronize();

            Assert.Equal(data.Select(x => x * Scale), result.GetAsArray1D());
        }
    }

    private const int DeviceLength = 64;
    private const int PageLockedLength = 64;
    private const int HostArrayLength = 128;

    /// <summary>
    /// Copies sub views between a device buffer and page-locked host memory, which
    /// is a buffer of no accelerator. The page-locked memory covers the first
    /// elements of a larger pinned array, so that a copy that writes past the
    /// page-locked memory shows up in the rest of the array instead of corrupting
    /// the heap. Most offsets and lengths are not multiples of 4, so that the byte
    /// rows copy sizes and offsets that are not multiples of 4 bytes either.
    /// </summary>
    [SkippableTheory]
    [InlineData(0, 0, 8)]
    [InlineData(0, 40, 7)]
    [InlineData(5, 16, 13)]
    [InlineData(51, 3, 13)]
    public void PageLockedSubViews_CopyOnlyTheViews(
        int deviceOffset,
        int hostOffset,
        int length)
    {
        using var context = CreateContext();
        foreach (var device in GetDevices(context))
        {
            using var accelerator = CreateAccelerator(context, device);
            CopyPageLockedSubViews(
                accelerator, deviceOffset, hostOffset, length,
                i => 1000 + i, i => 2000 + i, -1);
            CopyPageLockedSubViews(
                accelerator, deviceOffset, hostOffset, length,
                i => (byte)(i + 1), i => (byte)(i + 101), (byte)255);
        }
    }

    /// <summary>
    /// Copies sub views between a device buffer and a buffer of the CPU
    /// accelerator. The CPU buffer is larger than the device buffer, so that a copy
    /// sized by the CPU buffer instead of the views fails instead of corrupting the
    /// heap.
    /// </summary>
    [SkippableTheory]
    [InlineData(0, 0, 8)]
    [InlineData(0, 40, 7)]
    [InlineData(5, 16, 13)]
    [InlineData(51, 3, 13)]
    public void CPUBufferSubViews_CopyOnlyTheViews(
        int deviceOffset,
        int hostOffset,
        int length)
    {
        using var context = CreateContext(withCPU: true);
        using var cpu = context.GetDevices<CPUDevice>()[0].CreateAccelerator(context);
        foreach (var device in GetDevices(context))
        {
            using var accelerator = CreateAccelerator(context, device);
            CopyCPUBufferSubViews(
                accelerator, cpu, deviceOffset, hostOffset, length,
                i => 1000 + i, i => 2000 + i, -1);
            CopyCPUBufferSubViews(
                accelerator, cpu, deviceOffset, hostOffset, length,
                i => (byte)(i + 1), i => (byte)(i + 101), (byte)255);
        }
    }

    private void CopyPageLockedSubViews<T>(
        CLAccelerator accelerator,
        int deviceOffset,
        int hostOffset,
        int length,
        Func<int, T> deviceValue,
        Func<int, T> hostValue,
        T untouched)
        where T : unmanaged
    {
        var array = new T[HostArrayLength];
        var handle = GCHandle.Alloc(array, GCHandleType.Pinned);
        try
        {
            using var scope = accelerator.CreatePageLockFromPinned<T>(
                handle.AddrOfPinnedObject(),
                PageLockedLength);
            CheckSubViewCopies(
                accelerator.DefaultStream,
                scope.ArrayView,
                () => (T[])array.Clone(),
                data => data.CopyTo(array, 0),
                deviceOffset, hostOffset, length,
                deviceValue, hostValue, untouched);
        }
        finally
        {
            handle.Free();
        }
    }

    private void CopyCPUBufferSubViews<T>(
        CLAccelerator accelerator,
        Accelerator cpu,
        int deviceOffset,
        int hostOffset,
        int length,
        Func<int, T> deviceValue,
        Func<int, T> hostValue,
        T untouched)
        where T : unmanaged
    {
        using var buffer = cpu.DefaultStream.Allocate1D<T>(HostArrayLength);
        CheckSubViewCopies(
            accelerator.DefaultStream,
            buffer.View.BaseView,
            () => buffer.GetAsArray1D(),
            data => buffer.CopyFromCPU(data),
            deviceOffset, hostOffset, length,
            deviceValue, hostValue, untouched);
    }

    /// <summary>
    /// Copies the sub view of the given length between a device buffer and the
    /// given host memory in both directions, once by the device buffer and once by
    /// the host buffer, and checks that all elements outside the target view keep
    /// their values.
    /// </summary>
    private void CheckSubViewCopies<T>(
        AcceleratorStream stream,
        ArrayView<T> host,
        Func<T[]> readHost,
        Action<T[]> writeHost,
        int deviceOffset,
        int hostOffset,
        int length,
        Func<int, T> deviceValue,
        Func<int, T> hostValue,
        T untouched)
        where T : unmanaged
    {
        var deviceData = Enumerable.Range(0, DeviceLength).Select(deviceValue).ToArray();
        var hostData = Enumerable.Range(0, HostArrayLength).Select(hostValue).ToArray();
        var untouchedDevice = Enumerable.Repeat(untouched, DeviceLength).ToArray();
        var untouchedHost = Enumerable.Repeat(untouched, HostArrayLength).ToArray();

        foreach (bool byDevice in new[] { true, false })
        {
            output.WriteLine(
                $"{typeof(T).Name}, device [{deviceOffset}, +{length}), " +
                $"host [{hostOffset}, +{length}), by the " +
                (byDevice ? "device buffer" : "host buffer"));

            // Device to host
            using (var buffer = stream.Allocate1D(deviceData))
            {
                writeHost(untouchedHost);
                var source = buffer.View.BaseView.SubView(deviceOffset, length);
                var target = host.SubView(hostOffset, length);
                if (byDevice)
                    source.CopyTo(stream, target);
                else
                    target.CopyFrom(stream, source);
                stream.Synchronize();

                var expected = (T[])untouchedHost.Clone();
                Array.Copy(deviceData, deviceOffset, expected, hostOffset, length);
                Assert.Equal(expected, readHost());
            }

            // Host to device
            using (var buffer = stream.Allocate1D(untouchedDevice))
            {
                writeHost(hostData);
                var source = host.SubView(hostOffset, length);
                var target = buffer.View.BaseView.SubView(deviceOffset, length);
                if (byDevice)
                    target.CopyFrom(stream, source);
                else
                    source.CopyTo(stream, target);
                stream.Synchronize();

                var expected = (T[])untouchedDevice.Clone();
                Array.Copy(hostData, hostOffset, expected, deviceOffset, length);
                Assert.Equal(expected, buffer.GetAsArray1D());
            }
        }
    }

    private static void SetArgument<T>(CLKernel kernel, int index, T value)
        where T : unmanaged =>
        CLException.ThrowIfFailed(
            CLAPI.CurrentAPI.SetKernelArgument(kernel.KernelPtr, index, value));

    private static void BindView(
        CLKernel kernel,
        int index,
        ArrayView1D<int, Stride1D.Dense> view)
    {
        var baseView = view.BaseView;
        CLMemoryBuffer.ResolveView(
            baseView,
            baseView.LoadEffectiveAddressAsPtr(),
            out var memory,
            out long offset);
        SetArgument(kernel, index, memory);
        SetArgument(kernel, index + 1, offset);
        SetArgument(kernel, index + 2, baseView.Length);
        SetArgument(kernel, index + 3, view.Extent.X);
        SetArgument(kernel, index + 4, view.Stride);
    }
}

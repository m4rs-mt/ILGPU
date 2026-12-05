// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2020-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CLAPI.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Util;
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ILGPU.Runtime.OpenCL;

/// <summary>
/// Wraps the OpenCL-driver API.
/// </summary>
unsafe partial class CLAPI
{
    #region Nested Types

    /// <summary>
    /// An abstract launch handler to specialize kernel launches.
    /// </summary>
    public interface ILaunchHandler
    {
        /// <summary>
        /// Performs pre-launch operations for a specific kernel.
        /// </summary>
        /// <param name="stream">The current stream.</param>
        /// <param name="kernel">The current kernel.</param>
        /// <param name="config">The current kernel configuration.</param>
        /// <returns>The error status.</returns>
        static abstract CLError PreLaunchKernel(
            CLStream stream,
            CLKernel kernel,
            in KernelConfig config);
    }

    /// <summary>
    /// The default launch handler that does not perform any specific launch
    /// operations.
    /// </summary>
    public readonly struct DefaultLaunchHandler : ILaunchHandler
    {
        /// <summary>
        /// Does not perform any operations and returns <see cref="CLError.CL_SUCCESS"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static CLError PreLaunchKernel(
            CLStream stream,
            CLKernel kernel,
            in KernelConfig config) =>
            CLError.CL_SUCCESS;
    }

    /// <summary>
    /// A dynamic shared memory handler that setups a dynamic memory allocation.
    /// </summary>
    public readonly struct DynamicSharedMemoryHandler : ILaunchHandler
    {
        /// <summary>
        /// Setups a dynamic shared memory allocation.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static CLError PreLaunchKernel(
            CLStream stream,
            CLKernel kernel,
            in KernelConfig config)
        {
            // Allocate local buffer of desired size.
            CLException.ThrowIfFailed(
                CurrentAPI.SetKernelArgumentUnsafeWithKernel(
                    kernel,
                    CLAccelerator.DynamicSharedMemoryParameterIndex,
                    config.SharedMemoryBytes,
                    null));
            // The length of the local buffer (in bytes).
            return CurrentAPI.SetKernelArgument(
                kernel.KernelPtr,
                CLAccelerator.DynamicSharedMemoryLengthParameterIndex,
                config.SharedMemoryBytes);
        }
    }

    #endregion

    #region Initialization

    /// <summary>
    /// Initializes the driver API.
    /// </summary>
    /// <returns>The error status.</returns>
    public override bool Init() =>
        GetNumPlatforms(out int numPlatforms) == CLError.CL_SUCCESS &&
        numPlatforms > 0;

    #endregion

    #region Device Methods

    /// <summary>
    /// Resolves the number of available platforms.
    /// </summary>
    /// <returns>The error code.</returns>
    public CLError GetNumPlatforms(out int numPlatforms) =>
        clGetPlatformIDs(short.MaxValue, null, out numPlatforms);

    /// <summary>
    /// Resolves the number of available platforms.
    /// </summary>
    /// <param name="platforms">The target platform ids to fill.</param>
    /// <param name="numPlatforms">The resolved number of platforms.</param>
    /// <returns>The error code.</returns>
    public CLError GetPlatforms(IntPtr[] platforms, ref int numPlatforms)
    {
        Debug.Assert(platforms != null, "Invalid platform ids");
        fixed (IntPtr* ptr = &platforms[0])
        {
            numPlatforms = platforms.Length;
            return GetPlatforms(ptr, ref numPlatforms);
        }
    }

    /// <summary>
    /// Resolves the number of available platforms.
    /// </summary>
    /// <param name="platforms">The target platform ids to fill.</param>
    /// <param name="numPlatforms">The resolved number of platforms.</param>
    /// <returns>The error code.</returns>
    public CLError GetPlatforms(IntPtr* platforms, ref int numPlatforms) =>
        clGetPlatformIDs(numPlatforms, platforms, out numPlatforms);

    /// <summary>
    /// Resolves platform information as string value.
    /// </summary>
    /// <param name="platform">The platform.</param>
    /// <param name="type">The information type.</param>
    /// <returns>The resolved string value.</returns>
    public string GetPlatformInfo(IntPtr platform, CLPlatformInfoType type)
    {
        const int MaxStringLength = 1024;
        var stringValue = stackalloc sbyte[MaxStringLength];
        var size = IntPtr.Zero;

        CLException.ThrowIfFailed(clGetPlatformInfo(
            platform,
            type,
            new IntPtr(MaxStringLength),
            stringValue,
            new IntPtr(&size)));
        int intSize = size.ToInt32();
        return intSize > 0 && intSize < MaxStringLength
            ? new string(stringValue, 0, intSize - 1)
            : string.Empty;
    }

    /// <summary>
    /// Resolves platform information as typed structure value of type
    /// <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="platform">The platform.</param>
    /// <param name="type">The information type.</param>
    /// <returns>The resolved value.</returns>
    public T GetPlatformInfo<T>(IntPtr platform, CLPlatformInfoType type)
        where T : unmanaged
    {
        T value = default;
        CLException.ThrowIfFailed(clGetPlatformInfo(
            platform,
            type,
            new IntPtr(Interop.SizeOf<T>()),
            Unsafe.AsPointer(ref value),
            IntPtr.Zero));
        return value;
    }

    /// <summary>
    /// Resolves the number of available devices.
    /// </summary>
    /// <param name="platform">The target platform.</param>
    /// <param name="deviceType">The device type.</param>
    /// <param name="devices">The device ids to fill.</param>
    /// <param name="numDevices">The number of devices.</param>
    /// <returns>The error code.</returns>
    public CLError GetDevices(
        IntPtr platform,
        CLDeviceType deviceType,
        IntPtr[] devices,
        out int numDevices)
    {
        Debug.Assert(devices != null, "Invalid devices");
        fixed (IntPtr* ptr = &devices[0])
        {
            numDevices = devices.Length;
            return GetDevices(platform, deviceType, ptr, ref numDevices);
        }
    }

    /// <summary>
    /// Resolves the number of available devices.
    /// </summary>
    /// <param name="platform">The target platform.</param>
    /// <param name="deviceType">The device type.</param>
    /// <param name="devices">The device ids to fill.</param>
    /// <param name="numDevices">The number of devices.</param>
    /// <returns>The error code.</returns>
    public CLError GetDevices(
        IntPtr platform,
        CLDeviceType deviceType,
        IntPtr* devices,
        ref int numDevices) =>
        clGetDeviceIDs(
            platform,
            deviceType,
            numDevices,
            devices,
            out numDevices);

    /// <summary>
    /// Releases the given device.
    /// </summary>
    /// <param name="device">The device</param>
    /// <returns>The error code.</returns>
    public CLError ReleaseDevice(IntPtr device) =>
        clReleaseDevice(device);

    /// <summary>
    /// Resolves device information as string value.
    /// </summary>
    /// <param name="device">The device.</param>
    /// <param name="type">The information type.</param>
    /// <returns>The resolved string value.</returns>
    public string GetDeviceInfo(IntPtr device, CLDeviceInfoType type)
    {
        const int MaxStringLength = 8192;
        var stringValue = stackalloc sbyte[MaxStringLength];
        var size = IntPtr.Zero;

        CLException.ThrowIfFailed(clGetDeviceInfo(
            device,
            type,
            new IntPtr(MaxStringLength),
            stringValue,
            new IntPtr(&size)));
        int intSize = size.ToInt32();
        return intSize > 0 && intSize < MaxStringLength
            ? new string(stringValue, 0, intSize - 1)
            : string.Empty;
    }

    /// <summary>
    /// Resolves device information as typed structure value of type
    /// <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="device">The device.</param>
    /// <param name="type">The information type.</param>
    /// <returns>The resolved value.</returns>
    public T GetDeviceInfo<T>(IntPtr device, CLDeviceInfoType type)
        where T : unmanaged
    {
        CLException.ThrowIfFailed(GetDeviceInfo(
            device,
            type,
            out T value));
        return value;
    }

    /// <summary>
    /// Resolves device information as typed structure value of type
    /// <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="device">The device.</param>
    /// <param name="type">The information type.</param>
    /// <param name="value">The resolved value.</param>
    /// <returns>The error code.</returns>
    public CLError GetDeviceInfo<T>(
        IntPtr device,
        CLDeviceInfoType type,
        out T value)
        where T : unmanaged
    {
        value = default;
        return clGetDeviceInfo(
            device,
            type,
            new IntPtr(Interop.SizeOf<T>()),
            Unsafe.AsPointer(ref value),
            IntPtr.Zero);
    }

    /// <summary>
    /// Resolves device information as array of typed structure values of type
    /// <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="device">The device.</param>
    /// <param name="type">The information type.</param>
    /// <param name="elements">The elements to fill.</param>
    /// <returns>The resolved value.</returns>
    public void GetDeviceInfo<T>(
        IntPtr device,
        CLDeviceInfoType type,
        T[] elements)
        where T : unmanaged
    {
        fixed (T* ptr = &elements[0])
        {

            CLException.ThrowIfFailed(clGetDeviceInfo(
                device,
                type,
                new IntPtr(Interop.SizeOf<T>() * elements.Length),
                ptr,
                IntPtr.Zero));
        }
    }

    /// <summary>
    /// Resolves device information as array of typed structure values of type
    /// <typeparamref name="T"/> whose length the device reports.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="device">The device.</param>
    /// <param name="type">The information type.</param>
    /// <param name="elements">
    /// The resolved elements, or an empty array if the query failed.
    /// </param>
    /// <returns>The error code.</returns>
    public CLError GetDeviceInfoArray<T>(
        IntPtr device,
        CLDeviceInfoType type,
        out T[] elements)
        where T : unmanaged
    {
        elements = [];
        var size = IntPtr.Zero;
        var error = clGetDeviceInfo(
            device,
            type,
            IntPtr.Zero,
            null,
            new IntPtr(&size));
        if (error != CLError.CL_SUCCESS)
            return error;

        int length = (int)(size.ToInt64() / Interop.SizeOf<T>());
        if (length < 1)
            return CLError.CL_SUCCESS;
        var result = new T[length];
        fixed (T* ptr = &result[0])
        {
            error = clGetDeviceInfo(
                device,
                type,
                new IntPtr(Interop.SizeOf<T>() * length),
                ptr,
                IntPtr.Zero);
        }
        if (error == CLError.CL_SUCCESS)
            elements = result;
        return error;
    }

    /// <summary>
    /// Resolves an extension delegate for the given platform.
    /// </summary>
    /// <typeparam name="T">The delegate type.</typeparam>
    /// <param name="platform">The platform pointer.</param>
    /// <returns>The resolved extension.</returns>
    public T? GetExtension<T>(IntPtr platform)
        where T : Delegate =>
        GetExtension<T>(platform, typeof(T).Name);

    /// <summary>
    /// Resolves an extension delegate for the given platform.
    /// </summary>
    /// <typeparam name="T">The delegate type.</typeparam>
    /// <param name="platform">The platform pointer.</param>
    /// <param name="name">The extension name.</param>
    /// <returns>The resolved extension.</returns>
    public T? GetExtension<T>(IntPtr platform, string name)
        where T : Delegate
    {
        var address = clGetExtensionFunctionAddressForPlatform(
            platform,
            name);
        return address == IntPtr.Zero
            ? null
            : Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    /// <summary>
    /// Creates a new context.
    /// </summary>
    /// <param name="device">The device.</param>
    /// <param name="context">The created context.</param>
    /// <returns>The error code.</returns>
    public CLError CreateContext(IntPtr device, out IntPtr context)
    {
        context = clCreateContext(
            null,
            1,
            &device,
            IntPtr.Zero,
            IntPtr.Zero,
            out CLError errorStatus);
        return errorStatus;
    }

    /// <summary>
    /// Releases the given context.
    /// </summary>
    /// <param name="context">The context to release.</param>
    /// <returns>The error code.</returns>
    public CLError ReleaseContext(IntPtr context) =>
        clReleaseContext(context);

    /// <summary>
    /// Creates a new command queue.
    /// </summary>
    /// <param name="platformVersion">The current platform version.</param>
    /// <param name="device">The associated device.</param>
    /// <param name="context">The parent context.</param>
    /// <param name="commandQueueProperties">The command queue properties.</param>
    /// <param name="queue">The created queue.</param>
    /// <returns>The error code.</returns>
    public CLError CreateCommandQueue(
        CLPlatformVersion platformVersion,
        IntPtr device,
        IntPtr context,
        CLCommandQueueProperties commandQueueProperties,
        out IntPtr queue)
    {
        CLError errorStatus;
        if (platformVersion < CLPlatformVersion.CL20)
        {
            queue = clCreateCommandQueue(
                context,
                device,
                commandQueueProperties,
                out errorStatus);
        }
        else
        {
            var properties = stackalloc IntPtr[]
            {
                (IntPtr)CLCommandQueueInfo.CL_QUEUE_PROPERTIES,
                (IntPtr)commandQueueProperties,
                IntPtr.Zero
            };
            queue = clCreateCommandQueueWithProperties(
                context,
                device,
                new IntPtr(properties),
                out errorStatus);
        }
        return errorStatus;
    }

    /// <summary>
    /// Releases the given command queue.
    /// </summary>
    /// <param name="queue">The queue to release.</param>
    /// <returns>The error code.</returns>
    public CLError ReleaseCommandQueue(IntPtr queue) =>
        clReleaseCommandQueue(queue);

    /// <summary>
    /// Flushes the given command queue.
    /// </summary>
    /// <param name="queue">The queue to flush.</param>
    /// <returns>The error code.</returns>
    public CLError FlushCommandQueue(IntPtr queue) =>
        clFlush(queue);

    /// <summary>
    /// Finishes the given command queue.
    /// </summary>
    /// <param name="queue">The queue to finish.</param>
    /// <returns>The error code.</returns>
    public CLError FinishCommandQueue(IntPtr queue) =>
        clFinish(queue);

    #endregion

    #region Kernels

    /// <summary>
    /// Creates a new program.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="source">The program source.</param>
    /// <param name="program">The created program.</param>
    /// <returns>The error code.</returns>
    public CLError CreateProgram(
        IntPtr context,
        string source,
        out IntPtr program)
    {
        var length = new IntPtr(source.Length);
        program = clCreateProgramWithSource(
            context,
            1,
            ref source,
            ref length,
            out CLError errorStatus);
        return errorStatus;
    }

    /// <summary>
    /// Creates a new program from SPIR-V intermediate language (OpenCL 2.1+).
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="il">The SPIR-V binary.</param>
    /// <param name="program">The created program.</param>
    /// <returns>The error code.</returns>
    public CLError CreateProgramWithIL(
        IntPtr context,
        ReadOnlySpan<byte> il,
        out IntPtr program)
    {
        fixed (byte* ilPtr = il)
        {
            program = clCreateProgramWithIL(
                context,
                ilPtr,
                new IntPtr(il.Length),
                out CLError errorStatus);
            return errorStatus;
        }
    }

    /// <summary>
    /// Builds a program.
    /// </summary>
    /// <param name="program">The program to build.</param>
    /// <param name="device">The associated device.</param>
    /// <param name="options">
    /// The program build options (refer to the OpenCL specification).
    /// </param>
    /// <returns>The error code.</returns>
    public CLError BuildProgram(
        IntPtr program,
        IntPtr device,
        string options) =>
        clBuildProgram(program, 1, &device, options, IntPtr.Zero, IntPtr.Zero);

    /// <summary>
    /// Builds a program.
    /// </summary>
    /// <param name="program">The program to build.</param>
    /// <param name="devices">The associated devices.</param>
    /// <param name="numDevices">The number of associated devices.</param>
    /// <param name="options">
    /// The program build options (refer to the OpenCL specification).
    /// </param>
    /// <returns>The error code.</returns>
    public CLError BuildProgram(
        IntPtr program,
        IntPtr* devices,
        int numDevices,
        string options) =>
        clBuildProgram(program, numDevices, devices, options, IntPtr.Zero, IntPtr.Zero);

    /// <summary>
    /// Builds a program.
    /// </summary>
    /// <param name="program">The program to build.</param>
    /// <param name="devices">The associated devices.</param>
    /// <param name="options">
    /// The program build options (refer to the OpenCL specification).
    /// </param>
    /// <returns>The error code.</returns>
    public CLError BuildProgram(
        IntPtr program,
        IntPtr[] devices,
        string options)
    {
        fixed (IntPtr* ptr = &devices[0])
        {
            return BuildProgram(program, ptr, devices.Length, options);
        }
    }

    /// <summary>
    /// Resolves program information.
    /// </summary>
    /// <param name="program">The program pointer.</param>
    /// <param name="paramName">The param name to query.</param>
    /// <param name="paramValueSize">The size of the parameter value.</param>
    /// <param name="paramValue">The parameter value to use.</param>
    /// <param name="paramValueSizeRet">The resulting parameter value size.</param>
    /// <returns>The error code.</returns>
    public CLError GetProgramInfo(
        IntPtr program,
        CLProgramInfo paramName,
        IntPtr paramValueSize,
        void* paramValue,
        out IntPtr paramValueSizeRet) =>
        clGetProgramInfo(
            program,
            paramName,
            paramValueSize,
            paramValue,
            out paramValueSizeRet);

    /// <summary>
    /// Resolves program build information.
    /// </summary>
    /// <param name="program">The program pointer.</param>
    /// <param name="device">The associated device.</param>
    /// <param name="paramName">The param name to query.</param>
    /// <param name="paramValueSize">The size of the parameter value.</param>
    /// <param name="paramValue">The parameter value to use.</param>
    /// <param name="paramValueSizeRet">The resulting parameter value size.</param>
    /// <returns>The error code.</returns>
    public CLError GetProgramBuildInfo(
        IntPtr program,
        IntPtr device,
        CLProgramBuildInfo paramName,
        IntPtr paramValueSize,
        void* paramValue,
        out IntPtr paramValueSizeRet) =>
        clGetProgramBuildInfo(
            program,
            device,
            paramName,
            paramValueSize,
            paramValue,
            out paramValueSizeRet);

    /// <summary>
    /// Resolves program build-log information.
    /// </summary>
    /// <param name="program">The program pointer.</param>
    /// <param name="device">The associated device.</param>
    /// <param name="buildLog">The build log (if any).</param>
    /// <returns>The error code.</returns>
    public CLError GetProgramBuildLog(
        IntPtr program,
        IntPtr device,
        out string? buildLog)
    {
        const int LogSize = 32_000;
        var log = new sbyte[LogSize];
        fixed (sbyte* logPtr = &log[0])
        {
            var error = GetProgramBuildInfo(
                program,
                device,
                CLProgramBuildInfo.CL_PROGRAM_BUILD_LOG,
                new IntPtr(LogSize),
                logPtr,
                out IntPtr logLength);
            buildLog = string.Empty;
            if (error == CLError.CL_SUCCESS)
            {
                buildLog = new string(
                    logPtr,
                    0,
                    logLength.ToInt32(),
                    System.Text.Encoding.ASCII);
            }

            return error;
        }
    }

    /// <summary>
    /// Releases the given program.
    /// </summary>
    /// <param name="program">The program to release.</param>
    /// <returns>The error code.</returns>
    public CLError ReleaseProgram(IntPtr program) =>
        clReleaseProgram(program);

    /// <summary>
    /// Creates a new kernel.
    /// </summary>
    /// <param name="program">The source program to use.</param>
    /// <param name="kernelName">The kernel name in the scope of the program.</param>
    /// <param name="kernel">The created kernel.</param>
    /// <returns>The error code.</returns>
    public CLError CreateKernel(
        IntPtr program,
        string kernelName,
        out IntPtr kernel)
    {
        kernel = clCreateKernel(program, kernelName, out CLError errorStatus);
        return errorStatus;
    }

    /// <summary>
    /// Releases the given kernel.
    /// </summary>
    /// <param name="kernel">The kernel to release.</param>
    /// <returns>The error code.</returns>
    public CLError ReleaseKernel(IntPtr kernel) => clReleaseKernel(kernel);

    /// <summary>
    /// Sets a kernel argument.
    /// </summary>
    /// <typeparam name="T">The argument type.</typeparam>
    /// <param name="kernel">The target kernel.</param>
    /// <param name="index">The argument index.</param>
    /// <param name="value">The managed value to set.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError SetKernelArgument<T>(
        IntPtr kernel,
        int index,
        T value)
        where T : unmanaged =>
        SetKernelArgumentUnsafe(
            kernel,
            index,
            Interop.SizeOf<T>(),
            Unsafe.AsPointer(ref value));

    /// <summary>
    /// Sets a <see cref="Nullable{T}"/> kernel argument, which does not satisfy
    /// the unmanaged constraint of the overload for value types.
    /// </summary>
    /// <typeparam name="T">The underlying value type.</typeparam>
    /// <param name="kernel">The target kernel.</param>
    /// <param name="index">The argument index.</param>
    /// <param name="value">The managed value to set.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError SetKernelArgument<T>(
        IntPtr kernel,
        int index,
        T? value)
        where T : unmanaged =>
        SetKernelArgumentUnsafe(
            kernel,
            index,
            sizeof(T?),
            Unsafe.AsPointer(ref value));

    /// <summary>
    /// Sets a kernel argument.
    /// </summary>
    /// <param name="kernel">The target kernel.</param>
    /// <param name="index">The argument index.</param>
    /// <param name="size">The argument size in bytes.</param>
    /// <param name="value">A pointer to the value to set.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError SetKernelArgumentUnsafe(
        IntPtr kernel,
        int index,
        int size,
        void* value) =>
        clSetKernelArg(kernel, index, new IntPtr(size), value);

    /// <summary>
    /// Sets a kernel argument.
    /// </summary>
    /// <param name="kernel">The target kernel.</param>
    /// <param name="index">The argument index.</param>
    /// <param name="size">The argument size in bytes.</param>
    /// <param name="value">A pointer to the value to set.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError SetKernelArgumentUnsafeWithKernel(
        CLKernel kernel,
        int index,
        int size,
        void* value) =>
        clSetKernelArg(kernel.KernelPtr, index, new IntPtr(size), value);

    /// <summary>
    /// Launches the given kernel function on an explicit 3-D NDRange of
    /// <paramref name="gridX"/> x <paramref name="gridY"/> x
    /// <paramref name="gridZ"/> work-groups of <paramref name="groupX"/> x
    /// <paramref name="groupY"/> x <paramref name="groupZ"/> work-items.
    /// </summary>
    /// <param name="stream">The current stream.</param>
    /// <param name="kernel">The current kernel.</param>
    /// <param name="gridX">The number of work-groups in X.</param>
    /// <param name="gridY">The number of work-groups in Y.</param>
    /// <param name="gridZ">The number of work-groups in Z.</param>
    /// <param name="groupX">The work-group size in X.</param>
    /// <param name="groupY">The work-group size in Y.</param>
    /// <param name="groupZ">The work-group size in Z.</param>
    /// <returns>The error status.</returns>
    [MethodImpl(
        MethodImplOptions.AggressiveOptimization |
        MethodImplOptions.AggressiveInlining)]
    public unsafe CLError LaunchKernelWithStreamBinding3D(
        CLStream stream,
        CLKernel kernel,
        int gridX, int gridY, int gridZ,
        int groupX, int groupY, int groupZ)
    {
        var binding = stream.BindScoped();

        IntPtr* globalWorkSizes = stackalloc IntPtr[3];
        globalWorkSizes[0] = new IntPtr((long)gridX * groupX);
        globalWorkSizes[1] = new IntPtr((long)gridY * groupY);
        globalWorkSizes[2] = new IntPtr((long)gridZ * groupZ);

        IntPtr* localWorkSizes = stackalloc IntPtr[3];
        localWorkSizes[0] = new IntPtr(groupX);
        localWorkSizes[1] = new IntPtr(groupY);
        localWorkSizes[2] = new IntPtr(groupZ);

        var result = LaunchKernelUnsafe(
            stream.CommandQueue,
            kernel.KernelPtr,
            3,
            null,
            globalWorkSizes,
            localWorkSizes);

        binding.Recover();
        return result;
    }

    /// <summary>
    /// Launches the given implicitly grouped kernel function on the 3-D NDRange of
    /// <paramref name="gridX"/> x <paramref name="gridY"/> x <paramref name="gridZ"/>
    /// work-groups of <paramref name="groupX"/> x <paramref name="groupY"/> x
    /// <paramref name="groupZ"/> work-items that covers the given launch extent.
    /// </summary>
    /// <remarks>
    /// Where the device and the kernel support non-uniform work-groups (see
    /// <see cref="CLAcceleratorCapabilities.NonUniformWorkGroups"/>), the global size
    /// is the extent itself, so the last work-group in a dimension may be smaller and
    /// every work-item of it reaches the barriers and collectives of the kernel.
    /// Elsewhere, such as on OpenCL 1.2 devices, the global size is rounded up to whole
    /// work-groups, and the work-items past the extent return at the start of the
    /// kernel, which makes group barriers and collectives in the last work-group
    /// undefined behavior by the OpenCL specification.
    /// </remarks>
    /// <param name="stream">The current stream.</param>
    /// <param name="kernel">The current kernel.</param>
    /// <param name="gridX">The number of work-groups in X.</param>
    /// <param name="gridY">The number of work-groups in Y.</param>
    /// <param name="gridZ">The number of work-groups in Z.</param>
    /// <param name="groupX">The work-group size in X.</param>
    /// <param name="groupY">The work-group size in Y.</param>
    /// <param name="groupZ">The work-group size in Z.</param>
    /// <param name="extentX">The launch extent in X.</param>
    /// <param name="extentY">The launch extent in Y.</param>
    /// <param name="extentZ">The launch extent in Z.</param>
    /// <returns>The error status.</returns>
    [MethodImpl(
        MethodImplOptions.AggressiveOptimization |
        MethodImplOptions.AggressiveInlining)]
    public unsafe CLError LaunchKernelWithStreamBinding3D(
        CLStream stream,
        CLKernel kernel,
        int gridX, int gridY, int gridZ,
        int groupX, int groupY, int groupZ,
        long extentX, long extentY, long extentZ)
    {
        var binding = stream.BindScoped();

        var (globalX, globalY, globalZ) = GetGlobalWorkSizes(
            kernel.NonUniformWorkGroups,
            gridX, gridY, gridZ,
            groupX, groupY, groupZ,
            extentX, extentY, extentZ);
        IntPtr* globalWorkSizes = stackalloc IntPtr[3];
        globalWorkSizes[0] = new IntPtr(globalX);
        globalWorkSizes[1] = new IntPtr(globalY);
        globalWorkSizes[2] = new IntPtr(globalZ);

        IntPtr* localWorkSizes = stackalloc IntPtr[3];
        localWorkSizes[0] = new IntPtr(groupX);
        localWorkSizes[1] = new IntPtr(groupY);
        localWorkSizes[2] = new IntPtr(groupZ);

        var result = LaunchKernelUnsafe(
            stream.CommandQueue,
            kernel.KernelPtr,
            3,
            null,
            globalWorkSizes,
            localWorkSizes);

        binding.Recover();
        return result;
    }

    /// <summary>
    /// Returns the global work sizes of all three dimensions of an implicitly grouped
    /// launch (see <see cref="GetGlobalWorkSize"/>).
    /// </summary>
    /// <param name="nonUniformWorkGroups">
    /// True if the kernel can be launched with non-uniform work-groups.
    /// </param>
    /// <param name="gridX">The number of work-groups in X.</param>
    /// <param name="gridY">The number of work-groups in Y.</param>
    /// <param name="gridZ">The number of work-groups in Z.</param>
    /// <param name="groupX">The work-group size in X.</param>
    /// <param name="groupY">The work-group size in Y.</param>
    /// <param name="groupZ">The work-group size in Z.</param>
    /// <param name="extentX">The launch extent in X.</param>
    /// <param name="extentY">The launch extent in Y.</param>
    /// <param name="extentZ">The launch extent in Z.</param>
    /// <returns>The global work sizes in X, Y and Z.</returns>
    internal static (long X, long Y, long Z) GetGlobalWorkSizes(
        bool nonUniformWorkGroups,
        int gridX, int gridY, int gridZ,
        int groupX, int groupY, int groupZ,
        long extentX, long extentY, long extentZ) =>
        (
            GetGlobalWorkSize(nonUniformWorkGroups, gridX, groupX, extentX),
            GetGlobalWorkSize(nonUniformWorkGroups, gridY, groupY, extentY),
            GetGlobalWorkSize(nonUniformWorkGroups, gridZ, groupZ, extentZ)
        );

    /// <summary>
    /// Returns the global work size of one dimension of an implicitly grouped launch:
    /// the extent with non-uniform work-groups, otherwise the extent rounded up to
    /// whole work-groups. Extents the rounded size does not cover fall back to it.
    /// </summary>
    /// <param name="nonUniformWorkGroups">
    /// True if the kernel can be launched with non-uniform work-groups.
    /// </param>
    /// <param name="grid">The number of work-groups.</param>
    /// <param name="group">The work-group size.</param>
    /// <param name="extent">The launch extent.</param>
    /// <returns>The global work size.</returns>
    internal static long GetGlobalWorkSize(
        bool nonUniformWorkGroups,
        int grid,
        int group,
        long extent)
    {
        long rounded = (long)grid * group;
        return nonUniformWorkGroups && extent > 0 && extent < rounded
            ? extent
            : rounded;
    }

    /// <summary>
    /// Launches the given kernel function.
    /// </summary>
    /// <typeparam name="THandler">
    /// The handler type to customize the launch process.
    /// </typeparam>
    /// <param name="stream">The current stream.</param>
    /// <param name="kernel">The current kernel.</param>
    /// <param name="kernelConfig">The current kernel configuration.</param>
    /// <returns>The error status.</returns>
    [MethodImpl(
        MethodImplOptions.AggressiveOptimization |
        MethodImplOptions.AggressiveInlining)]
    public unsafe CLError LaunchKernelWithStreamBinding<THandler>(
        CLStream stream,
        CLKernel kernel,
        in KernelConfig kernelConfig)
        where THandler : struct, ILaunchHandler
    {
        var binding = stream.BindScoped();
        var result = THandler.PreLaunchKernel(stream, kernel, kernelConfig);

        IntPtr* globalWorkSizes = stackalloc IntPtr[3];
        globalWorkSizes[0] = new IntPtr(kernelConfig.NumThreads);
        globalWorkSizes[1] = new IntPtr(1);
        globalWorkSizes[2] = new IntPtr(1);

        IntPtr* localWorkSizes = stackalloc IntPtr[3];
        localWorkSizes[0] = new IntPtr(kernelConfig.GroupSize);
        localWorkSizes[1] = new IntPtr(1);
        localWorkSizes[2] = new IntPtr(1);

        result |= LaunchKernelUnsafe(
            stream.CommandQueue,
            kernel.KernelPtr,
            3,
            null,
            globalWorkSizes,
            localWorkSizes);

        binding.Recover();
        return result;
    }

    /// <summary>
    /// Launches a kernel.
    /// </summary>
    /// <param name="queue">The queue.</param>
    /// <param name="kernel">The kernel to launch.</param>
    /// <param name="workDimensions">The general work dimensions.</param>
    /// <param name="workOffsets">All work offsets.</param>
    /// <param name="globalWorkSizes">All global work sizes.</param>
    /// <param name="localWorkSizes">All local work sizes.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError LaunchKernelUnsafe(
        IntPtr queue,
        IntPtr kernel,
        int workDimensions,
        IntPtr* workOffsets,
        IntPtr* globalWorkSizes,
        IntPtr* localWorkSizes)
    {
        CLException.ThrowIfFailed(EnqueueBarrier(queue));
        return clEnqueueNDRangeKernel(
            queue,
            kernel,
            workDimensions,
            workOffsets,
            globalWorkSizes,
            localWorkSizes,
            0,
            null,
            null);
    }

    /// <summary>
    /// Launches a kernel.
    /// </summary>
    /// <param name="queue">The queue.</param>
    /// <param name="kernel">The kernel to launch.</param>
    /// <param name="workDimensions">The general work dimensions.</param>
    /// <param name="workOffsets">All work offsets.</param>
    /// <param name="globalWorkSizes">All global work sizes.</param>
    /// <param name="localWorkSizes">All local work sizes.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError LaunchKernel(
        IntPtr queue,
        IntPtr kernel,
        int workDimensions,
        IntPtr[] workOffsets,
        IntPtr[] globalWorkSizes,
        IntPtr[] localWorkSizes)
    {
        fixed (IntPtr* workOffsetsPtr = &workOffsets[0])
        fixed (IntPtr* globalWorkSizesPtr = &globalWorkSizes[0])
        fixed (IntPtr* localWorkSizesPtr = &localWorkSizes[0])
        {
            return LaunchKernelUnsafe(
                queue,
                kernel,
                workDimensions,
                workOffsetsPtr,
                globalWorkSizesPtr,
                localWorkSizesPtr);
        }

    }

    /// <summary>
    /// Resolves kernel work-group information as typed structure value of type
    /// <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="kernel">The kernel.</param>
    /// <param name="device">The device.</param>
    /// <param name="type">The information type.</param>
    /// <returns>The resolved value.</returns>
    public T GetKernelWorkGroupInfo<T>(
        IntPtr kernel,
        IntPtr device,
        CLKernelWorkGroupInfoType type)
        where T : unmanaged
    {
        T value = default;
        CLException.ThrowIfFailed(clGetKernelWorkGroupInfo(
            kernel,
            device,
            type,
            new IntPtr(Interop.SizeOf<T>()),
            Unsafe.AsPointer(ref value),
            IntPtr.Zero));
        return value;
    }

    /// <summary>
    /// Resolves kernel work-group information as typed array of values of type
    /// <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="kernel">The kernel.</param>
    /// <param name="device">The device.</param>
    /// <param name="type">The information type.</param>
    /// <param name="elements">The desired elements.</param>
    public void GetKernelWorkGroupInfo<T>(
        IntPtr kernel,
        IntPtr device,
        CLKernelWorkGroupInfoType type,
        T[] elements)
        where T : unmanaged
    {
        fixed (T* ptr = &elements[0])
        {
            CLException.ThrowIfFailed(clGetKernelWorkGroupInfo(
                kernel,
                device,
                type,
                new IntPtr(Interop.SizeOf<T>() * elements.Length),
                ptr,
                IntPtr.Zero));
        }
    }

    #endregion

    #region Buffers

    /// <summary>
    /// Creates a new buffer.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="flags">The buffer flags.</param>
    /// <param name="size">The buffer size in bytes.</param>
    /// <param name="hostPointer">The host pointer to copy from (if any).</param>
    /// <param name="buffer">The created buffer.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError CreateBuffer(
        IntPtr context,
        CLBufferFlags flags,
        IntPtr size,
        IntPtr hostPointer,
        out IntPtr buffer)
    {
        buffer = clCreateBuffer(
            context,
            flags,
            size,
            hostPointer,
            out CLError errorStatus);
        return errorStatus;
    }

    /// <summary>
    /// Releases the given buffer.
    /// </summary>
    /// <param name="buffer">The buffer.</param>
    /// <returns>The error code.</returns>
    public CLError ReleaseBuffer(IntPtr buffer) =>
        clReleaseMemObject(buffer);

    /// <summary>
    /// Reads from a buffer into host memory.
    /// </summary>
    /// <param name="stream">
    /// The accelerator stream for asynchronous processing.
    /// </param>
    /// <param name="buffer">The source buffer to read from.</param>
    /// <param name="blockingRead">
    /// True, if the operation blocks until completion.
    /// </param>
    /// <param name="offset">The source offset in bytes.</param>
    /// <param name="size">The data size in bytes.</param>
    /// <param name="ptr">The target pointer in host memory.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError ReadBuffer(
        AcceleratorStream stream,
        IntPtr buffer,
        bool blockingRead,
        IntPtr offset,
        IntPtr size,
        IntPtr ptr)
    {
        var clStream = stream.AsNotNullCast<CLStream>();
        CLException.ThrowIfFailed(EnqueueBarrier(clStream.CommandQueue));
        return clEnqueueReadBuffer(
            clStream.CommandQueue,
            buffer,
            blockingRead,
            offset,
            size,
            ptr,
            0,
            null,
            null);
    }

    /// <summary>
    /// Writes to a buffer from host memory.
    /// </summary>
    /// <param name="stream">
    /// The accelerator stream for asynchronous processing.
    /// </param>
    /// <param name="buffer">The target buffer to write to.</param>
    /// <param name="blockingWrite">
    /// True, if the operation blocks until completion.
    /// </param>
    /// <param name="offset">The target offset in bytes.</param>
    /// <param name="size">The data size in bytes.</param>
    /// <param name="ptr">The source pointer in host memory.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError WriteBuffer(
        AcceleratorStream stream,
        IntPtr buffer,
        bool blockingWrite,
        IntPtr offset,
        IntPtr size,
        IntPtr ptr)
    {
        var clStream = stream.AsNotNullCast<CLStream>();
        CLException.ThrowIfFailed(EnqueueBarrier(clStream.CommandQueue));
        return clEnqueueWriteBuffer(
            clStream.CommandQueue,
            buffer,
            blockingWrite,
            offset,
            size,
            ptr,
            0,
            null,
            null);
    }

    /// <summary>
    /// Fills the given buffer with the specified pattern.
    /// </summary>
    /// <typeparam name="T">The data type used for filling.</typeparam>
    /// <param name="stream">
    /// The accelerator stream for asynchronous processing.
    /// </param>
    /// <param name="buffer">The target buffer to fill.</param>
    /// <param name="pattern">The pattern value used for filling.</param>
    /// <param name="offset">The target offset in bytes.</param>
    /// <param name="size">The size in bytes to fill.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError FillBuffer<T>(
        AcceleratorStream stream,
        IntPtr buffer,
        T pattern,
        IntPtr offset,
        IntPtr size)
        where T : unmanaged
    {
        var clStream = stream.AsNotNullCast<CLStream>();
        CLException.ThrowIfFailed(EnqueueBarrier(clStream.CommandQueue));

        // Request the event of the fill command although it is not needed: Apple's
        // OpenCL driver does not use the given pattern for fill commands that are
        // enqueued without an event and fills the buffer with unrelated bytes.
        IntPtr fillEvent;
        var errorStatus = clEnqueueFillBuffer(
            clStream.CommandQueue,
            buffer,
            Unsafe.AsPointer(ref pattern),
            new IntPtr(Interop.SizeOf<T>()),
            offset,
            size,
            0,
            null,
            &fillEvent);
        return errorStatus == CLError.CL_SUCCESS
            ? clReleaseEvent(fillEvent)
            : errorStatus;
    }

    /// <summary>
    /// Copies the contents of the source buffer into the target buffer.
    /// </summary>
    /// <param name="stream">
    /// The accelerator stream for asynchronous processing.
    /// </param>
    /// <param name="sourceBuffer">The source buffer.</param>
    /// <param name="targetBuffer">The target buffer.</param>
    /// <param name="sourceOffset">
    /// The source offset inside the source buffer.
    /// </param>
    /// <param name="targetOffset">
    /// The target offset inside the target buffer.
    /// </param>
    /// <param name="size">The size to copy in bytes.</param>
    /// <returns>The error code.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public CLError CopyBuffer(
        AcceleratorStream stream,
        IntPtr sourceBuffer,
        IntPtr targetBuffer,
        IntPtr sourceOffset,
        IntPtr targetOffset,
        IntPtr size)
    {
        var clStream = stream.AsNotNullCast<CLStream>();
        CLException.ThrowIfFailed(EnqueueBarrier(clStream.CommandQueue));
        return clEnqueueCopyBuffer(
            clStream.CommandQueue,
            sourceBuffer,
            targetBuffer,
            sourceOffset,
            targetOffset,
            size,
            0,
            null,
            null);
    }

    #endregion

    #region Events

    /// <summary>
    /// Releases the given event.
    /// </summary>
    /// <param name="event">The event.</param>
    /// <returns>The error code.</returns>
    internal CLError ReleaseEvent(IntPtr @event) => clReleaseEvent(@event);

    /// <summary>
    /// Waits on the given events to complete.
    /// </summary>
    /// <param name="events">The events to wait on.</param>
    /// <returns>The error code.</returns>
    internal CLError WaitForEvents(ReadOnlySpan<IntPtr> events)
    {
        fixed (IntPtr* eventsPtr = events)
            return clWaitForEvents(events.Length, eventsPtr);
    }

    #endregion

    #region Markers

    /// <summary>
    /// Enqueues a barrier command on the given command queue which waits for all
    /// previously enqueued commands to complete before it completes.
    ///
    /// This command blocks command execution, that is, any following commands
    /// enqueued after it do not execute until it completes.
    /// </summary>
    /// <param name="queue">The command queue.</param>
    /// <returns>The error code.</returns>
    internal CLError EnqueueBarrier(IntPtr queue) =>
        clEnqueueBarrierWithWaitList(queue, 0, null, null);

    /// <summary>
    /// Enqueues a barrier command on the given command queue which waits for the
    /// list of events to complete, or if the list is empty, waits for all previously
    /// enqueued commands to complete before it completes.
    ///
    /// This command blocks command execution, that is, any following commands
    /// enqueued after it do not execute until it completes.
    /// </summary>
    /// <param name="queue">The command queue.</param>
    /// <param name="waitEvents">The events to wait on.</param>
    /// <param name="resultEvent">The returned event object.</param>
    /// <returns>The error code.</returns>
    internal CLError EnqueueBarrierWithWaitList(
        IntPtr queue,
        IntPtr[] waitEvents,
        IntPtr* resultEvent)
    {
        fixed (IntPtr* waitEventsPtr = waitEvents)
        {
            var errorStatus =
                clEnqueueBarrierWithWaitList(
                    queue,
                    waitEvents?.Length ?? 0,
                    waitEventsPtr,
                    resultEvent);
            return errorStatus;
        }
    }

    /// <summary>
    /// Returns profiling information for the command associated with event,
    /// if profiling is enabled.
    /// </summary>
    /// <param name="event">The event object.</param>
    /// <param name="param_name">The information to query.</param>
    /// <param name="param_value_size">The size in bytes of parameter value.</param>
    /// <param name="param_value">
    /// Pointer to memory where the result being queried is returned.
    /// </param>
    /// <returns>The error code.</returns>
    internal CLError GetEventInfo(
        IntPtr @event,
        CLEventInfo param_name,
        IntPtr param_value_size,
        void* param_value) =>
        clGetEventInfo(@event, param_name, param_value_size, param_value, IntPtr.Zero);

    #endregion

    #region Profiling

    /// <summary>
    /// Returns profiling information for the command associated with event,
    /// if profiling is enabled.
    /// </summary>
    /// <param name="event">The event object.</param>
    /// <param name="profilingInfo">The profiling command to query.</param>
    /// <param name="nanoseconds">The time counter in nanoseconds.</param>
    /// <returns>The error code.</returns>
    internal CLError GetEventProfilingInfo(
        IntPtr @event,
        CLProfilingInfo profilingInfo,
        out ulong nanoseconds)
    {
        nanoseconds = default;
        return clGetEventProfilingInfo(
            @event,
            profilingInfo,
            new IntPtr(Interop.SizeOf<ulong>()),
            Unsafe.AsPointer(ref nanoseconds),
            IntPtr.Zero);
    }

    #endregion
}

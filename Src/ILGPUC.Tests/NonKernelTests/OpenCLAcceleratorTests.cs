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
using ILGPU.Runtime.OpenCL;
using System;
using System.Collections.Generic;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Creates accelerators directly on every OpenCL device of this machine, including
/// the devices that the default context does not register, and checks the runtime
/// paths that do not depend on a compiled kernel.
/// </summary>
public sealed class OpenCLAcceleratorTests(ITestOutputHelper output)
{
    /// <summary>
    /// Creates a context with every OpenCL device of this machine, or skips the
    /// test if there is none.
    /// </summary>
    private static Context CreateContext()
    {
        Skip.IfNot(CLAPI.CurrentAPI.IsSupported, "No OpenCL runtime is installed");
        var context = Context.Create(builder => builder.OpenCL(_ => true));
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
    /// the device instance of the test context.
    /// </summary>
    private static CLAccelerator CreateAccelerator(Context context, CLDevice device)
    {
        if (!device.Capabilities.GenericAddressSpace)
        {
            var setCapabilities = typeof(Device).GetMethod(
                "SetCapabilities",
                BindingFlags.Instance | BindingFlags.NonPublic)!;
            setCapabilities.Invoke(
                device,
                [device.Capabilities with { GenericAddressSpace = true }]);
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
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLKernelRequirementTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies that OpenCL kernels require the OpenCL C version they are compiled for,
/// so that devices of older OpenCL C versions skip them instead of failing to build
/// them.
/// </summary>
public sealed class OpenCLKernelRequirementTests
{
    private static CLAcceleratorCapabilities DeviceOf(int major, int minor) =>
        new() { CVersion = new CLCVersion(major, minor) };

    private static CLAcceleratorCapabilities KernelOf(int major, int minor) =>
        new() { CVersion = new CLCVersion(major, minor) };

    [Theory]
    [InlineData(1, 2, 1, 2)]
    [InlineData(2, 0, 1, 2)]
    [InlineData(3, 0, 1, 2)]
    [InlineData(3, 0, 2, 0)]
    public void KernelOfTheSameOrAnOlderVersion_IsCompatible(
        int deviceMajor,
        int deviceMinor,
        int kernelMajor,
        int kernelMinor)
    {
        var device = DeviceOf(deviceMajor, deviceMinor);
        var kernel = KernelOf(kernelMajor, kernelMinor);

        Assert.True(device.IsCompatible(kernel));
        device.CheckCompatibility(kernel);
    }

    [Theory]
    [InlineData(1, 2, 2, 0)]
    [InlineData(2, 0, 3, 0)]
    [InlineData(1, 1, 1, 2)]
    public void KernelOfANewerVersion_IsIncompatibleAndNamesTheVersions(
        int deviceMajor,
        int deviceMinor,
        int kernelMajor,
        int kernelMinor)
    {
        var device = DeviceOf(deviceMajor, deviceMinor);
        var kernel = KernelOf(kernelMajor, kernelMinor);

        Assert.False(device.IsCompatible(kernel));
        var exception = Assert.Throws<CapabilityNotSupportedException>(
            () => device.CheckCompatibility(kernel));
        Assert.Equal(
            $"Kernel requires OpenCL C {kernelMajor}.{kernelMinor} which is not " +
            "available on this device (OpenCL C " +
            $"{deviceMajor}.{deviceMinor}).",
            exception.Message);
    }

    /// <summary>
    /// Kernels without a version (such as capabilities created by user code before
    /// the version existed) require none.
    /// </summary>
    [Fact]
    public void KernelWithoutAVersion_IsCompatible()
    {
        var device = DeviceOf(1, 2);
        Assert.True(device.IsCompatible(new CLAcceleratorCapabilities()));
    }

    /// <summary>
    /// A compiled kernel requires the version it was compiled for, which the
    /// accelerator passes to <c>-cl-std</c> when it builds the kernel.
    /// </summary>
    [Fact]
    public void CompiledKernel_RequiresItsVersion()
    {
        var compiledKernel = new CLCompiledKernel(
            Guid.NewGuid(),
            "Kernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            CLCVersion.CL20,
            "kernel void Kernel() { }");

        var required = Assert.IsType<CLAcceleratorCapabilities>(
            compiledKernel.RequiredCapabilities);
        Assert.Equal(CLCVersion.CL20, required.CVersion);
        Assert.False(DeviceOf(1, 2).IsCompatible(required));
    }

    /// <summary>
    /// Every OpenCL device offers the OpenCL C version it builds kernels with.
    /// </summary>
    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    [Trait("Category", "Execution")]
    public void Devices_OfferTheVersionTheyBuildKernelsWith()
    {
        Skip.IfNot(
            Availability.IsRuntimeAvailable(BackendType.OpenCL),
            "No OpenCL runtime or device is available on this machine");
        var devices = CLDevice.GetDevices(_ => true);

        foreach (CLDevice device in devices)
            Assert.Equal(device.CLStdVersion, device.Capabilities.CVersion);
    }
}

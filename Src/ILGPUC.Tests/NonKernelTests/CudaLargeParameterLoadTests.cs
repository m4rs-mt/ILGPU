// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaLargeParameterLoadTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// The check of the Cuda runtime that kernels with more than 4 KB of parameters
/// only load on devices of compute capability 7.0 or later with a driver of
/// Cuda 12.1 or later, run with simulated devices and drivers.
/// </summary>
public sealed class CudaLargeParameterLoadTests
{
    /// <summary>
    /// A compiled kernel that reports a parameter size.
    /// </summary>
    private sealed class TestKernel(int? largeParameterBytes) :
        CudaCompiledKernel(
            Guid.NewGuid(),
            "testKernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            CudaArchitecture.SM_50,
            CudaInstructionSet.ISA_50)
    {
        public override int? LargeParameterBytes => largeParameterBytes;
    }

    private static CudaDriverVersion Driver(int major, int minor) =>
        CudaDriverVersion.FromMajorMinor(major, minor);

    private static void Verify(
        int? bytes,
        AcceleratorArchitecture? architecture,
        CudaDriverVersion driver) =>
        CudaAccelerator.VerifyLargeParameters(
            new TestKernel(bytes),
            "Test GPU",
            architecture,
            driver);

    /// <summary>
    /// Kernels within the 4 KB that every device supports load everywhere.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(4096)]
    public void KernelsWithin4KB_LoadOnOldDevices(int? bytes) =>
        Verify(bytes, CudaArchitecture.SM_61, Driver(11, 8));

    /// <summary>
    /// Volta or newer devices with a Cuda 12.1 or later driver load kernels with
    /// up to 32,764 bytes of parameters.
    /// </summary>
    [Theory]
    [InlineData(7, 0, 12, 1)]
    [InlineData(8, 6, 12, 4)]
    [InlineData(12, 1, 13, 0)]
    public void LargeKernels_LoadOnVoltaWithCuda121(
        int major,
        int minor,
        int driverMajor,
        int driverMinor)
    {
        Verify(
            8192,
            new AcceleratorArchitecture(major, minor),
            Driver(driverMajor, driverMinor));
        Verify(
            32764,
            new AcceleratorArchitecture(major, minor),
            Driver(driverMajor, driverMinor));
    }

    /// <summary>
    /// Devices older than Volta cannot load large kernels, and the exception names
    /// the parameter size, the device and the driver.
    /// </summary>
    [Fact]
    public void LargeKernels_PreVolta_Throw()
    {
        var exception = Assert.Throws<CapabilityNotSupportedException>(
            () => Verify(8192, CudaArchitecture.SM_61, Driver(12, 4)));
        Assert.Contains("8192 bytes", exception.Message);
        Assert.Contains("'Test GPU'", exception.Message);
        Assert.Contains("compute capability 6.1", exception.Message);
        Assert.Contains("driver version 12.4", exception.Message);
        Assert.Contains("compute capability 7.0", exception.Message);
        Assert.Contains("Cuda 12.1", exception.Message);
    }

    /// <summary>
    /// The limit of 4096 bytes is inclusive: one byte more already needs a Volta or
    /// newer device and a Cuda 12.1 or later driver.
    /// </summary>
    [Fact]
    public void KernelsJustAbove4KB_PreVolta_Throw()
    {
        Verify(4096, CudaArchitecture.SM_61, Driver(11, 8));
        var exception = Assert.Throws<CapabilityNotSupportedException>(
            () => Verify(4097, CudaArchitecture.SM_61, Driver(11, 8)));
        Assert.Contains("4097 bytes", exception.Message);
    }

    /// <summary>
    /// Drivers older than Cuda 12.1 cannot load large kernels, even on Volta or
    /// newer devices.
    /// </summary>
    [Theory]
    [InlineData(12, 0)]
    [InlineData(11, 8)]
    public void LargeKernels_OldDriver_Throw(int driverMajor, int driverMinor)
    {
        var exception = Assert.Throws<CapabilityNotSupportedException>(
            () => Verify(
                8192,
                CudaArchitecture.SM_80,
                Driver(driverMajor, driverMinor)));
        Assert.Contains("8192 bytes", exception.Message);
        Assert.Contains("'Test GPU'", exception.Message);
        Assert.Contains($"driver version {driverMajor}.{driverMinor}", exception.Message);
    }

    /// <summary>
    /// A device of unknown architecture cannot be shown to support large kernels.
    /// </summary>
    [Fact]
    public void LargeKernels_UnknownArchitecture_Throw() =>
        Assert.Throws<CapabilityNotSupportedException>(
            () => Verify(8192, null, Driver(13, 0)));
}

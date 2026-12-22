// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CpuSimdWidthTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Loads CPU kernels compiled for a SIMD width onto CPU accelerators with the same
/// and with another vector width.
/// </summary>
public sealed class CpuSimdWidthTests
{
    private static CPUCompiledKernel CreateKernel(int simdWidth) =>
        new(
            Guid.NewGuid(),
            "WidthKernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            simdWidth,
            "KernelClass");

    private static Accelerator CreateAccelerator(Context context) =>
        context.GetPreferredDevice(preferCPU: true).CreateAccelerator(context);

    [Theory]
    [InlineData(16, 8)]
    [InlineData(8, 32)]
    [InlineData(32, 8)]
    public void LoadKernel_WithOtherSimdWidth_Throws(int deviceWidth, int kernelWidth)
    {
        using var context = Context.Create(builder => builder.CPU(deviceWidth));
        using var accelerator = CreateAccelerator(context);

        var exception = Assert.Throws<CapabilityNotSupportedException>(
            () => accelerator.LoadCompiledKernel(CreateKernel(kernelWidth)));

        Assert.Contains("WidthKernel", exception.Message, StringComparison.Ordinal);
        Assert.Contains(
            $"SIMD width of {kernelWidth}",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"{deviceWidth} lanes",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"--simd-width {deviceWidth}",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(16)]
    [InlineData(32)]
    public void LoadKernel_WithMatchingSimdWidth_Loads(int width)
    {
        using var context = Context.Create(builder => builder.CPU(width));
        using var accelerator = CreateAccelerator(context);

        var kernel = accelerator.LoadCompiledKernel(CreateKernel(width));

        Assert.IsType<CPUKernel>(kernel);
    }

    [Fact]
    public void LoadKernel_OnDefaultDevice_AcceptsDefaultSimdWidth()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateAccelerator(context);
        Assert.Equal(
            CPUDevice.DefaultVectorWidth,
            ((CPUDevice)accelerator.Device).VectorWidth);

        var kernel = accelerator.LoadCompiledKernel(
            CreateKernel(CPUDevice.DefaultVectorWidth));

        Assert.IsType<CPUKernel>(kernel);
    }

    [Fact]
    public void LoadKernel_OnDefaultDevice_RejectsOtherSimdWidth()
    {
        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = CreateAccelerator(context);

        Assert.Throws<CapabilityNotSupportedException>(
            () => accelerator.LoadCompiledKernel(CreateKernel(4)));
    }
}

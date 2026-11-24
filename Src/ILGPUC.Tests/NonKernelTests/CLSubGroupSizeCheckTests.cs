// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CLSubGroupSizeCheckTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests of the sub-group size check that OpenCL accelerators apply to compiled
/// kernels when they load them, with the sub-group sizes devices may report. The
/// query of the sub-group size needs an OpenCL device.
/// </summary>
public sealed class CLSubGroupSizeCheckTests
{
    /// <summary>
    /// A compiled kernel as ILGPUC emits it for the given target.
    /// </summary>
    private sealed class FakeKernel(int required, int min) : CLCompiledKernel(
        Guid.NewGuid(),
        "FakeKernel",
        CompiledKernelType.Auto,
        CompiledKernelSharedMemoryMode.Static,
        CLCVersion.CL20)
    {
        public override int RequiredSubGroupSize => required;

        public override int MinSubGroupSize => min;
    }

    private static readonly FakeKernel IntelKernel = new(16, 0);
    private static readonly FakeKernel AmdKernel = new(64, 0);
    private static readonly FakeKernel GenericKernel = new(0, 8);
    private static readonly FakeKernel PlainKernel = new(0, 0);

    [Fact]
    public void IntelKernels_LoadInSubGroupsOf16() =>
        IntelKernel.VerifySubGroupSize(16);

    /// <summary>
    /// Intel GPUs run kernels in sub-groups of 8, 16 or 32 lanes.
    /// </summary>
    [Theory]
    [InlineData(8)]
    [InlineData(32)]
    public void IntelKernels_RejectOtherSubGroupSizes(int subGroupSize)
    {
        var exception = Assert.Throws<CLException>(
            () => IntelKernel.VerifySubGroupSize(subGroupSize));
        Assert.Contains("'FakeKernel'", exception.Message, StringComparison.Ordinal);
        Assert.Contains(
            "compiled for sub-groups of 16 work-items",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"runs it in sub-groups of {subGroupSize} work-items",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AmdKernels_LoadInWavefrontsOf64() =>
        AmdKernel.VerifySubGroupSize(64);

    /// <summary>
    /// AMD RDNA GPUs run OpenCL kernels in wavefronts of 32 lanes.
    /// </summary>
    [Fact]
    public void AmdKernels_RejectWavefrontsOf32()
    {
        var exception = Assert.Throws<CLException>(
            () => AmdKernel.VerifySubGroupSize(32));
        Assert.Contains(
            "compiled for sub-groups of 64 work-items",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(32)]
    [InlineData(64)]
    public void GenericKernels_LoadInSubGroupsOfAtLeast8(int subGroupSize) =>
        GenericKernel.VerifySubGroupSize(subGroupSize);

    /// <summary>
    /// OpenCL CPU runtimes and some mobile GPUs run kernels in sub-groups of fewer
    /// than 8 lanes.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void GenericKernels_RejectSubGroupsOfFewerThan8(int subGroupSize)
    {
        var exception = Assert.Throws<CLException>(
            () => GenericKernel.VerifySubGroupSize(subGroupSize));
        Assert.Contains(
            "requires sub-groups of at least 8 work-items",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"runs it in sub-groups of {subGroupSize} work-items",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A kernel that depends on the sub-group size cannot be verified on a device
    /// that does not report it.
    /// </summary>
    [Fact]
    public void SubGroupKernels_RejectUnknownSubGroupSizes()
    {
        foreach (var kernel in new[] { IntelKernel, AmdKernel, GenericKernel })
        {
            Assert.True(kernel.DependsOnSubGroupSize);
            var exception = Assert.Throws<CLException>(
                () => kernel.VerifySubGroupSize(null));
            Assert.Contains(
                "does not report",
                exception.Message,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Kernels without sub-group functions, and kernels compiled before the check,
    /// do not depend on the sub-group size.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(32)]
    public void PlainKernels_LoadWithEverySubGroupSize(int? subGroupSize)
    {
        Assert.False(PlainKernel.DependsOnSubGroupSize);
        PlainKernel.VerifySubGroupSize(subGroupSize);
    }
}

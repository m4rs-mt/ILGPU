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

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests of the sub-group size checks that OpenCL accelerators apply to compiled
/// kernels when they load them, with the answers drivers may give: the sub-group
/// sizes of the device (CL_DEVICE_SUB_GROUP_SIZES_INTEL), the size the driver
/// compiled a kernel for on request (CL_KERNEL_COMPILE_SUB_GROUP_SIZE_INTEL) and the
/// size it runs the kernel in (CL_KERNEL_MAX_SUB_GROUP_SIZE_FOR_NDRANGE). The driver
/// queries themselves need an OpenCL device.
/// </summary>
public sealed class CLSubGroupSizeCheckTests
{
    /// <summary>
    /// A compiled kernel as ILGPUC emits it for the given target.
    /// </summary>
    private sealed class FakeKernel(int required, int min, bool pins) : CLCompiledKernel(
        Guid.NewGuid(),
        "FakeKernel",
        CompiledKernelType.Auto,
        CompiledKernelSharedMemoryMode.Static,
        CLCVersion.CL20)
    {
        public override int RequiredSubGroupSize => required;

        public override bool PinsSubGroupSize => pins;

        public override int MinSubGroupSize => min;
    }

    private static readonly FakeKernel IntelKernel = new(16, 0, pins: true);
    private static readonly FakeKernel AmdKernel = new(64, 0, pins: false);
    private static readonly FakeKernel Amd32Kernel = new(32, 0, pins: false);
    private static readonly FakeKernel GenericKernel = new(0, 8, pins: false);
    private static readonly FakeKernel PlainKernel = new(0, 0, pins: false);

    private static CLSubGroupSizeException AssertRejected(
        Action check,
        CLSubGroupSizeError error)
    {
        var exception = Assert.Throws<CLSubGroupSizeException>(check);
        Assert.Equal(error, exception.Error);
        Assert.Equal("FakeKernel", exception.KernelName);
        Assert.Contains("'FakeKernel'", exception.Message, StringComparison.Ordinal);
        return exception;
    }

    #region Device sizes

    /// <summary>
    /// Every Intel GPU supports sub-groups of 16 lanes: Xe-LP, Xe-HPG and Xe-LPG
    /// support 8, 16 and 32, Xe-HPC and Xe2 16 and 32.
    /// </summary>
    [Theory]
    [InlineData(new[] { 8, 16, 32 })]
    [InlineData(new[] { 16, 32 })]
    public void IntelKernels_LoadOnDevicesWithSubGroupsOf16(int[] sizes) =>
        IntelKernel.VerifyDeviceSubGroupSizes([.. sizes]);

    /// <summary>
    /// A device without sub-groups of the size a kernel was compiled for rejects
    /// the kernel before the driver builds it.
    /// </summary>
    [Theory]
    [InlineData(16, new[] { 8, 32 })]
    [InlineData(64, new[] { 8, 16, 32 })]
    [InlineData(32, new[] { 8, 16 })]
    public void KernelsOfAKnownSize_RejectDevicesWithoutIt(int required, int[] sizes)
    {
        var kernel = new FakeKernel(required, 0, pins: required == 16);
        var exception = AssertRejected(
            () => kernel.VerifyDeviceSubGroupSizes([.. sizes]),
            CLSubGroupSizeError.SizeNotSupportedByDevice);
        Assert.Equal(required, exception.KernelSubGroupSize);
        Assert.Null(exception.DeviceSubGroupSize);
        Assert.Equal(sizes, exception.SupportedSubGroupSizes.ToArray());
        Assert.Contains(
            $"compiled for sub-groups of {required} work-items",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"supports only sub-groups of {string.Join(", ", sizes)} work-items",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "--opencl-target source",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Devices that do not report their sub-group sizes, and kernels that do not
    /// depend on one size, are checked when the kernel is loaded.
    /// </summary>
    [Fact]
    public void DeviceSizes_AreOnlyCheckedIfKnownAndRequired()
    {
        var kernels = new[] { IntelKernel, AmdKernel, GenericKernel, PlainKernel };
        foreach (var kernel in kernels)
        {
            kernel.VerifyDeviceSubGroupSizes([]);
            kernel.VerifyDeviceSubGroupSizes(default);
        }
        GenericKernel.VerifyDeviceSubGroupSizes([4]);
        PlainKernel.VerifyDeviceSubGroupSizes([4]);
    }

    #endregion

    #region Requested size

    /// <summary>
    /// The driver reports the size an Intel kernel requests if it kept the request.
    /// </summary>
    [Theory]
    [InlineData(16)]
    [InlineData(null)]
    public void IntelKernels_LoadIfTheDriverKeptTheRequest(int? compileSize) =>
        IntelKernel.VerifySubGroupSize(16, compileSize);

    /// <summary>
    /// A driver that reports no or another required size did not compile the kernel
    /// for the requested size: the kernel may then run in sub-groups of another size
    /// for some group sizes.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(32)]
    public void IntelKernels_RejectADriverThatDidNotKeepTheRequest(int compileSize)
    {
        var exception = AssertRejected(
            () => IntelKernel.VerifySubGroupSize(16, compileSize),
            CLSubGroupSizeError.RequestNotKept);
        Assert.Equal(16, exception.KernelSubGroupSize);
        Assert.Equal(compileSize, exception.DeviceSubGroupSize);
        Assert.Contains(
            $"reports {compileSize} as its required sub-group size",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Kernels that do not request their size are not checked for a request.
    /// </summary>
    [Fact]
    public void KernelsWithoutARequest_IgnoreTheRequiredSizeOfTheDriver()
    {
        AmdKernel.VerifySubGroupSize(64, 0);
        AmdKernel.VerifySubGroupSize(64, 16);
        GenericKernel.VerifySubGroupSize(16, 0);
    }

    #endregion

    #region Sub-group size

    /// <summary>
    /// Intel GPUs run kernels in sub-groups of 8, 16 or 32 lanes.
    /// </summary>
    [Theory]
    [InlineData(8)]
    [InlineData(32)]
    public void IntelKernels_RejectOtherSubGroupSizes(int subGroupSize)
    {
        var exception = AssertRejected(
            () => IntelKernel.VerifySubGroupSize(subGroupSize, 16),
            CLSubGroupSizeError.DifferentSize);
        Assert.Equal(16, exception.KernelSubGroupSize);
        Assert.Equal(subGroupSize, exception.DeviceSubGroupSize);
        Assert.Contains(
            "compiled for sub-groups of 16 work-items",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"runs it in sub-groups of {subGroupSize} work-items",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "--opencl-target source",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AmdKernels_LoadInWavefrontsOfTheirSize()
    {
        AmdKernel.VerifySubGroupSize(64);
        Amd32Kernel.VerifySubGroupSize(32);
    }

    /// <summary>
    /// AMD RDNA GPUs run OpenCL kernels in wavefronts of 32 lanes by default, GCN
    /// and CDNA GPUs in wavefronts of 64 lanes.
    /// </summary>
    [Fact]
    public void AmdKernels_RejectWavefrontsOfTheOtherSize()
    {
        var exception = AssertRejected(
            () => AmdKernel.VerifySubGroupSize(32),
            CLSubGroupSizeError.DifferentSize);
        AssertRejected(
            () => Amd32Kernel.VerifySubGroupSize(64),
            CLSubGroupSizeError.DifferentSize);

        // The message names the target of every sub-group size
        Assert.Contains(
            "--opencl-target intel: 16, amd32: 32, amd: 64 work-items",
            exception.Message,
            StringComparison.Ordinal);

        // The generic target shuffles with the Khronos shuffle built-ins, which
        // need extensions beyond cl_khr_subgroups
        Assert.Contains(
            "kernels of the generic target that shuffle also require the " +
                "cl_khr_subgroup_shuffle and cl_khr_subgroup_shuffle_relative " +
                "extensions",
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
        var exception = AssertRejected(
            () => GenericKernel.VerifySubGroupSize(subGroupSize),
            CLSubGroupSizeError.SizeTooSmall);
        Assert.Equal(8, exception.KernelSubGroupSize);
        Assert.Equal(subGroupSize, exception.DeviceSubGroupSize);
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
            var exception = Assert.Throws<CLSubGroupSizeException>(
                () => kernel.VerifySubGroupSize(null));
            Assert.Equal(CLSubGroupSizeError.UnknownSize, exception.Error);
            Assert.Null(exception.DeviceSubGroupSize);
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
    [InlineData(null, null)]
    [InlineData(1, 0)]
    [InlineData(4, null)]
    [InlineData(32, 16)]
    public void PlainKernels_LoadWithEverySubGroupSize(
        int? subGroupSize,
        int? compileSize)
    {
        Assert.False(PlainKernel.DependsOnSubGroupSize);
        Assert.False(PlainKernel.PinsSubGroupSize);
        PlainKernel.VerifySubGroupSize(subGroupSize, compileSize);
    }

    #endregion

    #region Loaded kernels

    /// <summary>
    /// Answers the sub-group queries of the accelerator for a loaded kernel and
    /// records which of them the kernel check asks for.
    /// </summary>
    private sealed class DriverAnswers(int? maxSize, int? compileSize)
    {
        public List<CLKernelSubGroupInfoType> Queries { get; } = [];

        public int? Get(CLKernelSubGroupInfoType type)
        {
            Queries.Add(type);
            return type switch
            {
                CLKernelSubGroupInfoType.CL_KERNEL_MAX_SUB_GROUP_SIZE_FOR_NDRANGE_KHR =>
                    maxSize,
                CLKernelSubGroupInfoType.CL_KERNEL_COMPILE_SUB_GROUP_SIZE_INTEL =>
                    compileSize,
                _ => throw new InvalidOperationException(type.ToString()),
            };
        }
    }

    /// <summary>
    /// The accelerator hands the queries of the driver to the kernel check, which
    /// only asks for the required size of kernels that request one.
    /// </summary>
    [Fact]
    public void LoadedKernels_AreCheckedWithTheQueriesTheyNeed()
    {
        var intel = new DriverAnswers(16, 16);
        IntelKernel.VerifyLoadedSubGroupSize(intel.Get);
        Assert.Equal(
            [
                CLKernelSubGroupInfoType.CL_KERNEL_MAX_SUB_GROUP_SIZE_FOR_NDRANGE_KHR,
                CLKernelSubGroupInfoType.CL_KERNEL_COMPILE_SUB_GROUP_SIZE_INTEL,
            ],
            intel.Queries);

        foreach (var (kernel, size) in new[] { (AmdKernel, 64), (GenericKernel, 32) })
        {
            var answers = new DriverAnswers(size, 0);
            kernel.VerifyLoadedSubGroupSize(answers.Get);
            Assert.Equal(
                [CLKernelSubGroupInfoType.CL_KERNEL_MAX_SUB_GROUP_SIZE_FOR_NDRANGE_KHR],
                answers.Queries);
        }
    }

    /// <summary>
    /// Kernels without a dependency on the sub-group size do not query the driver.
    /// </summary>
    [Fact]
    public void LoadedPlainKernels_DoNotQueryTheDriver()
    {
        var answers = new DriverAnswers(1, 0);
        PlainKernel.VerifyLoadedSubGroupSize(answers.Get);
        Assert.Empty(answers.Queries);
        Assert.Throws<ArgumentNullException>(
            () => IntelKernel.VerifyLoadedSubGroupSize(null!));
    }

    /// <summary>
    /// The answers of the driver are rejected like the values the kernel is verified
    /// with directly.
    /// </summary>
    [Theory]
    [InlineData(nameof(IntelKernel), 16, 8, CLSubGroupSizeError.RequestNotKept)]
    [InlineData(nameof(IntelKernel), 32, 16, CLSubGroupSizeError.DifferentSize)]
    [InlineData(nameof(IntelKernel), null, 16, CLSubGroupSizeError.UnknownSize)]
    [InlineData(nameof(AmdKernel), 32, null, CLSubGroupSizeError.DifferentSize)]
    [InlineData(nameof(GenericKernel), 4, null, CLSubGroupSizeError.SizeTooSmall)]
    [InlineData(nameof(GenericKernel), null, null, CLSubGroupSizeError.UnknownSize)]
    public void LoadedKernels_RejectTheAnswersOfTheDriver(
        string kernelName,
        int? maxSize,
        int? compileSize,
        CLSubGroupSizeError error)
    {
        var kernel = kernelName switch
        {
            nameof(IntelKernel) => IntelKernel,
            nameof(AmdKernel) => AmdKernel,
            _ => GenericKernel,
        };
        var answers = new DriverAnswers(maxSize, compileSize);
        AssertRejected(() => kernel.VerifyLoadedSubGroupSize(answers.Get), error);
    }

    #endregion

    #region Exception and capabilities

    /// <summary>
    /// The rejection is an accelerator exception of OpenCL, which the accelerator
    /// catches when it loads all kernels: the kernel is skipped and the other
    /// kernels stay usable.
    /// </summary>
    [Fact]
    public void Rejections_AreAcceleratorExceptionsOfOpenCL()
    {
        var exception = Assert.Throws<CLSubGroupSizeException>(
            () => AmdKernel.VerifySubGroupSize(32));
        Assert.IsAssignableFrom<AcceleratorException>(exception);
        Assert.Equal(AcceleratorType.OpenCL, exception.AcceleratorType);
        Assert.Empty(exception.SupportedSubGroupSizes);
        Assert.Empty(new CLSubGroupSizeException().SupportedSubGroupSizes);
    }

    /// <summary>
    /// Shuffle kernels of the AMD target load only on devices with both Khronos
    /// shuffle extensions.
    /// </summary>
    [Fact]
    public void SubGroupShuffles_RequireBothShuffleExtensions()
    {
        var kernel = new CLAcceleratorCapabilities
        {
            SubGroups = true,
            SubGroupShuffles = true,
        };
        var subGroupsOnly = new CLAcceleratorCapabilities { SubGroups = true };
        var withShuffles = subGroupsOnly with { SubGroupShuffles = true };

        Assert.False(subGroupsOnly.IsCompatible(kernel));
        var exception = Assert.Throws<CapabilityNotSupportedException>(
            () => subGroupsOnly.CheckCompatibility(kernel));
        Assert.Contains(
            "'SubGroupShuffles'",
            exception.Message,
            StringComparison.Ordinal);

        Assert.True(withShuffles.IsCompatible(kernel));
        withShuffles.CheckCompatibility(kernel);
        Assert.True(withShuffles.IsCompatible(subGroupsOnly));
        Assert.Equal(
            new[] { "cl_khr_subgroup_shuffle", "cl_khr_subgroup_shuffle_relative" },
            kernel.Extensions.ToArray());
    }

    /// <summary>
    /// Shuffle kernels of the Intel target load only on devices with
    /// cl_intel_subgroups, which the Khronos shuffle extensions do not replace.
    /// </summary>
    [Fact]
    public void IntelSubGroupShuffles_RequireTheIntelSubGroupExtension()
    {
        var kernel = new CLAcceleratorCapabilities
        {
            SubGroups = true,
            IntelSubGroupShuffles = true,
        };
        var khronosShuffles = new CLAcceleratorCapabilities
        {
            SubGroups = true,
            SubGroupShuffles = true,
        };
        var intelShuffles = khronosShuffles with { IntelSubGroupShuffles = true };

        Assert.False(khronosShuffles.IsCompatible(kernel));
        var exception = Assert.Throws<CapabilityNotSupportedException>(
            () => khronosShuffles.CheckCompatibility(kernel));
        Assert.Contains(
            "'IntelSubGroupShuffles'",
            exception.Message,
            StringComparison.Ordinal);

        Assert.True(intelShuffles.IsCompatible(kernel));
        intelShuffles.CheckCompatibility(kernel);
        Assert.True(intelShuffles.IsCompatible(khronosShuffles));
        Assert.Equal(new[] { "cl_intel_subgroups" }, kernel.Extensions.ToArray());
    }

    /// <summary>
    /// The rejections that advise the generic target say that its shuffle kernels
    /// also need the Khronos shuffle extensions, which not every device with
    /// sub-groups provides, and no longer name cl_intel_subgroups, which the generic
    /// target does not use.
    /// </summary>
    [Fact]
    public void GenericTargetAdvice_NamesTheKhronosShuffleExtensions()
    {
        var differentSize = AssertRejected(
            () => AmdKernel.VerifySubGroupSize(32),
            CLSubGroupSizeError.DifferentSize);
        var notSupported = AssertRejected(
            () => AmdKernel.VerifyDeviceSubGroupSizes([8, 16, 32]),
            CLSubGroupSizeError.SizeNotSupportedByDevice);
        var requestNotKept = AssertRejected(
            () => IntelKernel.VerifySubGroupSize(16, 0),
            CLSubGroupSizeError.RequestNotKept);
        foreach (var exception in new[] { differentSize, notSupported, requestNotKept })
        {
            Assert.Contains(
                "--opencl-target source",
                exception.Message,
                StringComparison.Ordinal);
            Assert.Contains(
                "that shuffle also require the cl_khr_subgroup_shuffle and " +
                    "cl_khr_subgroup_shuffle_relative extensions",
                exception.Message,
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                "cl_intel_subgroups",
                exception.Message,
                StringComparison.Ordinal);
        }
    }

    #endregion
}

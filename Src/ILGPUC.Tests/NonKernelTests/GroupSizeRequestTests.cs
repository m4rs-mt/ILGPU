// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupSizeRequestTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Pins <see cref="GroupSizeRequest"/> and the routine that fits it to the limits of
/// a loaded kernel inside the launch: the largest valid size up to the preferred size
/// (or the automatic size) and the maximum, never below the minimum, and no size at
/// all (0) when no valid size lies between the minimum and the maximum.
/// </summary>
public sealed class GroupSizeRequestTests
{
    [Fact]
    public void AutomaticRequest_HasOneForm()
    {
        var forms = new[]
        {
            default,
            new GroupSizeRequest(),
            new GroupSizeRequest(0),
            new GroupSizeRequest(0, 1, GroupSizeMultiple.Any),
        };
        foreach (var form in forms)
        {
            Assert.Equal(forms[0], form);
            Assert.Equal(forms[0].GetHashCode(), form.GetHashCode());
            Assert.Equal(1, form.Minimum);
            Assert.Equal(0, form.Preferred);
            Assert.Equal(GroupSizeMultiple.Any, form.Multiple);
            Assert.True(form.IsAutomatic);
        }
        Assert.False(GroupSizeRequest.PowerOfTwo().IsAutomatic);
        Assert.False(new GroupSizeRequest(0, 2).IsAutomatic);
    }

    [Theory]
    [InlineData(-1, 1, GroupSizeMultiple.Any, "preferred")]
    [InlineData(0, 0, GroupSizeMultiple.Any, "minimum")]
    [InlineData(16, 32, GroupSizeMultiple.Any, "preferred")]
    [InlineData(0, 1, (GroupSizeMultiple)7, "multiple")]
    public void Constructor_RejectsInvalidRequests(
        int preferred,
        int minimum,
        GroupSizeMultiple multiple,
        string parameter)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => new GroupSizeRequest(preferred, minimum, multiple));
        Assert.Equal(parameter, exception.ParamName);
    }

    [Fact]
    public void Factories_CreateTheirRequests()
    {
        Assert.Equal(new GroupSizeRequest(96, 96), GroupSizeRequest.Exactly(96));
        Assert.Equal(
            new GroupSizeRequest(256, 64, GroupSizeMultiple.PowerOfTwo),
            GroupSizeRequest.PowerOfTwo(256, minimum: 64));
        Assert.Equal(
            new GroupSizeRequest(0, 1, GroupSizeMultiple.Warp),
            GroupSizeRequest.WarpMultiple());
        Assert.Throws<ArgumentOutOfRangeException>(() => GroupSizeRequest.Exactly(0));
    }

    /// <summary>
    /// The fitting rules: (preferred, minimum, multiple) fitted to a kernel with the
    /// given maximum, automatic size and warp size.
    /// </summary>
    [Theory]
    // The default request is the automatic size
    [InlineData(0, 1, GroupSizeMultiple.Any, 1024, 768, 32, 768)]
    [InlineData(0, 1, GroupSizeMultiple.Any, 96, 96, 32, 96)]
    // Preferred above and below the maximum and the automatic size
    [InlineData(2048, 1, GroupSizeMultiple.Any, 1024, 768, 32, 1024)]
    [InlineData(1000, 1, GroupSizeMultiple.Any, 1024, 768, 32, 1000)]
    [InlineData(100, 1, GroupSizeMultiple.Any, 1024, 768, 32, 100)]
    // A minimum above the automatic size, below the maximum
    [InlineData(0, 900, GroupSizeMultiple.Any, 1024, 768, 32, 900)]
    // A minimum above the maximum
    [InlineData(0, 2000, GroupSizeMultiple.Any, 1024, 768, 32, 0)]
    // Warp multiples
    [InlineData(0, 1, GroupSizeMultiple.Warp, 1024, 768, 32, 768)]
    [InlineData(100, 1, GroupSizeMultiple.Warp, 1024, 768, 32, 96)]
    [InlineData(0, 1, GroupSizeMultiple.Warp, 96, 96, 32, 96)]
    [InlineData(0, 65, GroupSizeMultiple.Warp, 96, 96, 32, 96)]
    [InlineData(0, 97, GroupSizeMultiple.Warp, 100, 100, 32, 0)]
    [InlineData(0, 1, GroupSizeMultiple.Warp, 1024, 10, 32, 32)]
    // A warp size above the maximum
    [InlineData(0, 1, GroupSizeMultiple.Warp, 16, 16, 32, 0)]
    // Powers of two, with a maximum that is not one
    [InlineData(0, 1, GroupSizeMultiple.PowerOfTwo, 96, 96, 32, 64)]
    [InlineData(0, 65, GroupSizeMultiple.PowerOfTwo, 96, 96, 32, 0)]
    [InlineData(256, 64, GroupSizeMultiple.PowerOfTwo, 1024, 768, 32, 256)]
    [InlineData(256, 64, GroupSizeMultiple.PowerOfTwo, 128, 128, 32, 128)]
    [InlineData(0, 256, GroupSizeMultiple.PowerOfTwo, 128, 128, 32, 0)]
    [InlineData(1024, 1, GroupSizeMultiple.PowerOfTwo, 1000, 1000, 32, 512)]
    [InlineData(0, 100, GroupSizeMultiple.PowerOfTwo, 1024, 32, 32, 128)]
    public void Fit_FollowsTheRules(
        int preferred,
        int minimum,
        GroupSizeMultiple multiple,
        int maxGroupSize,
        int autoGroupSize,
        int warpSize,
        int expected)
    {
        var request = new GroupSizeRequest(preferred, minimum, multiple);
        Assert.Equal(
            expected,
            KernelConfig.FitGroupSize(request, maxGroupSize, autoGroupSize, warpSize));
    }

    [Theory]
    [InlineData(64, 96, 64)]
    [InlineData(96, 96, 96)]
    [InlineData(128, 96, 0)]
    public void Exactly_FitsOnlyItsSize(int groupSize, int maxGroupSize, int expected) =>
        Assert.Equal(
            expected,
            KernelConfig.FitGroupSize(
                GroupSizeRequest.Exactly(groupSize),
                maxGroupSize,
                maxGroupSize,
                32));

    [Fact]
    public void ResolveKernelLaunch_ThrowsForUnsatisfiableRequests()
    {
        var config = KernelConfig.ForGroups(2)
            .WithGroupSizeRequest(GroupSizeRequest.PowerOfTwo(minimum: 65));
        var exception = Assert.Throws<InvalidOperationException>(
            () => Accelerator.ResolveKernelLaunch(config, 96, 96, 32, 1024, "Limited"));
        Assert.Equal(
            "Kernel 'Limited' cannot be launched with its group-size request: it " +
            "needs at least 65 threads per group that are a power of two, but the " +
            "kernel allows at most 96 on this accelerator (device maximum 1024). " +
            "Lower the minimum of the request, or write the kernel for any group " +
            "size (read Group.Dimension).",
            exception.Message);

        var warp = KernelConfig.ForThreads(2)
            .WithGroupSizeRequest(GroupSizeRequest.WarpMultiple(minimum: 97));
        Assert.Contains(
            "at least 97 threads per group that are a multiple of the warp size 32,",
            Assert.Throws<InvalidOperationException>(
                () => Accelerator.ResolveKernelLaunch(warp, 100, 100, 32, 1024, "K"))
                .Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveKernelLaunch_ResolvesRequests()
    {
        Assert.Equal(
            new KernelConfig(5, 64),
            Accelerator.ResolveKernelLaunch(
                KernelConfig.ForGroups(5).WithGroupSizeRequest(
                    GroupSizeRequest.PowerOfTwo()),
                96,
                96,
                32,
                1024,
                "K"));
        Assert.Equal(
            new KernelConfig(11, 96),
            Accelerator.ResolveKernelLaunch(
                KernelConfig.ForThreads(1001),
                96,
                96,
                32,
                1024,
                "K"));
        Assert.Equal(
            new KernelConfig(3, 128),
            Accelerator.ResolveKernelLaunch(
                new KernelConfig(3, 128),
                128,
                96,
                32,
                1024,
                "K"));
        var exception = Assert.Throws<InvalidOperationException>(
            () => Accelerator.ResolveKernelLaunch(
                new KernelConfig(3, 256), 128, 96, 32, 1024, "Small"));
        Assert.Equal(
            "Invalid group dimensions 256 (exceeds maximum 128 of kernel 'Small' on " +
            "this accelerator, whose maximum is 1024). Use KernelConfig.ForThreads or " +
            "KernelConfig.ForGroups to let the launch choose a group size that fits " +
            "the kernel, optionally with a GroupSizeRequest.",
            exception.Message);
    }
}

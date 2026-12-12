// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelConfigGroupingTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Pins the grouping and the group-size request of a <see cref="KernelConfig"/>:
/// configurations with group size 0 count threads (<see cref="KernelConfig.ForThreads"/>)
/// or groups (<see cref="KernelConfig.ForGroups"/>) and carry a request that the launch
/// fits to the kernel; explicit configurations always count groups and have the
/// default request, whatever is stored.
/// </summary>
public sealed class KernelConfigGroupingTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void ForGroups_RejectsEmptyAndNegativeLaunches(long numGroups)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => KernelConfig.ForGroups(numGroups));
        Assert.Equal("numGroups", exception.ParamName);
        Assert.Equal(numGroups, exception.ActualValue);
    }

    [Fact]
    public void Grouping_IsNormalised()
    {
        Assert.Equal(KernelGrouping.Groups, KernelConfig.ForGroups(3).Grouping);
        Assert.Equal(KernelGrouping.Threads, KernelConfig.ForThreads(3).Grouping);
        Assert.Equal(KernelGrouping.Threads, new KernelConfig(3, 0).Grouping);
        Assert.Equal(KernelGrouping.Groups, new KernelConfig(3, 32).Grouping);
        Assert.Equal(KernelGrouping.Groups, new KernelConfig(3, -1).Grouping);
        Assert.Equal(
            KernelGrouping.Groups,
            KernelConfig.ForGroups(3).WithGroupSize(64).Grouping);
        Assert.Equal(
            KernelGrouping.Groups,
            KernelConfig.ForThreads(3).WithGroupSize(64).Grouping);
        Assert.True(KernelConfig.ForGroups(3).NeedsAutomaticGrouping);
        Assert.Equal(3, KernelConfig.ForGroups(3).GridSize);
    }

    [Fact]
    public void WithGroupSizeRequest_AppliesToAutomaticConfigurations()
    {
        var request = GroupSizeRequest.PowerOfTwo(256, minimum: 64);
        var groups = KernelConfig.ForGroups(4).WithGroupSizeRequest(request);
        Assert.Equal(request, groups.GroupSizeRequest);
        Assert.Equal(KernelGrouping.Groups, groups.Grouping);
        var threads = KernelConfig.ForThreads(4).WithGroupSizeRequest(request);
        Assert.Equal(request, threads.GroupSizeRequest);
        Assert.Equal(KernelGrouping.Threads, threads.Grouping);
        Assert.True(KernelConfig.ForGroups(4).GroupSizeRequest.IsAutomatic);
    }

    [Fact]
    public void WithGroupSizeRequest_RejectsExplicitConfigurations()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => new KernelConfig(4, 32).WithGroupSizeRequest(
                GroupSizeRequest.Exactly(32)));
        Assert.Equal(
            "A group-size request applies only to configurations whose group size " +
            "the launch chooses (KernelConfig.ForThreads or KernelConfig.ForGroups); " +
            "this configuration has the explicit group size 32.",
            exception.Message);
    }

    [Fact]
    public void WithGroupSize_PositiveSizeResetsGroupingAndRequest()
    {
        var config = KernelConfig.ForGroups(4)
            .WithGroupSizeRequest(GroupSizeRequest.WarpMultiple(128))
            .WithGroupSize(64);
        Assert.Equal(new KernelConfig(4, 64), config);
        Assert.Equal(KernelGrouping.Groups, config.Grouping);
        Assert.True(config.GroupSizeRequest.IsAutomatic);

        // Going back to an automatic group size counts threads, as in PR 1
        var automatic = config.WithGroupSize(0);
        Assert.Equal(KernelGrouping.Threads, automatic.Grouping);
        Assert.True(automatic.GroupSizeRequest.IsAutomatic);
        Assert.Equal(KernelConfig.ForThreads(4), automatic);
    }

    [Fact]
    public void WithGroupSize_ZeroKeepsAutomaticConfigurations()
    {
        var request = GroupSizeRequest.PowerOfTwo(minimum: 8);
        var groups = KernelConfig.ForGroups(5).WithGroupSizeRequest(request);
        Assert.Equal(groups, groups.WithGroupSize(0));
        Assert.Equal(KernelGrouping.Groups, groups.WithGroupSize(0).Grouping);
        Assert.Equal(request, groups.WithGroupSize(0).GroupSizeRequest);
    }

    [Fact]
    public void WithGridSizeAndSharedMemory_KeepGroupingAndRequest()
    {
        var request = GroupSizeRequest.WarpMultiple(minimum: 32);
        var config = KernelConfig.ForGroups(5)
            .WithGroupSizeRequest(request)
            .WithGridSize(9)
            .WithSharedMemory(16)
            .WithSharedMemory<int>(2);
        Assert.Equal(9, config.GridSize);
        Assert.Equal(24, config.SharedMemoryBytes);
        Assert.Equal(KernelGrouping.Groups, config.Grouping);
        Assert.Equal(request, config.GroupSizeRequest);
    }

    [Fact]
    public void WithAutoGroupSize_ResolvesThreadsAndGroups()
    {
        Assert.Equal(
            new KernelConfig(4, 32, 8),
            KernelConfig.ForThreads(100).WithSharedMemory(8).WithAutoGroupSize(32));
        var groups = KernelConfig.ForGroups(100)
            .WithGroupSizeRequest(GroupSizeRequest.Exactly(64))
            .WithAutoGroupSize(32);
        Assert.Equal(new KernelConfig(100, 32), groups);
        Assert.Equal(KernelGrouping.Groups, groups.Grouping);
        Assert.True(groups.GroupSizeRequest.IsAutomatic);
        Assert.Equal(
            new KernelConfig(7, 16),
            new KernelConfig(7, 16).WithAutoGroupSize(32));
    }

    [Fact]
    public void ResolveForKernel_ResolvesTheGrid()
    {
        Assert.Equal(
            new KernelConfig(4, 32),
            KernelConfig.ForThreads(100).ResolveForKernel(32));
        Assert.Equal(
            new KernelConfig(100, 32),
            KernelConfig.ForGroups(100).ResolveForKernel(32));
    }

    [Fact]
    public void Equality_UsesNormalisedValues()
    {
        var request = GroupSizeRequest.PowerOfTwo(minimum: 4);
        Assert.NotEqual(KernelConfig.ForThreads(8), KernelConfig.ForGroups(8));
        Assert.NotEqual(
            KernelConfig.ForGroups(8),
            KernelConfig.ForGroups(8).WithGroupSizeRequest(request));
        Assert.Equal(
            KernelConfig.ForGroups(8).WithGroupSizeRequest(request),
            KernelConfig.ForGroups(8).WithGroupSizeRequest(request));
        Assert.Equal(
            KernelConfig.ForGroups(8).WithGroupSizeRequest(request).GetHashCode(),
            KernelConfig.ForGroups(8).WithGroupSizeRequest(request).GetHashCode());

        // An explicit configuration equals itself rebuilt by the constructor
        var explicitConfig = KernelConfig.ForGroups(8)
            .WithGroupSizeRequest(request)
            .WithGroupSize(16);
        var rebuilt = new KernelConfig(8, 16);
        Assert.Equal(rebuilt, explicitConfig);
        Assert.Equal(rebuilt.GetHashCode(), explicitConfig.GetHashCode());
        Assert.Equal(KernelConfig.ForThreads(8), new KernelConfig(8, 0));
        Assert.Equal(
            KernelConfig.ForThreads(8).GetHashCode(),
            new KernelConfig(8, 0).GetHashCode());
    }

    [Fact]
    public void NegativeSizes_AreStillRejectedAtTheLaunch()
    {
        var config = new KernelConfig(4, -1);
        Assert.False(config.IsValid);
        Assert.Equal(KernelGrouping.Groups, config.Grouping);
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => ILGPU.Runtime.Accelerator.ResolveKernelLaunch(
                config,
                maxGroupSize: 32,
                autoGroupSize: 32,
                warpSize: 32,
                deviceMaxGroupSize: 32,
                "Kernel"));
        Assert.Equal("kernelConfig", exception.ParamName);
        Assert.Equal(-1, exception.ActualValue);
    }
}

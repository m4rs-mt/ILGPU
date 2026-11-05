// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelConfigGroupSizeTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Pins the group sizes of a <see cref="KernelConfig"/>: 0 lets the accelerator
/// choose the group size, positive sizes are used as given and negative sizes
/// are invalid and never resolved to an automatic group size.
/// </summary>
public sealed class KernelConfigGroupSizeTests
{
    private const int AutoGroupSize = 32;

    [Theory]
    [InlineData(int.MinValue, false, false)]
    [InlineData(-1, false, false)]
    [InlineData(0, true, true)]
    [InlineData(1, false, true)]
    [InlineData(1024, false, true)]
    [InlineData(int.MaxValue, false, true)]
    public void GroupSize_Classification(
        int groupSize,
        bool needsAutomaticGrouping,
        bool isValid)
    {
        var config = new KernelConfig(1001, groupSize);
        Assert.Equal(needsAutomaticGrouping, config.NeedsAutomaticGrouping);
        Assert.Equal(isValid, config.IsValid);
    }

    [Fact]
    public void WithAutoGroupSize_ResolvesOnlyGroupSizeZero()
    {
        var auto = new KernelConfig(1001, 0, 16).WithAutoGroupSize(AutoGroupSize);
        Assert.Equal(new KernelConfig(32, AutoGroupSize, 16), auto);

        foreach (int groupSize in new[] { int.MinValue, -1, 1, 1024 })
        {
            var config = new KernelConfig(1001, groupSize, 16);
            Assert.Equal(config, config.WithAutoGroupSize(AutoGroupSize));
        }
    }
}

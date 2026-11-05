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
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Pins the group sizes of a <see cref="KernelConfig"/>: 0 lets the accelerator
/// choose the group size, positive sizes are used as given and negative sizes
/// are invalid and never resolved to an automatic group size. 2D and 3D groups
/// with a negative component are rejected when the configuration is created.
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

    public static TheoryData<string, Func<KernelConfig>> NegativeGroupComponents => new()
    {
        { "(-1, 4)", () => new KernelConfig(new Index2D(8, 1), new Index2D(-1, 4)) },
        { "(-1, -1)", () => new KernelConfig(new Index2D(8, 1), new Index2D(-1, -1)) },
        { "(4, -1)", () => new KernelConfig(new LongIndex2D(8, 1), new Index2D(4, -1)) },
        {
            "(-1, -1, 1)",
            () => new KernelConfig(new Index3D(8, 1, 1), new Index3D(-1, -1, 1))
        },
        {
            "(1, 1, -1)",
            () => new KernelConfig(new Index3D(8, 1, 1), new Index3D(1, 1, -1))
        },
        {
            "(-1, 2, -1)",
            () => new KernelConfig(new LongIndex3D(8, 1, 1), new Index3D(-1, 2, -1))
        },
        { "(-1, -1)", () => (new Index2D(8, 1), new Index2D(-1, -1)) },
        { "(-1, -1, 1)", () => (new Index3D(8, 1, 1), new Index2D(-1, -1)) },
        { "(-1, 1, 1)", () => (new LongIndex3D(8, 1, 1), new Index1D(-1)) },
        { "(-1, -1, 1)", () => (new Index3D(8, 1, 1), new Index3D(-1, -1, 1), 16) },
    };

    [Theory]
    [MemberData(nameof(NegativeGroupComponents))]
    public void Constructor_RejectsNegativeGroupComponents(
        string groupDim,
        Func<KernelConfig> create)
    {
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => create());
        Assert.Equal("groupDim", e.ParamName);
        Assert.Equal(groupDim, e.ActualValue?.ToString());
        Assert.Contains(groupDim, e.Message, StringComparison.Ordinal);
    }

    public static TheoryData<Func<KernelConfig>, int> ValidGroupDimensions => new()
    {
        { () => new KernelConfig(new Index2D(8, 1), new Index2D(4, 2)), 8 },
        { () => new KernelConfig(new LongIndex3D(8, 1, 1), new Index3D(2, 3, 4)), 24 },
        { () => new KernelConfig(new Index2D(8, 1), new Index2D(0, 0)), 0 },
        { () => new KernelConfig(new Index2D(8, 1), new Index2D(0, 4)), 0 },
        { () => new KernelConfig(new Index3D(8, 1, 1), new Index3D(4, 0, 2)), 0 },
        { () => (new Index3D(8, 1, 1), new Index1D(0)), 0 },
        { () => (new LongIndex3D(8, 1, 1), new Index2D(0, 0)), 0 },
    };

    /// <summary>
    /// Groups without negative components are stored as their size; a group
    /// with a component of 0 has size 0, which lets the accelerator choose the
    /// group size.
    /// </summary>
    [Theory]
    [MemberData(nameof(ValidGroupDimensions))]
    public void Constructor_StoresGroupSize(Func<KernelConfig> create, int groupSize)
    {
        var config = create();
        Assert.Equal(groupSize, config.GroupSize);
        Assert.Equal(groupSize == 0, config.NeedsAutomaticGrouping);
        Assert.True(config.IsValid);
    }
}

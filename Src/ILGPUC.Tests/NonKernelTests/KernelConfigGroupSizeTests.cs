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

    public static TheoryData<string, Func<KernelConfig>> NegativeGridComponents => new()
    {
        // Positive products of negative components
        {
            "(-2, -3)",
            () => new KernelConfig(new Index2D(-2, -3), new Index2D(4, 1))
        },
        {
            "(-2, -3)",
            () => new KernelConfig(new LongIndex2D(-2, -3), new Index2D(4, 1))
        },
        {
            "(-1, -1, 8)",
            () => new KernelConfig(new Index3D(-1, -1, 8), new Index3D(4, 1, 1))
        },
        {
            "(-1, -1, 8)",
            () => new KernelConfig(new LongIndex3D(-1, -1, 8), new Index3D(4, 1, 1))
        },
        {
            "(-4294967296, -4294967296, 1)",
            () => new KernelConfig(
                new LongIndex3D(-(1L << 32), -(1L << 32), 1),
                new Index3D(4, 1, 1))
        },
        // Negative and zero products
        { "(-2, 3)", () => new KernelConfig(new Index2D(-2, 3), new Index2D(4, 1)) },
        {
            "(-1, 0, 4)",
            () => new KernelConfig(new Index3D(-1, 0, 4), new Index3D(4, 1, 1))
        },
        // The grid is checked before the group
        {
            "(-1, -1)",
            () => new KernelConfig(new Index2D(-1, -1), new Index2D(-1, -1))
        },
        { "(-2, -3)", () => (new Index2D(-2, -3), new Index2D(4, 1)) },
        { "(-1, -1, 8)", () => (new Index3D(-1, -1, 8), new Index1D(4)) },
        { "(-1, -1, 8)", () => (new LongIndex3D(-1, -1, 8), new Index2D(4, 1)) },
        { "(-1, -1, 8)", () => (new Index3D(-1, -1, 8), new Index3D(4, 1, 1), 16) },
    };

    /// <summary>
    /// 2D and 3D grids with a negative component are rejected when the
    /// configuration is created, even if the product of their components, which
    /// is the grid size, is positive.
    /// </summary>
    [Theory]
    [MemberData(nameof(NegativeGridComponents))]
    public void Constructor_RejectsNegativeGridComponents(
        string gridDim,
        Func<KernelConfig> create)
    {
        var e = Assert.Throws<ArgumentOutOfRangeException>(() => create());
        Assert.Equal("gridDim", e.ParamName);
        Assert.Equal(gridDim, e.ActualValue?.ToString());
        Assert.Contains(gridDim, e.Message, StringComparison.Ordinal);
        Assert.Contains("grid dimension", e.Message, StringComparison.Ordinal);
    }

    public static TheoryData<Func<KernelConfig>, long> NonNegativeGridDimensions => new()
    {
        { () => new KernelConfig(new Index2D(2, 3), new Index2D(4, 1)), 6 },
        { () => new KernelConfig(new Index3D(2, 3, 4), new Index3D(4, 1, 1)), 24 },
        {
            () => new KernelConfig(
                new LongIndex3D(1L << 20, 1L << 20, 4),
                new Index3D(4, 1, 1)),
            1L << 42
        },
        // Grids without threads are invalid, but not rejected here
        { () => new KernelConfig(new Index2D(0, 5), new Index2D(4, 1)), 0 },
        { () => (new LongIndex3D(4, 0, 4), new Index1D(4)), 0 },
    };

    /// <summary>
    /// Grids without negative components are stored as their size.
    /// </summary>
    [Theory]
    [MemberData(nameof(NonNegativeGridDimensions))]
    public void Constructor_StoresGridSize(Func<KernelConfig> create, long gridSize)
    {
        var config = create();
        Assert.Equal(gridSize, config.GridSize);
        Assert.Equal(gridSize > 0, config.IsValid);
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

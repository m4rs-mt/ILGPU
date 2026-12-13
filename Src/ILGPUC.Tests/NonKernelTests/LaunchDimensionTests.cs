// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchDimensionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the range check of the per-dimension extents of 2D and 3D launches over
/// long indices and the range its message states.
/// </summary>
public sealed class LaunchDimensionTests
{
    [Theory]
    [InlineData(1L)]
    [InlineData(65537L)]
    [InlineData((long)int.MaxValue)]
    [InlineData((long)int.MaxValue + 1)]
    [InlineData((1L << 32) + 3)]
    [InlineData(long.MaxValue)]
    public void GetLaunchDimension_ReturnsExtentsInRange(long extent) =>
        Assert.Equal(extent, AcceleratorStream.GetLaunchDimension(extent));

    /// <summary>
    /// The message states the range of extents a launch accepts: launches without
    /// threads are rejected before the dimension check, so it starts at 1.
    /// </summary>
    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void GetLaunchDimension_RejectsExtentsOutOfRange(long extent)
    {
        var e = Assert.Throws<ArgumentOutOfRangeException>(
            () => AcceleratorStream.GetLaunchDimension(extent));
        Assert.Equal("extent", e.ParamName);
        Assert.Equal(extent, e.ActualValue);
        Assert.Contains(
            $"The extent {extent} of a dimension",
            e.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "extents from 1 to 9223372036854775807 in each dimension",
            e.Message,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1L, 1L, 1L)]
    [InlineData(65537L, 65537L, 1L)]
    [InlineData(1L << 31, 1L << 31, 1L)]
    [InlineData(1L << 62, 1L, 1L)]
    [InlineData(1L << 20, 1L << 20, 1L << 20)]
    [InlineData(long.MaxValue, 1L, 1L)]
    public void GetLaunchThreadCount_ReturnsProduct(long x, long y, long z)
    {
        Assert.Equal(x * y * z, AcceleratorStream.GetLaunchThreadCount(x, y, z));
        Assert.Equal(x * y, AcceleratorStream.GetLaunchThreadCount(x, y));
    }

    /// <summary>
    /// Products beyond the range of long are rejected instead of wrapping around,
    /// e.g. 2^33 * 2^33 = 2^66 would be 0 modulo 2^64.
    /// </summary>
    [Theory]
    [InlineData(1L << 33, 1L << 33, 1L)]
    [InlineData(1L << 32, 1L << 31, 1L)]
    [InlineData(long.MaxValue, long.MaxValue, 1L)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue)]
    [InlineData(1L << 31, 1L << 31, 2L)]
    [InlineData(long.MaxValue, 1L, 2L)]
    public void GetLaunchThreadCount_RejectsOverflow(long x, long y, long z)
    {
        var e = Assert.Throws<ArgumentOutOfRangeException>(
            () => AcceleratorStream.GetLaunchThreadCount(x, y, z));
        Assert.Contains("9223372036854775807", e.Message, StringComparison.Ordinal);
        if (z == 1L)
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => AcceleratorStream.GetLaunchThreadCount(x, y));
        }
    }

    /// <summary>
    /// A launch with an empty extent has no threads, also if the product of the
    /// other extents is beyond the range of long.
    /// </summary>
    [Theory]
    [InlineData(1L << 33, 1L << 33, 0L)]
    [InlineData(0L, 1L << 33, 1L << 33)]
    [InlineData(1L << 33, 0L, 1L << 33)]
    [InlineData(long.MaxValue, long.MaxValue, 0L)]
    [InlineData(0L, 0L, 0L)]
    public void GetLaunchThreadCount_EmptyExtent_ReturnsZero(long x, long y, long z)
    {
        Assert.Equal(0L, AcceleratorStream.GetLaunchThreadCount(x, y, z));
    }

    /// <summary>
    /// A negative extent is reported also behind an empty extent, and a negative Z
    /// extent also if the product of X and Y is beyond the range of long.
    /// </summary>
    [Theory]
    [InlineData(0L, 5L, -1L)]
    [InlineData(1L << 33, 1L << 33, -1L)]
    public void GetLaunchThreadCount_NegativeLaterExtent_IsReported(
        long x,
        long y,
        long z)
    {
        var e = Assert.Throws<ArgumentOutOfRangeException>(
            () => AcceleratorStream.GetLaunchThreadCount(x, y, z));
        Assert.Equal("extent", e.ParamName);
        Assert.Equal(z, e.ActualValue);
    }

    [Theory]
    [InlineData(-1L, 5L, 5L)]
    [InlineData(5L, -1L, 5L)]
    [InlineData(5L, 5L, -1L)]
    [InlineData(-1L, -1L, 1L)]
    public void GetLaunchThreadCount_RejectsNegativeExtents(long x, long y, long z) =>
        Assert.Throws<ArgumentOutOfRangeException>(
            () => AcceleratorStream.GetLaunchThreadCount(x, y, z));
}

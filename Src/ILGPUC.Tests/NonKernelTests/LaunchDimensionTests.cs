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
}

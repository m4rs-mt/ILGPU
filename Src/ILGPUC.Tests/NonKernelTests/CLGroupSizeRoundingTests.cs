// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CLGroupSizeRoundingTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime.OpenCL;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Pins the rounding of the automatic work-group size of an OpenCL kernel to a
/// multiple of the preferred work-group size multiple of the kernel, which needs
/// no device.
/// </summary>
public sealed class CLGroupSizeRoundingTests
{
    /// <summary>
    /// Rounds a work-group size like an OpenCL accelerator does for its kernels
    /// (the helper is internal).
    /// </summary>
    private static int Round(int workGroupSize, int preferredMultiple)
    {
        var method = typeof(CLAccelerator).GetMethod(
            "RoundToPreferredMultiple",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        return (int)method.Invoke(null, [workGroupSize, preferredMultiple])!;
    }

    /// <summary>
    /// Sizes at least as large as the multiple are rounded down to a multiple of it.
    /// </summary>
    [Theory]
    [InlineData(1024, 32, 1024)]
    [InlineData(1000, 32, 992)]
    [InlineData(255, 64, 192)]
    [InlineData(64, 64, 64)]
    [InlineData(96, 32, 96)]
    public void SizeAtLeastMultiple_IsRoundedDown(int size, int multiple, int expected) =>
        Assert.Equal(expected, Round(size, multiple));

    /// <summary>
    /// Sizes below the multiple are kept, and so are all sizes without a multiple.
    /// </summary>
    [Theory]
    [InlineData(16, 32, 16)]
    [InlineData(1, 32, 1)]
    [InlineData(1000, 0, 1000)]
    [InlineData(1000, -1, 1000)]
    [InlineData(0, 32, 1)]
    public void SizeBelowMultiple_IsKept(int size, int multiple, int expected) =>
        Assert.Equal(expected, Round(size, multiple));
}

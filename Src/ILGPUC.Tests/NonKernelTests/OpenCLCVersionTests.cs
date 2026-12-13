// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLCVersionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime.OpenCL;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies the comparison operators of OpenCL C versions, which decide which devices
/// and kernels are compatible.
/// </summary>
public sealed class OpenCLCVersionTests
{
    [Theory]
    [InlineData(1, 0, 1, 2)]
    [InlineData(1, 1, 1, 2)]
    [InlineData(1, 2, 2, 0)]
    [InlineData(2, 0, 2, 1)]
    [InlineData(2, 1, 3, 0)]
    [InlineData(1, 2, 3, 0)]
    public void Operators_OrderVersions(
        int smallerMajor,
        int smallerMinor,
        int greaterMajor,
        int greaterMinor)
    {
        var smaller = new CLCVersion(smallerMajor, smallerMinor);
        var greater = new CLCVersion(greaterMajor, greaterMinor);

        Assert.True(smaller < greater);
        Assert.True(smaller <= greater);
        Assert.False(smaller > greater);
        Assert.False(smaller >= greater);

        Assert.False(greater < smaller);
        Assert.False(greater <= smaller);
        Assert.True(greater > smaller);
        Assert.True(greater >= smaller);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 0)]
    [InlineData(3, 0)]
    public void Operators_TreatEqualVersionsAsEqual(int major, int minor)
    {
        var first = new CLCVersion(major, minor);
        var second = new CLCVersion(major, minor);

        Assert.False(first < second);
        Assert.True(first <= second);
        Assert.False(first > second);
        Assert.True(first >= second);
    }
}

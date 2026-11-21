// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLOptimalKernelSizeTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies the optimal kernel size of OpenCL devices, which the library algorithms
/// and implicitly grouped launches use as their group size. CPU runtimes report
/// groups of more than 1024 threads, but kernels with shared memory are compiled for
/// at most 1024 threads per group, so the optimal group size must not exceed it.
/// </summary>
public sealed class OpenCLOptimalKernelSizeTests
{
    private static KernelSize Compute(int maxNumThreadsPerGroup)
    {
        var method = typeof(CLDevice).GetMethod(
            "ComputeOptimalKernelSize",
            BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.NotNull(method);
        return (KernelSize)method.Invoke(null, [maxNumThreadsPerGroup])!;
    }

    /// <summary>
    /// Devices reporting more than 1024 threads per group (Intel CPU runtime 8192,
    /// PoCL 4096) use groups of 1024 threads.
    /// </summary>
    [Theory]
    [InlineData(8192)]
    [InlineData(4096)]
    [InlineData(2048)]
    [InlineData(1025)]
    public void LargeDeviceGroups_AreCappedAt1024(int maxNumThreadsPerGroup)
    {
        var size = Compute(maxNumThreadsPerGroup);
        Assert.Equal(1024, size.GroupSize);
        Assert.Equal(int.MaxValue, size.GridSize);
    }

    /// <summary>
    /// Devices reporting at most 1024 threads per group keep their own maximum.
    /// </summary>
    [Theory]
    [InlineData(1024)]
    [InlineData(512)]
    [InlineData(256)]
    [InlineData(64)]
    public void SmallerDeviceGroups_AreKept(int maxNumThreadsPerGroup)
    {
        var size = Compute(maxNumThreadsPerGroup);
        Assert.Equal(maxNumThreadsPerGroup, size.GroupSize);
        Assert.Equal(int.MaxValue, size.GridSize);
    }

    /// <summary>
    /// The cap is the group size the compiler sizes the shared memory of OpenCL
    /// kernels for.
    /// </summary>
    [Fact]
    public void Cap_MatchesCompiledGroupLimit()
    {
        var cap = typeof(CLDevice).GetField(
            "MaxOptimalGroupSize",
            BindingFlags.NonPublic | BindingFlags.Static);
        var compiled = typeof(Backend).GetField(
            "MaxNumGPUThreadsPerGroup",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(cap);
        Assert.NotNull(compiled);
        Assert.Equal(compiled.GetRawConstantValue(), cap.GetRawConstantValue());
    }
}

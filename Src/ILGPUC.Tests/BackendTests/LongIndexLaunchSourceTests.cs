// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LongIndexLaunchSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the launchers of implicitly grouped launches over long indices on every
/// backend. Launchers take the extent of each dimension of a 2D or 3D launch as an
/// <c>int</c>, which the launch site checks. The CPU launcher also rejects launches
/// of more threads than its 32-bit lane indices reach, while the GPU launchers
/// dispatch them.
/// </summary>
public sealed class LongIndexLaunchSourceTests(ITestOutputHelper output)
{
    private const string VerifyExtent =
        "stream.VerifyLaunchExtent(userExtent, int.MaxValue);";

    /// <summary>
    /// Every backend with the dispatch of a 2D launch.
    /// </summary>
    public static TheoryData<BackendType, string> Dispatches2D => new()
    {
        { BackendType.CPU, "_dimX, _dimY);" },
        { BackendType.Cuda, "_ilgpuc_gY = (_dimY + _ilgpuc_bY - 1) / _ilgpuc_bY;" },
        { BackendType.ROCm, "_ilgpuc_gY = (_dimY + _ilgpuc_bY - 1) / _ilgpuc_bY;" },
        { BackendType.OpenCL, "_ilgpuc_gY = (_dimY + _ilgpuc_bY - 1) / _ilgpuc_bY;" },
        { BackendType.Metal, "new Index3D(_dimX, _dimY, 1)" },
    };

    /// <summary>
    /// Every backend with the dispatch of a 3D launch.
    /// </summary>
    public static TheoryData<BackendType, string> Dispatches3D => new()
    {
        { BackendType.CPU, "_dimX, _dimY, _dimZ);" },
        { BackendType.Cuda, "_ilgpuc_gZ = (_dimZ + _ilgpuc_bZ - 1) / _ilgpuc_bZ;" },
        { BackendType.ROCm, "_ilgpuc_gZ = (_dimZ + _ilgpuc_bZ - 1) / _ilgpuc_bZ;" },
        { BackendType.OpenCL, "_ilgpuc_gZ = (_dimZ + _ilgpuc_bZ - 1) / _ilgpuc_bZ;" },
        { BackendType.Metal, "new Index3D(_dimX, _dimY, _dimZ)" },
    };

    /// <summary>
    /// 2D launches over long indices take both dimensions as an <c>int</c> and
    /// dispatch them; only the CPU launcher limits the number of threads.
    /// </summary>
    [Theory]
    [MemberData(nameof(Dispatches2D))]
    public void LongIndex2DLaunch_TakesIntDimensions(
        BackendType backend,
        string dispatch)
    {
        var wrapper = GenerateWrapper(
            backend,
            nameof(KernelEntryPointKernels.LongIndex2DKernel),
            dimensions: 2);
        Assert.Contains("int _dimX,", wrapper, StringComparison.Ordinal);
        Assert.Contains("int _dimY,", wrapper, StringComparison.Ordinal);
        Assert.Contains(dispatch, wrapper, StringComparison.Ordinal);
        AssertVerifiesExtent(backend, wrapper);
    }

    /// <summary>
    /// 3D launches over long indices take all dimensions as an <c>int</c> and
    /// dispatch them; only the CPU launcher limits the number of threads.
    /// </summary>
    [Theory]
    [MemberData(nameof(Dispatches3D))]
    public void LongIndex3DLaunch_TakesIntDimensions(
        BackendType backend,
        string dispatch)
    {
        var wrapper = GenerateWrapper(
            backend,
            nameof(KernelEntryPointKernels.LongIndex3DKernel),
            dimensions: 3);
        Assert.Contains("int _dimX,", wrapper, StringComparison.Ordinal);
        Assert.Contains("int _dimY,", wrapper, StringComparison.Ordinal);
        Assert.Contains("int _dimZ,", wrapper, StringComparison.Ordinal);
        Assert.Contains(dispatch, wrapper, StringComparison.Ordinal);
        AssertVerifiesExtent(backend, wrapper);
    }

    /// <summary>
    /// The CPU launcher of a 1D launch rejects more threads than its 32-bit lane
    /// indices reach as well.
    /// </summary>
    [Fact]
    public void CpuIndex1DLaunch_VerifiesExtent()
    {
        var wrapper = GenerateWrapper(
            BackendType.CPU,
            nameof(KernelEntryPointKernels.Index1DKernel),
            dimensions: 1);
        Assert.Contains(VerifyExtent, wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// Asserts that only the CPU launcher verifies the number of threads.
    /// </summary>
    private static void AssertVerifiesExtent(BackendType backend, string wrapper)
    {
        if (backend == BackendType.CPU)
        {
            Assert.Contains(VerifyExtent, wrapper, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain(
                "VerifyLaunchExtent",
                wrapper,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Generates the launcher wrapper of an implicitly grouped kernel.
    /// </summary>
    private string GenerateWrapper(BackendType backend, string kernelName, int dimensions)
    {
        var kernel = typeof(KernelEntryPointKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var (_, wrapper) = AssertionRecorder.Run(() => helper.GenerateLauncher(
            kernel,
            backend,
            EntryPointLaunch.Implicit(dimensions)));
        output.WriteLine($"// ----- {backend} {kernelName} -----");
        output.WriteLine(wrapper);
        return wrapper;
    }
}

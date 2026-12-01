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
/// backend. Launchers take the extent of each dimension of a 2D or 3D launch as a
/// <c>long</c>, which the launch site checks to be not negative. The GPU launchers
/// run them in chunks of a 1D grid over all their threads, and the CPU launcher
/// adds a long base index to its 32-bit lane indices, so that neither limits the
/// extent. The CPU launcher adds a long base index to the lanes of int 2D and 3D
/// launches as well, whose number of threads may exceed the range of int.
/// </summary>
public sealed class LongIndexLaunchSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// The GPU launchers run long 2D and 3D launches in chunks of a 1D grid of all
    /// their threads.
    /// </summary>
    private const string ChunkLoop = "for (long _ilgpuc_base = 0;";

    /// <summary>
    /// Every backend with the dispatch of a 2D launch.
    /// </summary>
    public static TheoryData<BackendType, string> Dispatches2D => new()
    {
        { BackendType.CPU, "_dimX, _dimY);" },
        { BackendType.Cuda, ChunkLoop },
        { BackendType.ROCm, ChunkLoop },
        { BackendType.OpenCL, ChunkLoop },
        { BackendType.Metal, ChunkLoop },
    };

    /// <summary>
    /// Every backend with the dispatch of a 3D launch.
    /// </summary>
    public static TheoryData<BackendType, string> Dispatches3D => new()
    {
        { BackendType.CPU, "_dimX, _dimY, _dimZ);" },
        { BackendType.Cuda, ChunkLoop },
        { BackendType.ROCm, ChunkLoop },
        { BackendType.OpenCL, ChunkLoop },
        { BackendType.Metal, ChunkLoop },
    };

    /// <summary>
    /// 2D launches over long indices take both dimensions as a <c>long</c> and
    /// dispatch them without verifying the extent.
    /// </summary>
    [Theory]
    [MemberData(nameof(Dispatches2D))]
    public void LongIndex2DLaunch_TakesLongDimensions(
        BackendType backend,
        string dispatch)
    {
        var wrapper = GenerateWrapper(
            backend,
            nameof(KernelEntryPointKernels.LongIndex2DKernel),
            dimensions: 2,
            isLong: true);
        Assert.Contains("long _dimX,", wrapper, StringComparison.Ordinal);
        Assert.Contains("long _dimY,", wrapper, StringComparison.Ordinal);
        Assert.Contains(dispatch, wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("VerifyLaunchExtent", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// 3D launches over long indices take all dimensions as a <c>long</c> and
    /// dispatch them without verifying the extent.
    /// </summary>
    [Theory]
    [MemberData(nameof(Dispatches3D))]
    public void LongIndex3DLaunch_TakesLongDimensions(
        BackendType backend,
        string dispatch)
    {
        var wrapper = GenerateWrapper(
            backend,
            nameof(KernelEntryPointKernels.LongIndex3DKernel),
            dimensions: 3,
            isLong: true);
        Assert.Contains("long _dimX,", wrapper, StringComparison.Ordinal);
        Assert.Contains("long _dimY,", wrapper, StringComparison.Ordinal);
        Assert.Contains("long _dimZ,", wrapper, StringComparison.Ordinal);
        Assert.Contains(dispatch, wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("VerifyLaunchExtent", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// The CPU launcher of an int 2D launch passes a long base index, so that
    /// launches of more than <c>int.MaxValue</c> threads run.
    /// </summary>
    [Fact]
    public void CpuIndex2DLaunch_PassesLongBaseIndex()
    {
        var wrapper = GenerateWrapper(
            BackendType.CPU,
            nameof(KernelEntryPointKernels.Index2DKernel),
            dimensions: 2,
            isLong: false);
        Assert.Contains("long baseIndex = _i;", wrapper, StringComparison.Ordinal);
        Assert.Contains("(int)_dimX, (int)_dimY);", wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("VerifyLaunchExtent", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// The CPU kernel of an int 3D launch rebuilds Z from a long linear index, whose
    /// divisor <c>_dimX * _dimY</c> is widened before multiplying: int launches of
    /// more than <c>int.MaxValue</c> threads run, and Index3D(65536, 65536, 2) would
    /// otherwise divide by 0.
    /// </summary>
    [Fact]
    public void CpuIndex3DKernel_WidensDimensionProduct()
    {
        var kernel = typeof(KernelEntryPointKernels).GetMethod(
            nameof(KernelEntryPointKernels.Index3DKernel),
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(BackendType.CPU);
        var (compiled, _) = AssertionRecorder.Run(() => helper.GenerateLauncher(
            kernel,
            BackendType.CPU,
            EntryPointLaunch.Implicit(3, isLong: false)));
        output.WriteLine(compiled.SourceCode);
        Assert.Contains(
            "_li / ((long)_dimX * _dimY))",
            compiled.SourceCode,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "_li / (_dimX * _dimY)",
            compiled.SourceCode,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Generates the launcher wrapper of an implicitly grouped kernel.
    /// </summary>
    private string GenerateWrapper(
        BackendType backend,
        string kernelName,
        int dimensions,
        bool isLong)
    {
        var kernel = typeof(KernelEntryPointKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var (_, wrapper) = AssertionRecorder.Run(() => helper.GenerateLauncher(
            kernel,
            backend,
            EntryPointLaunch.Implicit(dimensions, isLong)));
        output.WriteLine($"// ----- {backend} {kernelName} -----");
        output.WriteLine(wrapper);
        return wrapper;
    }
}

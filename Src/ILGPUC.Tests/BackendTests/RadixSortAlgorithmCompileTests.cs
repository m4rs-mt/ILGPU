// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortAlgorithmCompileTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// The kernels of RadixSort and RadixSortPairs (count, counter scan, scatter, and the
/// gathering and scattering of pairs) compile on every backend without warnings, for
/// keys of every integer type and float, strided views and struct values.
/// </summary>
public sealed class RadixSortAlgorithmCompileTests : AlgorithmCompileTestBase
{
    /// <summary>
    /// The programs whose algorithm calls are compiled, each on its own.
    /// </summary>
    private static readonly string[] Programs =
    [
        "TestPrograms/Algorithms/RadixSort/RadixSortKeys.cs",
        "TestPrograms/Algorithms/RadixSort/RadixSortPairs.cs",
    ];

    /// <summary>
    /// Builds each program for the given backend and asserts that its kernels
    /// compile without warnings.
    /// </summary>
    private static async Task AssertProgramsCompileAsync(BackendType backend)
    {
        foreach (var program in Programs)
            await AssertCompilesWithoutWarningsAsync(backend, program);
    }

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_RadixSortAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.Cuda);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_RadixSortAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.ROCm);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_RadixSortAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.OpenCL);

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_RadixSortAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.Metal);

    [SkippableFact]
    public Task CPU_RadixSortAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.CPU);
}

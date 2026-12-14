// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ElementwiseAlgorithmCompileTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// The kernels of the element-wise algorithms compile on every backend without
/// warnings.
/// </summary>
public sealed class ElementwiseAlgorithmCompileTests : AlgorithmCompileTestBase
{
    /// <summary>
    /// The programs whose algorithm calls are compiled.
    /// </summary>
    private static readonly string[] Programs =
    [
        "TestPrograms/Algorithms/Elementwise/ElementwiseAlgorithms.cs",
    ];

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_ElementwiseAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.Cuda, Programs);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_ElementwiseAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.ROCm, Programs);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_ElementwiseAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.OpenCL, Programs);

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_ElementwiseAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.Metal, Programs);

    [SkippableFact]
    public Task CPU_ElementwiseAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.CPU, Programs);
}

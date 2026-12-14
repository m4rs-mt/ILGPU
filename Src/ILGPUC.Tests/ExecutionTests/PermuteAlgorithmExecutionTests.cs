// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PermuteAlgorithmExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Runs the ILGPU algorithm Permute, which ILGPUC compiles at each call of the
/// program: random 64-bit keys per element, sorted with RadixSortPairs as part of the
/// same call.
/// </summary>
public abstract class PermuteAlgorithmExecutionTests : ExecutionTestBase
{
    protected PermuteAlgorithmExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend)
    {
        // A 64-bit pairs sort of a million elements takes tens of seconds on the CPU
        // accelerator, more on slow CI machines
        ProgramTimeout = TimeSpan.FromMinutes(10);
    }

    /// <summary>
    /// Dense, strided and planned permutations are permutations of their inputs for
    /// lengths from one element to more than a million, and two calls permute the
    /// same input differently.
    /// </summary>
    [SkippableFact]
    public async Task PermuteAlgorithms_ProducesPermutations() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/Permute/PermuteAlgorithms.cs",
            [],
            [
                "n 1 dense True strided True planned True",
                "n 2 dense True strided True planned True",
                "n 7 dense True strided True planned True",
                "n 31 dense True strided True planned True",
                "n 1000 dense True strided True planned True",
                "n 100003 dense True strided True planned True",
                "n 1000003 dense True",
                "calls differ True",
            ]);

    /// <summary>
    /// CPU: element 0 of eight elements ends up at every position about equally
    /// often over 2000 permutations (a loose chi-square test).
    /// </summary>
    [SkippableFact]
    public async Task PermuteUniformity_IsRoughlyUniform()
    {
        Skip.If(Backend != BackendType.CPU, "A statistical check of the CPU run");
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/Permute/PermuteUniformity.cs",
            [],
            ["runs 2000 permutations True", "uniform True"]);
    }

    /// <summary>
    /// Metal: every algorithm kernel of the program is loaded again with a limit of
    /// 96 threads per group; the key kernel and the kernels of the nested pairs sort
    /// launch with groups that fit, and the results are permutations.
    /// </summary>
    [SkippableFact]
    public async Task PermuteKernelLimits_ProducesPermutations()
    {
        Skip.If(Backend != BackendType.Metal, "Loads Metal compute pipelines");
        await VerifyProgramOutputAsync(
            [
                "TestPrograms/Algorithms/Permute/PermuteKernelLimits.cs",
                AlgorithmTestSupport.KernelLimitsSource,
            ],
            [],
            [
                "max 96 auto 96",
                "n 1000 dense True strided True",
                "n 100003 dense True strided True",
            ]);
    }
}

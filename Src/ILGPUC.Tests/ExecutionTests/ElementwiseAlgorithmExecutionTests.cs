// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ElementwiseAlgorithmExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Runs the element-wise ILGPU algorithms (Initialize, Sequence, Transform, Reorder
/// and FillUniform), which ILGPUC compiles at each call of the program.
/// </summary>
public abstract class ElementwiseAlgorithmExecutionTests : ExecutionTestBase
{
    protected ElementwiseAlgorithmExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Two Transform calls with different lambdas and two Initialize calls with
    /// equal types in one program each run their own kernels and give correct
    /// results; a Transform whose target is longer than its source throws.
    /// </summary>
    [SkippableFact]
    public async Task TransformCalls_ProducesCorrectOutput() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/Elementwise/TransformCalls.cs",
            [],
            [
                "initialize 1025 1025",
                "transform 1025 1025",
                "longer target rejected target",
            ]);

    /// <summary>
    /// Every element-wise algorithm on dense and general views of several types,
    /// with lambdas and static method groups, for lengths that end inside a warp
    /// and inside a group.
    /// </summary>
    [SkippableFact]
    public async Task ElementwiseAlgorithms_ProducesCorrectOutput() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/Elementwise/ElementwiseAlgorithms.cs",
            [],
            [
                "n 1 mismatches 0",
                "n 31 mismatches 0",
                "n 33 mismatches 0",
                "n 1025 mismatches 0",
                "n 1000003 mismatches 0",
            ]);

    /// <summary>
    /// Metal: every algorithm kernel of the program is loaded again with a limit of
    /// 96 threads per group; the algorithms launch with groups that fit and give
    /// correct results.
    /// </summary>
    [SkippableFact]
    public async Task ElementwiseKernelLimits_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.Metal, "Loads Metal compute pipelines");
        await VerifyProgramOutputAsync(
            [
                "TestPrograms/Algorithms/Elementwise/ElementwiseKernelLimits.cs",
                AlgorithmTestSupport.KernelLimitsSource,
            ],
            [],
            [
                "max 96 auto 96",
                "group 96",
                "transform 1000003",
                "sequence 1000003",
            ]);
    }

    /// <summary>
    /// Cuda (advisory): a Transform whose operation is register-heavy launches with
    /// groups that fit its own kernel, whose limit is below that of the device.
    /// </summary>
    [SkippableFact]
    public async Task ElementwiseRegisterHeavy_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.Cuda, "Register pressure limits Cuda kernels");
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/Elementwise/ElementwiseRegisterHeavy.cs",
            [],
            ["user group below device True", "transform mismatches 0"]);
    }
}

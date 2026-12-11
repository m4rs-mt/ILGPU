// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpReduceRuntimeExecutionTests.cs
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
/// Warp reduce/scan execution tests with runtime-parameterized inputs.
/// Inputs are read from an <c>ArrayView</c> so the optimizer cannot fold
/// the reduction into a compile-time constant.
/// </summary>
public abstract class WarpReduceRuntimeExecutionTests : ExecutionTestBase
{
    protected WarpReduceRuntimeExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task WarpAllReduceAdd_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpAllReduceAddRuntime.cs",
            ["Kernels.WarpAllReduceAddRuntimeKernel"],
            ["10", "10", "10", "10"]);
    }

    [SkippableFact]
    public async Task WarpAllReduceMax_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpAllReduceMaxRuntime.cs",
            ["Kernels.WarpAllReduceMaxRuntimeKernel"],
            ["4", "4", "4", "4"]);
    }

    [SkippableFact]
    public async Task WarpReduceAdd_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpReduceAddRuntime.cs",
            ["Kernels.WarpReduceAddRuntimeKernel"],
            ["10", "-1", "-1", "-1"]);
    }

    [SkippableFact]
    public async Task WarpInclusiveScanAdd_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpInclusiveScanAddRuntime.cs",
            ["Kernels.WarpInclusiveScanAddRuntimeKernel"],
            ["1", "3", "6", "10"]);
    }

    [SkippableFact]
    public async Task WarpExclusiveScanAdd_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpExclusiveScanAddRuntime.cs",
            ["Kernels.WarpExclusiveScanAddRuntimeKernel"],
            ["0", "1", "3", "6"]);
    }

    /// <summary>
    /// Warp reductions and scans in one arm of a conditional expression combine
    /// the values of the lanes taking that arm only.
    /// </summary>
    [SkippableFact]
    public async Task WarpReduceInBranch_Runtime_ProducesCorrectOutput()
    {
        Skip.If(
            Backend is not (BackendType.CPU or BackendType.Metal),
            "Warp collectives in divergent control flow are undefined on " +
            Backend);
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpReduceInBranchRuntime.cs",
            [
                "Kernels.AllReduceInBranchKernel",
                "Kernels.InclusiveScanInBranchKernel",
                "Kernels.ReduceInBranchKernel",
            ],
            ["1 2 7 7", "1 2 3 7", "8"]);
    }

    /// <summary>
    /// Warp collectives in a conditional expression whose condition is uniform
    /// across the lanes are well defined on every backend, so this covers that
    /// if-conversion keeps them on the GPUs that reject the divergent variant.
    /// </summary>
    [SkippableFact]
    public async Task WarpReduceInUniformBranch_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpReduceInUniformBranchRuntime.cs",
            [
                "Kernels.AllReduceInUniformBranchKernel",
                "Kernels.InclusiveScanInUniformBranchKernel",
            ],
            ["10 10 10 10", "1 3 6 10"]);
    }
}

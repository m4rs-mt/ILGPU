// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanAlgorithmExecutionTests.cs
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
/// Runs the ILGPU algorithms InclusiveScan and ExclusiveScan, which ILGPUC compiles at
/// each call of the program.
/// </summary>
public abstract class ScanAlgorithmExecutionTests : ExecutionTestBase
{
    protected ScanAlgorithmExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// The shared source of the scan programs.
    /// </summary>
    private const string Checks = "TestPrograms/Algorithms/Scan/ScanChecks.cs";

    /// <summary>
    /// Inclusive and exclusive scans of several types and operations, in place, on
    /// strided views, into a shorter target and with planned temporary buffers, for
    /// lengths that end inside a warp, a group and a tile; a longer target throws.
    /// On a CPU device with more cores than SIMD lanes, n = 1000 launches more tiles
    /// than threads per group (the old multi-pass scan threw).
    /// </summary>
    [SkippableFact]
    public async Task ScanAlgorithms_ProducesCorrectOutput() =>
        await VerifyProgramOutputAsync(
            ["TestPrograms/Algorithms/Scan/ScanAlgorithms.cs", Checks],
            [],
            [
                "n 1 mismatches 0",
                "n 2 mismatches 0",
                "n 31 mismatches 0",
                "n 64 mismatches 0",
                "n 65 mismatches 0",
                "n 1000 mismatches 0",
                "n 1048579 mismatches 0",
                "longer target rejected target",
            ]);

    /// <summary>
    /// CPU: every scan kernel runs with groups of two threads, so the multi-pass scan
    /// launches more tiles than threads per group and scans the sums of the tiles in
    /// chunks.
    /// </summary>
    [SkippableFact]
    public async Task ScanEmulated_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.CPU, "Emulates a CPU device with groups of two");
        Skip.If(
            Environment.ProcessorCount <= AlgorithmTestSupport.EmulatedWarpSize,
            "Needs more processors than threads per group for more tiles than threads");
        CpuSimdWidth = AlgorithmTestSupport.EmulatedWarpSize;
        await VerifyProgramOutputAsync(
            ["TestPrograms/Algorithms/Scan/ScanEmulated.cs", Checks],
            [],
            [
                "tiles above group size True",
                "n 1001 mismatches 0",
                "n 65 mismatches 0",
            ]);
    }

    /// <summary>
    /// Metal: every algorithm kernel of the program is loaded again with a limit of
    /// 96 threads per group (three warps); the scans launch with groups that fit and
    /// give correct results for tiles that end inside a chunk and inside a warp.
    /// </summary>
    [SkippableFact]
    public async Task ScanKernelLimits_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.Metal, "Loads Metal compute pipelines");
        await VerifyProgramOutputAsync(
            [
                "TestPrograms/Algorithms/Scan/ScanKernelLimits.cs",
                Checks,
                AlgorithmTestSupport.KernelLimitsSource,
            ],
            [],
            [
                "max 96 auto 96",
                "group 96",
                "n 65 mismatches 0",
                "n 1000 mismatches 0",
                "n 100003 mismatches 0",
                "n 1048579 mismatches 0",
            ]);
    }

    /// <summary>
    /// The single-pass kernel, which scans use only on Cuda, launched by the program
    /// itself with the co-resident group count of the scan, so that it runs on every
    /// accelerator.
    /// </summary>
    [SkippableFact]
    public async Task ScanSinglePass_ProducesCorrectOutput() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/Scan/ScanSinglePass.cs",
            [],
            [
                "inclusive n 1 mismatches 0",
                "exclusive n 1 mismatches 0",
                "inclusive n 1000 mismatches 0",
                "exclusive n 1000 mismatches 0",
                "inclusive n 1048579 mismatches 0",
                "exclusive n 1048579 mismatches 0",
            ]);
}

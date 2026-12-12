// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortAlgorithmExecutionTests.cs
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
/// Runs the ILGPU algorithms RadixSort and RadixSortPairs, which ILGPUC compiles at
/// each call of the program.
/// </summary>
public abstract class RadixSortAlgorithmExecutionTests : ExecutionTestBase
{
    protected RadixSortAlgorithmExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend)
    {
        // The programs sort millions of elements, which takes a while on the CPU
        // accelerator
        ProgramTimeout = TimeSpan.FromMinutes(10);
    }

    /// <summary>
    /// The lengths of the sorts of the programs, which end inside a warp, inside a
    /// tile and on a tile.
    /// </summary>
    private static readonly string[] KeyLengths =
    [
        "n 1 mismatches 0",
        "n 2 mismatches 0",
        "n 33 mismatches 0",
        "n 1023 mismatches 0",
        "n 1024 mismatches 0",
        "n 1025 mismatches 0",
        "n 100003 mismatches 0",
        "n 1048579 mismatches 0",
    ];

    /// <summary>
    /// Keys of every integer type and float, ascending and descending, each a call
    /// of its own.
    /// </summary>
    [SkippableFact]
    public async Task RadixSortKeys_ProducesCorrectOutput() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/RadixSort/RadixSortKeys.cs",
            [],
            KeyLengths);

    /// <summary>
    /// Double keys, ascending and descending.
    /// </summary>
    [SkippableFact]
    public async Task RadixSortDoubleKeys_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/RadixSort/RadixSortDoubleKeys.cs",
            [],
            [
                "n 1 mismatches 0",
                "n 33 mismatches 0",
                "n 1025 mismatches 0",
                "n 100003 mismatches 0",
            ]);
    }

    /// <summary>
    /// Strided views, two calls with equal closed types, planned temporary buffers
    /// (exactly what the sort allocates), empty views and unsupported operations.
    /// </summary>
    [SkippableFact]
    public async Task RadixSortViews_ProducesCorrectOutput() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/RadixSort/RadixSortViews.cs",
            [],
            [
                "strided 33 mismatches 0 untouched 0",
                "strided 1025 mismatches 0 untouched 0",
                "strided 100003 mismatches 0 untouched 0",
                "two calls mismatches 0",
                "planned 1 mismatches 0",
                "planned 1000 mismatches 0",
                "planned 100003 mismatches 0",
                "plan exhausted True",
                "empty True",
                "bits rejected True",
            ]);

    /// <summary>
    /// RadixSortPairs is stable, sorts struct values and strided views, uses exactly
    /// its planned temporary buffers and rejects invalid views.
    /// </summary>
    [SkippableFact]
    public async Task RadixSortPairs_ProducesCorrectOutput() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/RadixSort/RadixSortPairs.cs",
            [],
            [
                "stable 1 mismatches 0",
                "stable 33 mismatches 0",
                "stable 1025 mismatches 0",
                "stable 100003 mismatches 0",
                "struct values mismatches 0",
                "strided mismatches 0 untouched 0",
                "planned mismatches 0",
                "plan exhausted True",
                "lengths rejected values",
                "empty rejected keys",
            ]);

    /// <summary>
    /// CPU: an emulated device with groups of two threads runs every radix sort
    /// kernel with many chunks per tile.
    /// </summary>
    [SkippableFact]
    public async Task RadixSortEmulated_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.CPU, "Emulates a CPU device with groups of two");
        CpuSimdWidth = AlgorithmTestSupport.EmulatedWarpSize;
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/RadixSort/RadixSortEmulated.cs",
            [],
            [
                "group 2",
                "n 1 mismatches 0",
                "n 1025 mismatches 0",
                "n 5003 mismatches 0",
                "pairs mismatches 0",
            ]);
    }

    /// <summary>
    /// Metal: every algorithm kernel of the program is loaded again with a limit of
    /// 96 threads per group; the radix sort launches with groups that fit and gives
    /// correct results for lengths that end inside a chunk and inside a warp.
    /// </summary>
    [SkippableFact]
    public async Task RadixSortKernelLimits_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.Metal, "Loads Metal compute pipelines");
        await VerifyProgramOutputAsync(
            [
                "TestPrograms/Algorithms/RadixSort/RadixSortKernelLimits.cs",
                AlgorithmTestSupport.KernelLimitsSource,
            ],
            [],
            [
                "max 96 auto 96",
                "group 96",
                "n 1025 mismatches 0",
                "n 100003 mismatches 0",
                "pairs mismatches 0",
            ]);
    }

    /// <summary>
    /// Cuda (advisory): a radix sort whose operation is register-heavy launches with
    /// groups that fit its own kernels, whose limit is below that of the device.
    /// </summary>
    [SkippableFact]
    public async Task RadixSortRegisterHeavy_ProducesCorrectOutput()
    {
        Skip.If(Backend != BackendType.Cuda, "Register pressure limits Cuda kernels");
        await VerifyProgramOutputAsync(
            "TestPrograms/Algorithms/RadixSort/RadixSortRegisterHeavy.cs",
            [],
            ["user group below device True", "sort mismatches 0"]);
    }
}

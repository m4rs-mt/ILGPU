// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelGroupingExecutionTests.cs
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
/// Launches kernels with configurations whose group size the launch chooses for the
/// loaded kernel (<c>KernelConfig.ForGroups</c> and group-size requests), on every
/// backend through the same fitting routine.
/// </summary>
public abstract class KernelGroupingExecutionTests : ExecutionTestBase
{
    protected KernelGroupingExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// ForGroups runs exactly the given number of groups of the launched size, and
    /// the requests give the documented sizes; an unsatisfiable minimum throws
    /// before the kernel runs.
    /// </summary>
    [SkippableFact]
    public async Task KernelGrouping_ProducesCorrectOutput() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/KernelGrouping/KernelGrouping.cs",
            [],
            [
                "forGroups grid 5 complete True",
                "exactly group 4 grid 25 threads 100",
                "powerOfTwo True grid 3 complete True",
                "warpMultiple True grid 2",
                "preferred group 3 threads 6",
                "minimum True",
                "rejected True launched False",
            ]);

    /// <summary>
    /// Kernels with 32-bit launch indices verify the thread count of a configuration
    /// whose group size the launch chooses after resolving it (on the CPU, too).
    /// </summary>
    [SkippableFact]
    public async Task ThirtyTwoBitForGroups_VerifiesResolvedThreads() =>
        await VerifyProgramOutputAsync(
            "TestPrograms/KernelGrouping/KernelGroupingThirtyTwoBit.cs",
            [],
            ["grouped 16", "grouped rejected True launched False"],
            new CompilationProperties(LaunchIndexBits: 32));

    /// <summary>
    /// A Metal kernel loaded again with a compiled limit of 128 and 96 threads per
    /// group: the launch fits each request to the loaded kernel.
    /// </summary>
    [SkippableFact]
    public async Task KernelGroupingLimits_FitsRequestsToTheLoadedKernel()
    {
        Skip.If(Backend != BackendType.Metal, "Loads a Metal compute pipeline");
        const string Hint =
            " Lower the minimum of the request, or write the kernel for any group " +
            "size (read Group.Dimension).";
        static string Rejected(int minimum, string multiple, int limit) =>
            "Kernel 'Kernels.RecordKernel' cannot be launched with its " +
            "group-size request: " +
            $"it needs at least {minimum} threads per group{multiple}, but the " +
            $"kernel allows at most {limit} on this accelerator (device maximum " +
            "1024)." + Hint;
        const string PowerOfTwo = " that are a power of two";
        await VerifyProgramOutputAsync(
            [
                "TestPrograms/KernelGrouping/KernelGroupingLimits.cs",
                "TestPrograms/Algorithms/Shared/AlgorithmKernelLimits.cs",
            ],
            [],
            [
                "max 128 auto 128",
                "preferred 1024 group 128 threads 256",
                "powerOfTwo group 128 threads 256",
                "powerOfTwo minimum 65 group 128 threads 256",
                Rejected(256, PowerOfTwo, 128),
                "powerOfTwo minimum 256 rejected True launched False",
                Rejected(1024, string.Empty, 128),
                "exactly 1024 rejected True launched False",
                "max 96 auto 96",
                "preferred 1024 group 96 threads 192",
                "powerOfTwo group 64 threads 128",
                Rejected(65, PowerOfTwo, 96),
                "powerOfTwo minimum 65 rejected True launched False",
                Rejected(256, PowerOfTwo, 96),
                "powerOfTwo minimum 256 rejected True launched False",
                Rejected(1024, string.Empty, 96),
                "exactly 1024 rejected True launched False",
            ]);
    }
}

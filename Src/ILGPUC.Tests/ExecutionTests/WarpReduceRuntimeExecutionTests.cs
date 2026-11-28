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
using System.Linq;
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

    /// <summary>
    /// Several reductions of 64-bit values in one block, which a target without
    /// native support lowers to shuffles one after the other, each one reducing a
    /// value that depends on the previous results.
    /// </summary>
    [SkippableFact]
    public async Task WarpReduceChain_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpReduceChainRuntime.cs",
            ["Kernels.WarpReduceChainKernel"],
            ["10 10 10 10", "46 46 46 46", "224 224 224 224", "224", "full warp True"]);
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
    /// The first lane of an exclusive scan receives the identity of the scan, also
    /// one that is not the neutral element of the operation, with the sign of a
    /// zero.
    /// </summary>
    [SkippableFact]
    public async Task WarpExclusiveScanIdentity_Runtime_FirstLaneReceivesIdentity()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpExclusiveScanIdentityRuntime.cs",
            [
                "Kernels.AddFromFiveKernel",
                "Kernels.MulFromFiveKernel",
                "Kernels.AddFromPositiveZeroKernel",
                "Kernels.AddFromNegativeZeroKernel",
                "Kernels.AddHalfFromPositiveZeroKernel",
            ],
            ["5", "5 0 0 0", "+0", "-0", "+0"]);
    }

    /// <summary>
    /// An exclusive scan applies its identity exactly once, also if it is not the
    /// neutral element of the operation: lane 0 of a warp receives the identity,
    /// and every other lane the identity combined with the values of the lanes
    /// before it, in full warps and in a short last warp of a group.
    /// </summary>
    [SkippableFact]
    public async Task WarpExclusiveScanApplyOnce_Runtime_AppliesTheIdentityOnce()
    {
        int[] sizes = [5, 8, 32, 33, 45, 64, 70];
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpExclusiveScanApplyOnceRuntime.cs",
            [
                "Kernels.AddFiveKernel",
                "Kernels.AddZeroKernel",
                "Kernels.MaxZeroKernel",
                "Kernels.XorNinetyKernel",
                "Kernels.MulTwoKernel",
                "Kernels.AndMinusTwoKernel",
                "Kernels.LongAddFiveKernel",
                "Kernels.AddRuntimeIdentityKernel",
                "Kernels.FloatAddHalfKernel",
                "Kernels.FloatMaxKernel",
            ],
            sizes.Select(size =>
                $"group {size}: five 0 zero 0 max 0 xor 0 mul 0 and 0 long 0 " +
                "runtime 0 float 0 float max 0").ToArray());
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

    /// <summary>
    /// Warp reductions and scans of integers, which CUDA (sm_80 and newer) and ROCm
    /// reduce and scan natively, and sums and prefix sums of 0 and 1, which these
    /// targets count with warp ballots, are correct in groups with a short
    /// last warp and in groups of 8, 36, 39 and 96 threads given as 2D
    /// configurations.
    /// </summary>
    [SkippableFact]
    public async Task WarpNativeCollectives_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpNativeCollectivesRuntime.cs",
            [
                "Kernels.CountOnesKernel",
                "Kernels.CountZerosKernel",
                "Kernels.ReduceCountKernel",
                "Kernels.InclusiveRankKernel",
                "Kernels.ExclusiveRankKernel",
                "Kernels.ExclusiveRankZerosKernel",
                "Kernels.InclusiveRankZerosKernel",
                "Kernels.AllReduceAddInt32Kernel",
                "Kernels.InclusiveScanAddInt32Kernel",
                "Kernels.AllReduceMinInt32Kernel",
                "Kernels.InclusiveScanMinInt32Kernel",
                "Kernels.AllReduceMaxInt32Kernel",
                "Kernels.InclusiveScanMaxInt32Kernel",
                "Kernels.AllReduceXorInt32Kernel",
                "Kernels.InclusiveScanXorInt32Kernel",
                "Kernels.AllReduceAndInt32Kernel",
                "Kernels.AllReduceOrInt32Kernel",
                "Kernels.InclusiveScanAndInt32Kernel",
                "Kernels.ReduceAddInt32Kernel",
                "Kernels.ReduceMaxInt32Kernel",
                "Kernels.ExclusiveScanAddInt32Kernel",
                "Kernels.ExclusiveScanMaxInt32Kernel",
                "Kernels.ExclusiveScanMinInt32Kernel",
                "Kernels.AllReduceMinUInt32Kernel",
                "Kernels.AllReduceMaxUInt32Kernel",
                "Kernels.InclusiveScanMinUInt32Kernel",
                "Kernels.ExclusiveScanMinUInt32Kernel",
                "Kernels.ExclusiveScanMaxUInt32Kernel",
                "Kernels.AllReduceAddInt64Kernel",
                "Kernels.AllReduceMinInt64Kernel",
                "Kernels.AllReduceMaxInt64Kernel",
                "Kernels.InclusiveScanAddInt64Kernel",
                "Kernels.InclusiveScanMaxInt64Kernel",
                "Kernels.ExclusiveScanAddInt64Kernel",
                "Kernels.ExclusiveScanMinInt64Kernel"
            ],
            [
                "count ones wrong 0",
                "count zeros wrong 0",
                "reduce count wrong 0",
                "inclusive rank wrong 0",
                "exclusive rank wrong 0",
                "exclusive rank zeros wrong 0",
                "inclusive rank zeros wrong 0",
                "all reduce add int32 wrong 0",
                "inclusive add int32 wrong 0",
                "all reduce min int32 wrong 0",
                "inclusive min int32 wrong 0",
                "all reduce max int32 wrong 0",
                "inclusive max int32 wrong 0",
                "all reduce xor int32 wrong 0",
                "inclusive xor int32 wrong 0",
                "all reduce and int32 wrong 0",
                "all reduce or int32 wrong 0",
                "inclusive and int32 wrong 0",
                "reduce add int32 wrong 0",
                "reduce max int32 wrong 0",
                "exclusive add int32 wrong 0",
                "exclusive max int32 wrong 0",
                "exclusive min int32 wrong 0",
                "all reduce min uint32 wrong 0",
                "all reduce max uint32 wrong 0",
                "inclusive min uint32 wrong 0",
                "exclusive min uint32 wrong 0",
                "exclusive max uint32 wrong 0",
                "all reduce add int64 wrong 0",
                "all reduce min int64 wrong 0",
                "all reduce max int64 wrong 0",
                "inclusive add int64 wrong 0",
                "inclusive max int64 wrong 0",
                "exclusive add int64 wrong 0",
                "exclusive min int64 wrong 0"
            ]);
    }

    /// <summary>
    /// Sums and prefix sums of 0 and 1 and integer sums in one arm of a conditional
    /// expression combine the values of the lanes taking that arm only.
    /// </summary>
    [SkippableFact]
    public async Task WarpBallotInBranch_Runtime_ProducesCorrectOutput()
    {
        Skip.If(
            Backend is not (BackendType.CPU or BackendType.Metal),
            "Warp collectives in divergent control flow are undefined on " +
            Backend);
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/WarpBallotInBranchRuntime.cs",
            [
                "Kernels.CountEvenKernel",
                "Kernels.InclusiveRankEvenKernel",
                "Kernels.ExclusiveRankEvenKernel",
                "Kernels.SumEvenKernel",
            ],
            [
                "count even wrong 0",
                "inclusive rank even wrong 0",
                "exclusive rank even wrong 0",
                "sum even wrong 0",
            ]);
    }

    /// <summary>
    /// Warp and group exclusive scans and a warp sum of 0 or 1 from a compare of a
    /// signed 8-bit or 16-bit value with a constant, in groups of one warp and, for
    /// the group scans, of two warps: the Metal compiler gets a SIMD-group vote of
    /// such a compare wrong, but not a SIMD-group sum or prefix sum of it.
    /// </summary>
    [SkippableFact]
    public async Task NarrowCompareScans_Runtime_ProducesCorrectOutput()
    {
        // The CPU runs groups of one warp only
        string twoWarps = Backend == BackendType.CPU ? "skipped" : "0";
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpReduceRuntime/NarrowCompareScansRuntime.cs",
            [
                "Kernels.ShortExclusiveScan",
                "Kernels.ShortAllReduce",
                "Kernels.ShortGroupExclusiveScan",
                "Kernels.SByteExclusiveScan",
                "Kernels.SByteAllReduce",
                "Kernels.SByteGroupExclusiveScan",
            ],
            [
                "ShortExclusiveScan 0",
                "ShortAllReduce 0",
                "ShortGroupExclusiveScan 0",
                "SByteExclusiveScan 0",
                "SByteAllReduce 0",
                "SByteGroupExclusiveScan 0",
                $"ShortGroupExclusiveScan 2 warps {twoWarps}",
                $"SByteGroupExclusiveScan 2 warps {twoWarps}",
            ]);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpExecutionTests.cs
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

public abstract class WarpExecutionTests : ExecutionTestBase
{
    protected WarpExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task WarpBarrier_ProducesCorrectOutput()
    {
        // data[i] = i, warp barrier, data[i] = data[i] + 1 → [1,2,3,4]
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpBarrier.cs",
            ["Kernels.WarpBarrierKernel"],
            ["1", "2", "3", "4"]);
    }

    [SkippableFact]
    public async Task WarpSize_ProducesOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/Warp/WarpSize.cs",
            ["Kernels.WarpSizeKernel"]);

        Assert.Equal(0, result.ExitCode);
        Assert.False(result.TimedOut, "Process timed out");
        Assert.Equal(4, result.StdOutLines.Length);
    }

    [SkippableFact]
    public async Task WarpLaneIdx_ProducesCorrectOutput()
    {
        // 20 threads: data[0..3] = 0 1 2 3, then the number of i with
        // data[i] != i % Warp.Dimension.
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpLaneIdx.cs",
            ["Kernels.WarpLaneIdxKernel"],
            ["0", "1", "2", "3", "0"]);
    }

    /// <summary>
    /// A warp barrier that only the first warp of each group reaches, while the
    /// other warps wait for it to pass.
    /// </summary>
    [SkippableFact]
    public async Task WarpBarrierDivergent_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpBarrierDivergent.cs",
            ["Kernels.WarpBarrierDivergentKernel"],
            ["17", "16", "15", "14", "13", "12", "11", "10", "0"]);
    }

    /// <summary>
    /// The warps of a group take a WarpSpinLock in turn without blocking the
    /// warp that holds it.
    /// </summary>
    [SkippableFact]
    public async Task WarpSpinLockGroups_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpSpinLockGroups.cs",
            ["Kernels.WarpSpinLockGroupsKernel"],
            ["lanes 128", "threads 128"]);
    }

    /// <summary>
    /// Shuffles, broadcasts, reductions and scans of values taken directly from
    /// the thread indices, which differ per thread.
    /// </summary>
    [SkippableFact]
    public async Task WarpShuffleKinds_ProducesCorrectOutput()
    {
        // Groups wider than a warp cannot synchronize on the CPU backend
        var broadcast = Backend == BackendType.CPU
            ? "warp index broadcast skipped"
            : "warp index broadcast mismatches 0";
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpShuffleKinds.cs",
            [
                "Kernels.WarpShuffleKindsKernel",
                "Kernels.IndexShuffleKernel",
                "Kernels.WarpIndexBroadcastKernel",
            ],
            ["warp mismatches 0", "index mismatches 0", broadcast]);
    }

    /// <summary>
    /// Inclusive and exclusive warp scans with Min, Max, And, Or and Xor, with
    /// identities that are not zero, of integers and bytes.
    /// </summary>
    [SkippableFact]
    public async Task WarpScanKinds_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpScanKinds.cs",
            [
                "Kernels.WarpScanKindsKernel",
                "Kernels.ByteScanKernel",
                "Kernels.WidenedKernel",
            ],
            [
                "inclusive mismatches 0",
                "exclusive mismatches 0",
                "byte mismatches 0",
                "widening mismatches 0",
            ]);
    }

    /// <summary>
    /// Warp.ShuffleDown, Warp.ShuffleUp, Warp.ShuffleXor and Warp.Shuffle return
    /// the own value of a lane whose source lane lies outside the warp.
    /// </summary>
    [SkippableFact]
    public async Task WarpShuffleOutOfRange_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpShuffleOutOfRange.cs",
            [
                "Kernels.WarpShuffleOutOfRangeKernel",
                "Kernels.WarpShuffleXorLaneOutOfRangeKernel",
            ],
            [
                "int mismatches 0",
                "long mismatches 0",
                "float mismatches 0",
                "struct mismatches 0",
                "xor and lane int mismatches 0",
                "xor and lane long mismatches 0",
                "xor and lane float mismatches 0",
                "xor and lane struct mismatches 0",
            ]);
    }

    /// <summary>
    /// Warp shuffles of 64-bit integers.
    /// </summary>
    [SkippableFact]
    public async Task WarpShuffleLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpShuffleLong.cs",
            ["Kernels.WarpShuffleLongKernel"],
            ["8589934603", "12884901900", "17179869197", "4294967306"]);
    }

    /// <summary>
    /// Warp.Permute yields a permutation of the values of each warp.
    /// </summary>
    [SkippableFact]
    public async Task WarpPermute_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpPermute.cs",
            ["Kernels.WarpPermuteKernel"],
            ["permutation mismatches 0", "moved True"]);
    }

    /// <summary>
    /// Warp shuffles and broadcasts move System.Half values bit for bit,
    /// including signed zeros, infinities, NaN payloads and subnormals.
    /// </summary>
    [SkippableFact]
    public async Task WarpShuffleHalf_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpShuffleHalf.cs",
            ["Kernels.WarpShuffleHalfKernel"],
            [
                "shuffle mismatches 0",
                "shuffle xor mismatches 0",
                "shuffle down mismatches 0",
                "shuffle up mismatches 0",
                "broadcast mismatches 0",
            ]);
    }

    /// <summary>
    /// Warp predicate barriers for three launch sizes, a global-memory exchange
    /// between lanes around an unused <c>Warp.BarrierPopCount</c>, and predicate
    /// barriers in a loop. The memory ordering of the barriers is pinned by the
    /// backend source tests, not by this test. Every line is a mismatch count, so the
    /// output is the same for every warp and group size.
    /// </summary>
    [SkippableFact]
    public async Task WarpPredicateBarrier_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.PredicateBarriers);
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpPredicateBarrier.cs",
            [
                "Kernels.WarpPredicateBarrierKernel",
                "Kernels.WarpPredicateBarrierExchangeKernel",
                "Kernels.WarpPredicateBarrierLoopKernel",
            ],
            ["0", "0", "0", "0", "0", "0", "0", "0", "0"]);
    }

    /// <summary>
    /// Warp prefix sums of values that are 0 or 1, which CUDA and ROCm count with
    /// warp ballots, in implicitly grouped 2D and 3D launches, which run as linear
    /// launches: the program checks the ranks of the rebuilt 2D and 3D index. The
    /// CPU runs the same lanes and checks the program.
    /// </summary>
    [SkippableFact]
    public async Task WarpBallotRanksMultiDim_ProducesCorrectOutput()
    {
        Skip.If(
            Backend is not (BackendType.CPU or BackendType.Cuda or BackendType.ROCm),
            "The blocks of implicitly grouped 2D and 3D launches on this backend " +
            "are not checked against the CUDA block shapes yet");
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpBallotRanksMultiDim.cs",
            ["Kernels.Ranks2DKernel", "Kernels.Ranks3DKernel"],
            ["2D rank mismatches 0", "3D rank mismatches 0"]);
    }

    /// <summary>
    /// Warp.BarrierPopCount of compares of signed 16-bit and 8-bit values with
    /// constants (the Metal compiler gets a SIMD-group vote of such a compare
    /// wrong, but not a SIMD-group sum of it), and a lowered 64-bit warp
    /// all-reduce, which counts the running lanes.
    /// </summary>
    [SkippableFact]
    public async Task WarpBarrierPopCountNarrowCompare_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.PredicateBarriers);
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/WarpBarrierPopCountNarrowCompare.cs",
            [
                "Kernels.ShortPopCount",
                "Kernels.SBytePopCount",
                "Kernels.LongAllReduce",
            ],
            ["ShortPopCount 0", "SBytePopCount 0", "LongAllReduce 0"]);
    }

    /// <summary>
    /// Broadcasts, shuffles, reductions and scans of byte, sbyte, ushort and short
    /// values with the top bit set extend their results with the signedness of
    /// their types.
    /// </summary>
    [SkippableFact]
    public async Task SmallIntBroadcastShuffle_ProducesCorrectOutput()
    {
        string[] types = ["byte", "sbyte", "ushort", "short"];
        string[] collectives =
        [
            "Group.Broadcast",
            "Warp.Broadcast",
            "Warp.Shuffle",
            "Warp.ShuffleDown",
            "Warp.ShuffleUp",
            "Warp.ShuffleXor",
            "Warp.AllReduce",
            "Warp.InclusiveScan",
            "Group.AllReduce",
            "Group.ExclusiveScan",
        ];
        await VerifyProgramOutputAsync(
            "TestPrograms/Warp/SmallIntBroadcastShuffle.cs",
            ["Kernels.SmallIntBroadcastShuffleKernel"],
            [
                .. types.SelectMany(type => collectives.Select(
                    collective => $"{type} {collective} mismatches 0")),
            ]);
    }
}

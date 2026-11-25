// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpRadixSortRuntimeExecutionTests.cs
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
/// Warp radix sort execution tests with runtime-parameterized inputs.
/// Inputs are read from an <c>ArrayView</c> so the optimizer cannot fold
/// the sort into a compile-time constant.
/// </summary>
public abstract class WarpRadixSortRuntimeExecutionTests : ExecutionTestBase
{
    protected WarpRadixSortRuntimeExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task WarpRadixSortAscendingInt32_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpRadixSortRuntime/" +
                "WarpRadixSortAscendingInt32Runtime.cs",
            ["Kernels.WarpRadixSortAscendingInt32RuntimeKernel"],
            ["1", "2", "3", "4", "5", "6", "7", "8"]);
    }

    [SkippableFact]
    public async Task WarpRadixSortDescendingInt32_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpRadixSortRuntime/" +
                "WarpRadixSortDescendingInt32Runtime.cs",
            ["Kernels.WarpRadixSortDescendingInt32RuntimeKernel"],
            ["8", "7", "6", "5", "4", "3", "2", "1"]);
    }

    /// <summary>
    /// Float keys sort negative values by magnitude before positive ones, in both
    /// directions, including keys that differ only in their lowest bit and -0
    /// before +0.
    /// </summary>
    [SkippableFact]
    public async Task WarpRadixSortFloat_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpRadixSortRuntime/WarpRadixSortFloatRuntime.cs",
            [
                "Kernels.WarpRadixSortFloatRuntimeAscendingKernel",
                "Kernels.WarpRadixSortFloatRuntimeDescendingKernel"
            ],
            [
                "-100.25", "-1.0000001", "-1", "-0", "0", "1", "1.0000001", "3.5",
                "3.5", "1.0000001", "1", "0", "-0", "-1", "-1.0000001", "-100.25"
            ]);
    }

    /// <summary>
    /// Double keys sort negative values by magnitude before positive ones, in both
    /// directions, including keys that differ only in their lowest bit and -0
    /// before +0.
    /// </summary>
    [SkippableFact]
    public async Task WarpRadixSortDouble_Runtime_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpRadixSortRuntime/WarpRadixSortDoubleRuntime.cs",
            [
                "Kernels.WarpRadixSortDoubleRuntimeAscendingKernel",
                "Kernels.WarpRadixSortDoubleRuntimeDescendingKernel"
            ],
            [
                "-100.25", "-1.0000000000000002", "-1", "-0", "0", "1",
                "1.0000000000000002", "3.5",
                "3.5", "1.0000000000000002", "1", "0", "-0", "-1",
                "-1.0000000000000002", "-100.25"
            ]);
    }

    /// <summary>
    /// Half keys sort negative values by magnitude before positive ones, in both
    /// directions, including keys that differ only in their lowest bit and -0
    /// before +0.
    /// </summary>
    [SkippableFact]
    public async Task WarpRadixSortHalf_Runtime_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float16);
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpRadixSortRuntime/WarpRadixSortHalfRuntime.cs",
            [
                "Kernels.WarpRadixSortHalfRuntimeAscendingKernel",
                "Kernels.WarpRadixSortHalfRuntimeDescendingKernel"
            ],
            [
                "-100.25", "-1.001", "-1", "-0", "0", "1", "1.001", "3.5",
                "3.5", "1.001", "1", "0", "-0", "-1", "-1.001", "-100.25"
            ]);
    }

    /// <summary>
    /// The lanes of a warp that runs fewer lanes than the warp size, the last warp
    /// of an implicitly grouped launch or of a group whose size is not a multiple of
    /// the warp size, sort the values of the running lanes, for 32-bit keys in both
    /// directions and for 64-bit keys, as do the lanes of full warps.
    /// </summary>
    [SkippableFact]
    public async Task WarpRadixSort_RunningLanes_ProducesCorrectOutput()
    {
        string[] sizes = ["5", "19", "33", "one warp", "two warps"];
        string[] kinds = ["int32 ascending", "int32 descending", "int64 ascending"];
        // The CPU groups are a warp of up to 8 lanes
        string[] groupSizes = Backend == BackendType.CPU ? ["5", "one warp"] : sizes;
        var expected = new string[(sizes.Length + groupSizes.Length) * kinds.Length];
        int line = 0;
        foreach (var (launch, launchSizes) in
            new[] { ("implicit", sizes), ("group", groupSizes) })
        {
            foreach (var size in launchSizes)
            {
                foreach (var kind in kinds)
                    expected[line++] = $"{kind} {launch} {size} wrong 0";
            }
        }
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpRadixSortRuntime/WarpRadixSortRunningLanes.cs",
            [
                "Kernels.ImplicitAscendingInt32Kernel",
                "Kernels.ImplicitDescendingInt32Kernel",
                "Kernels.ImplicitAscendingInt64Kernel",
                "Kernels.GroupAscendingInt32Kernel",
                "Kernels.GroupDescendingInt32Kernel",
                "Kernels.GroupAscendingInt64Kernel"
            ],
            expected);
    }

    /// <summary>
    /// Warp radix sorts of signed and unsigned 8-bit keys and shuffles of 8-bit
    /// values compile and produce the values of the running lanes of every warp.
    /// </summary>
    [SkippableFact]
    public async Task WarpRadixSortInt8_Runtime_ProducesCorrectOutput()
    {
        string[] sizes = ["5", "19", "one warp", "two warps"];
        string[] kinds =
            ["int8 ascending", "uint8 ascending", "uint8 descending", "int8 shuffle"];
        var expected = new string[sizes.Length * kinds.Length];
        int line = 0;
        foreach (var size in sizes)
        {
            foreach (var kind in kinds)
                expected[line++] = $"{kind} {size} wrong 0";
        }
        await VerifyProgramOutputAsync(
            "TestPrograms/WarpRadixSortRuntime/WarpRadixSortInt8Runtime.cs",
            [
                "Kernels.AscendingInt8Kernel",
                "Kernels.AscendingUInt8Kernel",
                "Kernels.DescendingUInt8Kernel",
                "Kernels.ShuffleInt8Kernel"
            ],
            expected);
    }
}

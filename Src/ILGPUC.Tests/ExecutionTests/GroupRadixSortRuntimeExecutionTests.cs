// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupRadixSortRuntimeExecutionTests.cs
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
/// Group radix sort execution tests with runtime-parameterized inputs.
/// Inputs are read from an <c>ArrayView</c> so the optimizer cannot fold
/// the sort into a compile-time constant.
/// </summary>
public abstract class GroupRadixSortRuntimeExecutionTests : ExecutionTestBase
{
    protected GroupRadixSortRuntimeExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task GroupRadixSortAscendingInt32_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupRadixSortRuntime/" +
                "GroupRadixSortAscendingInt32Runtime.cs",
            ["Kernels.GroupRadixSortAscendingInt32RuntimeKernel"],
            ["1", "2", "3", "4", "5", "6", "7", "8"]);
    }

    /// <summary>
    /// Group radix sort of scrambled values for several group sizes, of
    /// several warps where the device allows.
    /// </summary>
    [SkippableFact]
    public async Task GroupRadixSortGroupSizes_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupRadixSortRuntime/GroupRadixSortGroupSizes.cs",
            ["Kernels.GroupRadixSortGroupSizesKernel"],
            ["unsorted 0", "lost 0"]);
    }

    /// <summary>
    /// Group radix sort over groups whose last warp has fewer lanes than the
    /// group has warps, over groups of full warps and over every group size up
    /// to the maximum, ascending, descending, with duplicates and in a loop.
    /// </summary>
    [SkippableFact]
    public async Task GroupRadixSortPartialWarps_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupRadixSortRuntime/GroupRadixSortPartialWarps.cs",
            ["Kernels.GroupRadixSortPartialWarpsKernel"],
            [
                "group 33: ascending 0 descending 0 duplicates 0 loop 0",
                "group 65: ascending 0 descending 0 duplicates 0 loop 0",
                "group 97: ascending 0 descending 0 duplicates 0 loop 0",
                "group 130: ascending 0 descending 0 duplicates 0 loop 0",
                "full warps: ascending 0 descending 0 duplicates 0 loop 0",
                "all sizes: wrong 0",
            ]);
    }

    /// <summary>
    /// Float keys sort negative values by magnitude before positive ones, including
    /// keys that differ only in their lowest bit and -0 before +0.
    /// </summary>
    [SkippableFact]
    public async Task GroupRadixSortFloat_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupRadixSortRuntime/GroupRadixSortFloatRuntime.cs",
            ["Kernels.GroupRadixSortFloatRuntimeKernel"],
            [
                "-100.25", "-1.0000001", "-1", "-0", "0", "1", "1.0000001", "3.5"
            ]);
    }

    /// <summary>
    /// Float keys sorted in descending order: the largest key comes first, so +0
    /// comes before -0 and the keys that differ only in their lowest bit are
    /// ordered by magnitude, the opposite of the ascending sort.
    /// </summary>
    [SkippableFact]
    public async Task GroupRadixSortDescendingFloat_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupRadixSortRuntime/GroupRadixSortDescendingFloatRuntime.cs",
            ["Kernels.GroupRadixSortDescendingFloatRuntimeKernel"],
            [
                "3.5", "1.0000001", "1", "0", "-0", "-1", "-1.0000001", "-100.25"
            ]);
    }

    /// <summary>
    /// Group radix sorts by 31, 7 and 2 key bits: an odd number of bits ends with
    /// a pass by one bit.
    /// </summary>
    [SkippableFact]
    public async Task GroupRadixSortOddBits_ProducesCorrectOutput()
    {
        int[] sizes = [1, 5, 8, 32, 33, 100, 257, 1024];
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupRadixSortRuntime/GroupRadixSortOddBits.cs",
            ["Kernels.GroupRadixSortOddBitsKernel"],
            sizes.Select(size => $"group {size}: bits31 0 bits7 0 bits2 0").ToArray());
    }

    /// <summary>
    /// A group radix sort whose operation returns digits with bits beyond the bit
    /// mask it is given: the sort masks the digits.
    /// </summary>
    [SkippableFact]
    public async Task GroupRadixSortUnmaskedDigit_ProducesCorrectOutput()
    {
        int[] sizes = [1, 5, 8, 32, 33, 100, 257, 1024];
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupRadixSortRuntime/GroupRadixSortUnmaskedDigit.cs",
            ["Kernels.GroupRadixSortUnmaskedDigitKernel"],
            sizes.Select(size => $"group {size}: unmasked 0").ToArray());
    }

    /// <summary>
    /// Group radix sorts of 8-, 16-, 32- and 64-bit keys, signed and unsigned,
    /// ascending and descending, in groups of one and of several warps.
    /// </summary>
    [SkippableFact]
    public async Task GroupRadixSortKeyWidths_ProducesCorrectOutput()
    {
        int[] sizes = [1, 8, 32, 33, 96, 257, 1024];
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupRadixSortRuntime/GroupRadixSortKeyWidths.cs",
            [
                "Kernels.GroupRadixSortInt8Kernel",
                "Kernels.GroupRadixSortInt16Kernel",
                "Kernels.GroupRadixSortUInt32Kernel",
                "Kernels.GroupRadixSortInt64Kernel",
                "Kernels.GroupRadixSortUInt64Kernel",
            ],
            sizes.Select(size =>
                $"group {size}: int8 0 int16 0 uint32 0 int64 0 uint64 0").ToArray());
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupScanRuntimeExecutionTests.cs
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
/// Group scan execution tests with runtime-parameterized inputs.
/// Inputs are read from an <c>ArrayView</c> so the optimizer cannot fold
/// the scan into a compile-time constant.
/// </summary>
public abstract class GroupScanRuntimeExecutionTests : ExecutionTestBase
{
    protected GroupScanRuntimeExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task GroupInclusiveScanAdd_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupScanRuntime/GroupInclusiveScanAddRuntime.cs",
            ["Kernels.GroupInclusiveScanAddRuntimeKernel"],
            ["1", "3", "6", "10"]);
    }

    [SkippableFact]
    public async Task GroupExclusiveScanAdd_Runtime_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupScanRuntime/GroupExclusiveScanAddRuntime.cs",
            ["Kernels.GroupExclusiveScanAddRuntimeKernel"],
            ["0", "1", "3", "6"]);
    }

    /// <summary>
    /// Group scans with identities that are and are not the neutral element of
    /// the operation, in groups of one warp, of a full and a short last warp and
    /// of several warps: a scan applies its identity exactly once, also to the
    /// result of an inclusive scan and of every thread of an exclusive scan.
    /// </summary>
    [SkippableFact]
    public async Task GroupScanIdentity_Runtime_AppliesTheIdentityOnce()
    {
        int[] sizes = [8, 32, 33, 64, 65, 256];
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupScanRuntime/GroupScanIdentityRuntime.cs",
            [
                "Kernels.ExclusiveAddFiveKernel",
                "Kernels.InclusiveAddFiveKernel",
                "Kernels.ExclusiveAddZeroKernel",
                "Kernels.InclusiveAddZeroKernel",
                "Kernels.ExclusiveMaxZeroKernel",
                "Kernels.ExclusiveFloatAddHalfKernel",
                "Kernels.ExclusiveFloatMinKernel",
                "Kernels.InclusiveMaxThirtyKernel",
                "Kernels.InclusiveFloatAddHalfKernel",
                "Kernels.InclusiveXorSixKernel",
                "Kernels.ExclusiveOrSixteenKernel",
                "Kernels.InclusiveAndMinusTwoKernel",
                "Kernels.InclusiveMaxUniformKernel",
            ],
            sizes.Select(size =>
                $"group {size}: exclusive five 0 inclusive five 0 exclusive zero 0 " +
                "inclusive zero 0 max 0 float 0 float min 0 inclusive max 0 " +
                "inclusive float 0 xor 0 or 0 and 0 uniform max 0").ToArray());
    }

    /// <summary>
    /// Group scans with identities that are not the neutral element of the
    /// operation, of the narrow, unsigned, 64-bit and half types: the neutral
    /// elements of these types, which a lowered group scan scans its warps from,
    /// are sign-extended raw values or bit patterns.
    /// </summary>
    [SkippableFact]
    public async Task GroupScanIdentity_Types_AppliesTheIdentityOnce()
    {
        int[] sizes = [8, 32, 33, 64, 65, 256];
        await VerifyProgramOutputAsync(
            "TestPrograms/GroupScanRuntime/GroupScanIdentityTypesRuntime.cs",
            [
                "Kernels.ShortMaxKernel",
                "Kernels.ShortMinKernel",
                "Kernels.UShortMinKernel",
                "Kernels.ULongMinKernel",
                "Kernels.ULongMaxKernel",
                "Kernels.LongMaxKernel",
                "Kernels.LongMinKernel",
                "Kernels.HalfMaxKernel",
                "Kernels.HalfMinKernel",
                "Kernels.ByteMinKernel",
            ],
            sizes.Select(size =>
                $"group {size}: short max 0 short min 0 ushort min 0 ulong min 0 " +
                "ulong max 0 long max 0 long min 0 half max 0 half min 0 " +
                "byte min 0").ToArray());
    }
}

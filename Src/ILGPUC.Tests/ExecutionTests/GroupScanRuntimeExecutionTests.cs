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
    /// Group scans with identities that are not the neutral element of the
    /// operation, in groups of one warp, of a full and a short last warp and of
    /// several warps: an exclusive scan gives the identity to the first thread
    /// only, and an inclusive scan does not use it.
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
            ],
            sizes.Select(size =>
                $"group {size}: exclusive five 0 inclusive five 0 exclusive zero 0 " +
                "inclusive zero 0 max 0 float 0 float min 0").ToArray());
    }
}

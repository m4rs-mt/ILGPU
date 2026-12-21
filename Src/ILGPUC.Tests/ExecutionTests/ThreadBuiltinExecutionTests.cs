// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ThreadBuiltinExecutionTests.cs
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

public abstract class ThreadBuiltinExecutionTests : ExecutionTestBase
{
    protected ThreadBuiltinExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task AllBuiltins_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ThreadBuiltin/AllBuiltins.cs",
            ["Kernels.AllBuiltinsKernel"],
            ["0", "1", "2", "3"]);
    }

    [SkippableFact]
    public async Task ImplicitIndexInvariants_ProducesCorrectOutput()
    {
        // Index1D launches of 1, 20, 37, 100 and 300 threads plus a 7x5 Index2D
        // and a 3x4x5 Index3D launch. Each line is "size unrecorded errorBits";
        // the last line checks accelerator.WarpSize == Warp.Dimension.
        await VerifyProgramOutputAsync(
            "TestPrograms/ThreadBuiltin/ImplicitIndexInvariants.cs",
            [
                "Kernels.Index1DInvariantsKernel",
                "Kernels.Index2DInvariantsKernel",
                "Kernels.Index3DInvariantsKernel",
            ],
            [
                "1 0 0", "20 0 0", "37 0 0", "100 0 0", "300 0 0",
                "7x5 0 0", "3x4x5 0 0", "True",
            ]);
    }

    [SkippableFact]
    public async Task GroupedKernelIndexInvariants_ProducesCorrectOutput()
    {
        // KernelConfig launches of 13 groups of a kernel that takes a
        // KernelIndex, with a requested group size of 6 and 48 (clamped to
        // MaxNumThreadsPerGroup). Each line is "groupSize unrecorded errorBits".
        await VerifyProgramOutputAsync(
            "TestPrograms/ThreadBuiltin/GroupedKernelIndexInvariants.cs",
            ["Kernels.KernelIndexInvariantsKernel"],
            ["6 0 0", "48 0 0"]);
    }

    [SkippableFact]
    public async Task GroupedSharedMemoryInvariants_ProducesCorrectOutput()
    {
        // KernelConfig launches of 13 groups of a kernel without an index
        // parameter that exchanges values through shared memory across a
        // Group.Barrier and calls Group.AllReduce.
        await VerifyProgramOutputAsync(
            "TestPrograms/ThreadBuiltin/GroupedSharedMemoryInvariants.cs",
            ["Kernels.SharedMemoryInvariantsKernel"],
            ["6 0 0", "48 0 0"]);
    }
}

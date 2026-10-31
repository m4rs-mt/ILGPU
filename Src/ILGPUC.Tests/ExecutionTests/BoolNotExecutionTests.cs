// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolNotExecutionTests.cs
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

public abstract class BoolNotExecutionTests : ExecutionTestBase
{
    protected BoolNotExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task NoInlineCallNot_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BoolNot/NoInlineCallNot.cs",
            ["Kernels.NoInlineCallNotKernel"],
            ["1", "0", "0", "0", "2", "1", "1", "1",
             "1", "0", "0", "0", "2", "1", "1", "1"]);
    }

    [SkippableFact]
    public async Task BoolFieldNot_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BoolNot/BoolFieldNot.cs",
            ["Kernels.BoolFieldNotKernel"],
            ["10", "0", "-1", "1", "30", "0", "-1", "1"]);
    }

    [SkippableFact]
    public async Task NegatedCompare_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BoolNot/NegatedCompare.cs",
            ["Kernels.NegatedCompareKernel"],
            ["0", "0", "0", "0", "1", "1", "1", "1"]);
    }

    [SkippableFact]
    public async Task UniformFlagNot_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BoolNot/UniformFlagNot.cs",
            ["Kernels.UniformFlagNotKernel"],
            ["1", "0", "1", "0", "1", "0", "1", "0"]);
    }

    [SkippableFact]
    public async Task ShortCircuitFlag_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BoolNot/ShortCircuitFlag.cs",
            ["Kernels.ShortCircuitFlagKernel"],
            ["1", "1", "0", "0", "0", "1", "1", "0",
             "0", "1", "1", "0", "0", "0", "1", "1"]);
    }
}

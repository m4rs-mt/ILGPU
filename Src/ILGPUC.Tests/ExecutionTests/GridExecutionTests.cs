// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GridExecutionTests.cs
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

public abstract class GridExecutionTests : ExecutionTestBase
{
    protected GridExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task GridDimension_ProducesCorrectOutput()
    {
        // Four threads form a single group on every backend.
        await VerifyProgramOutputAsync(
            "TestPrograms/Grid/GridDimension.cs",
            ["Kernels.GridDimensionKernel"],
            ["1", "1", "1", "1"]);
    }

    [SkippableFact]
    public async Task GridIndex_ProducesCorrectOutput()
    {
        // Four threads form a single group on every backend.
        await VerifyProgramOutputAsync(
            "TestPrograms/Grid/GridIndex.cs",
            ["Kernels.GridIndexKernel"],
            ["0", "0", "0", "0"]);
    }
}

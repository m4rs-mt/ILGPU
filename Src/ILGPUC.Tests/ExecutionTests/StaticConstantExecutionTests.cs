// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticConstantExecutionTests.cs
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

public abstract class StaticConstantExecutionTests : ExecutionTestBase
{
    protected StaticConstantExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Static readonly fields of every primitive type, of enums of every
    /// underlying integer type and of a structure with char fields read the
    /// values that .NET reads.
    /// </summary>
    [SkippableFact]
    public async Task StaticReadonlyConstants_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/StaticConstant/StaticReadonlyConstants.cs",
            ["Kernels.StaticReadonlyConstantsKernel"],
            ["mismatches 0"]);
    }
}

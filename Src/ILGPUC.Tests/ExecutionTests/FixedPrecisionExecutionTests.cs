// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedPrecisionExecutionTests.cs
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
/// The fixed-point types and their vector types in kernels. Every test prints the raw
/// values of the results.
/// </summary>
public abstract class FixedPrecisionExecutionTests : ExecutionTestBase
{
    protected FixedPrecisionExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Abs, Min and Max of the fixed-point vector types keep the scale of the
    /// elements.
    /// </summary>
    [SkippableFact]
    public async Task FixedVectorMinMaxAbs_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FixedPrecision/FixedVectorMinMaxAbs.cs",
            ["Kernels.FixedVectorMinMaxAbsKernel"],
            [
                "75", "30", "-75", "-15", "-30", "30",
                "75000000000", "30", "-75000000000", "-15", "-30000000000", "30",
                "0", "0", "0", "0", "0", "0",
                "0", "0", "0", "0", "0", "0",
                "175", "70", "70", "-70", "175", "35",
                "175000000000", "70", "70000000000", "-70", "175000000000", "35",
                "525", "210", "210", "-210", "525", "105",
                "525000000000", "210", "210000000000", "-210", "525000000000", "105"
            ]);
    }
}

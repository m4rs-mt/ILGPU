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

    /// <summary>
    /// Every integer type converts to the fixed-point types as the same number, and
    /// the conversion to the 64-bit types does not overflow in 32 bits.
    /// </summary>
    [SkippableFact]
    public async Task IntegerToFixed_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FixedPrecision/IntegerToFixed.cs",
            ["Kernels.IntegerToFixedKernel"],
            [
                "-300", "-300", "0", "-3000000", "0", "-300000000", "-3000000000", "0",
                "0", "100", "-3",
                "0", "0", "30000", "0", "300", "0", "0", "30000", "300", "100", "0",
                "700", "700", "100000", "7000000", "1000", "700000000", "7000000000",
                "100000", "1000", "100", "7",
                "2100", "2100", "240000", "21000000", "2400", "2100000000",
                "21000000000", "240000", "2400", "100", "21"
            ]);
    }

    /// <summary>
    /// The TryConvertFrom methods convert from the other fixed-point types and from
    /// the own type instead of failing.
    /// </summary>
    [SkippableFact]
    public async Task FixedTryConvertFrom_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/FixedPrecision/FixedTryConvertFrom.cs",
            ["Kernels.FixedTryConvertFromKernel"],
            [
                "-370", "-303000000", "-21", "-300",
                "0", "0", "0", "0",
                "864", "707000000", "49", "700",
                "2592", "2121000000", "147", "2100"
            ]);
    }
}

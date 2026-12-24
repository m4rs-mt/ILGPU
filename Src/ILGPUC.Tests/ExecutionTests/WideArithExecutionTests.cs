// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WideArithExecutionTests.cs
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

public abstract class WideArithExecutionTests : ExecutionTestBase
{
    protected WideArithExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task WordAddition_ProducesCorrectOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/WideArith/WordAddition.cs",
            ["Kernels.Add256Kernel"]);

        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(10, result.StdOutLines.Length);
        Assert.Equal("VERIFICATION: PASS", result.StdOutLines[^1]);
    }

    [SkippableFact]
    public async Task WordSubtraction_ProducesCorrectOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/WideArith/WordSubtraction.cs",
            ["Kernels.Sub256Kernel"]);

        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(10, result.StdOutLines.Length);
        Assert.Equal("VERIFICATION: PASS", result.StdOutLines[^1]);
    }

    [SkippableFact]
    public async Task WordMultiplication_ProducesCorrectOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/WideArith/WordMultiplication.cs",
            ["Kernels.Mul256Kernel"]);

        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(10, result.StdOutLines.Length);
        Assert.Equal("VERIFICATION: PASS", result.StdOutLines[^1]);
    }

    [SkippableFact]
    public async Task WordBitwiseOperations_ProducesCorrectOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/WideArith/WordBitwiseOperations.cs",
            ["Kernels.BitwiseAndKernel", "Kernels.BitwiseOrKernel",
             "Kernels.BitwiseXorKernel", "Kernels.BitwiseNotKernel"]);

        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(34, result.StdOutLines.Length);
        Assert.Equal("VERIFICATION: PASS", result.StdOutLines[^1]);
    }

    [SkippableFact]
    public async Task WordShifts_ProducesCorrectOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/WideArith/WordShifts.cs",
            ["Kernels.LeftShiftKernel", "Kernels.RightShiftKernel"]);

        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(18, result.StdOutLines.Length);
        Assert.Equal("VERIFICATION: PASS", result.StdOutLines[^1]);
    }

    [SkippableFact]
    public async Task WordComparisons_ProducesCorrectOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/WideArith/WordComparisons.cs",
            ["Kernels.EqualKernel", "Kernels.LessThanKernel", "Kernels.GreaterThanKernel",
             "Kernels.LessThanOrEqualKernel", "Kernels.GreaterThanOrEqualKernel",
             "Kernels.NotEqualKernel"]);

        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(10, result.StdOutLines.Length);
        Assert.Equal("VERIFICATION: PASS", result.StdOutLines[^1]);
    }

    [SkippableFact]
    public async Task WordStatistics_ProducesCorrectOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/WideArith/WordStatistics.cs",
            ["Kernels.PopulationCountKernel", "Kernels.LeadingZeroCountKernel",
             "Kernels.TrailingZeroCountKernel"]);

        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(26, result.StdOutLines.Length);
        Assert.Equal("VERIFICATION: PASS", result.StdOutLines[^1]);
    }

    [SkippableFact]
    public async Task WordMinMax_ProducesCorrectOutput()
    {
        var result = await RunProgramAsync(
            "TestPrograms/WideArith/WordMinMax.cs",
            ["Kernels.Min256Kernel", "Kernels.Max256Kernel",
             "Kernels.MaskedMinMaxKernel"]);

        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(26, result.StdOutLines.Length);
        Assert.Equal("VERIFICATION: PASS", result.StdOutLines[^1]);
    }
}

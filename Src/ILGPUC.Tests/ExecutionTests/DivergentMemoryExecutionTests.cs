// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DivergentMemoryExecutionTests.cs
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

public abstract class DivergentMemoryExecutionTests : ExecutionTestBase
{
    protected DivergentMemoryExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task LocalArrayPerLane_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/DivergentMemory/LocalArrayPerLane.cs",
            ["Kernels.LocalArrayPerLaneKernel"],
            [
                "0", "401", "1004", "1809", "2816", "25", "636", "1449", "2400", "0",
                "401", "1004"
            ]);
    }

    [SkippableFact]
    public async Task LocalArrayDivergentWrite_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/DivergentMemory/LocalArrayDivergentWrite.cs",
            ["Kernels.LocalArrayDivergentWriteKernel"],
            [
                "30", "300", "3000", "3", "30", "70", "700", "7000", "7", "30", "300",
                "3000"
            ]);
    }

    [SkippableFact]
    public async Task ScalarIndexStore_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/DivergentMemory/ScalarIndexStore.cs",
            ["Kernels.ScalarIndexStoreKernel"],
            ["51", "0", "14", "0"]);
    }

    /// <summary>
    /// Integers that differ per thread are converted to pointers, whose
    /// strides are constants or only known at launch time: the CPU backend
    /// converts the integer of every lane.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public async Task DivergentAddress_ProducesCorrectOutput(OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/DivergentMemory/DivergentAddress.cs",
            [
                "Kernels.ConstantStrideKernel",
                "Kernels.VariableStrideKernel",
                "Kernels.ReverseKernel",
                "Kernels.SelectKernel",
                "Kernels.ByteOffsetKernel",
                "Kernels.NativeStrideKernel",
                "Kernels.NativeShiftKernel",
            ],
            [
                "10 20 30 40 50 60 70 80",
                "10 20 30 40 50 60 70 80",
                "80 70 60 50 40 30 20 10",
                "10 10 30 10 50 10 70 10",
                "20 10 40 30 60 50 80 70",
                "10 20 30 40 50 60 70 80",
                "10 20 30 40 50 60 70 80",
            ],
            new CompilationProperties { OptimizationLevel = level });
    }
}

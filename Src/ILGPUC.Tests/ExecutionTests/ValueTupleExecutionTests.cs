// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ValueTupleExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.ExecutionTests;

public abstract class ValueTupleExecutionTests : ExecutionTestBase
{
    protected ValueTupleExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task TupleCreate_ProducesCorrectOutput()
    {
        // index 0: int=0, float=0; index 1: int=2, float=3;
        // index 2: int=4, float=6; index 3: int=6, float=9
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/TupleCreate.cs",
            ["Kernels.TupleCreateKernel"],
            ["0", "0", "2", "3", "4", "6", "6", "9"]);
    }

    [SkippableFact]
    public async Task TuplePass_ProducesCorrectOutput()
    {
        // CreateTuple(i, (float)i) = (i+1, i+1.0f), interleaved
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/TuplePass.cs",
            ["Kernels.TuplePassKernel"],
            ["1", "1", "2", "2", "3", "3", "4", "4"]);
    }

    /// <summary>
    /// Fields of nested tuples, of a 30-element tuple, which C# nests in Rest
    /// fields, and of nested tuples of mixed field sizes are read, written and
    /// referenced. The runtime pads these nested tuples, and the fields of a
    /// nested tuple were taken without its padding, which failed with internal
    /// compiler errors. The expected values are those of .NET.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task NestedTuples_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ValueTuple/NestedTuples.cs",
            [
                "Kernels.NestedTupleKernel",
                "Kernels.LongTupleKernel",
                "Kernels.MixedTupleKernel",
            ],
            [
                "42", "2822", "200", "298", "14128", "105",
                "53", "9933", "1334", "308", "45128", "8589935817",
                "64", "17044", "2468", "318", "76128", "17179871529",
                "75", "24155", "3602", "328", "107128", "25769807241",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }
}

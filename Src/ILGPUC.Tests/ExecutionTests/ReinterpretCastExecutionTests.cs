// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReinterpretCastExecutionTests.cs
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

using static ILGPUC.Tests.Framework.BackendCapability;

namespace ILGPUC.Tests.ExecutionTests;

public abstract class ReinterpretCastExecutionTests : ExecutionTestBase
{
    protected ReinterpretCastExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task FloatToUInt32_ProducesCorrectOutput()
    {
        // 1.0f = 0x3F800000 = 1065353216
        await VerifyProgramOutputAsync(
            "TestPrograms/ReinterpretCast/FloatToUInt32.cs",
            ["Kernels.FloatToUInt32Kernel"],
            ["1065353216", "1065353216", "1065353216", "1065353216"]);
    }

    [SkippableFact]
    public async Task UInt32ToFloat_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ReinterpretCast/UInt32ToFloat.cs",
            ["Kernels.UInt32ToFloatKernel"],
            ["1", "1", "1", "1"]);
    }

    [SkippableFact]
    public async Task DoubleToUInt64_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/ReinterpretCast/DoubleToUInt64.cs",
            ["Kernels.DoubleToUInt64Kernel"],
            ["4607182418800017408", "4607182418800017408",
             "4607182418800017408", "4607182418800017408"]);
    }

    [SkippableFact]
    public async Task UInt64ToDouble_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/ReinterpretCast/UInt64ToDouble.cs",
            ["Kernels.UInt64ToDoubleKernel"],
            ["1", "1", "1", "1"]);
    }

    /// <summary>
    /// Byte reads and writes of int locals through pointers selected between
    /// them. Apple's GPU compiler crashed while creating the pipelines of
    /// these kernels on Metal, which found the bug in Release IL at O0.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task SelectedLocalBytes_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ReinterpretCast/SelectedLocalBytes.cs",
            ["Kernels.ReadKernel", "Kernels.WriteKernel"],
            ["25721 123 77123 143", "12631 5145147 17751 10290287"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Byte, short and int reads and writes at every offset of int and long
    /// locals, which Metal reads and writes at the full width of the locals.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task LocalNarrowAccess_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ReinterpretCast/LocalNarrowAccess.cs",
            [
                "Kernels.IntReadKernel",
                "Kernels.IntWriteKernel",
                "Kernels.LongReadKernel",
                "Kernels.LongWriteKernel",
            ],
            [
                "120 86 52 18 120 86 52 18 22136 4660",
                "239 205 171 137 -17 -51 -85 -119 -12817 -30293",
                "305419941 305440120 312825464 -1523296648 305430255 " +
                    "2129614456",
                "-1985229403 -1985239569 -1985622545 -1515467281 " +
                    "-1985249553 2129645039",
                "239 205 171 137 103 69 35 1 -17 -51 -85 -119 103 69 35 1 " +
                    "-12817 -30293 17767 291 -1985229329 19088743",
                "16 50 84 118 152 186 220 254 16 50 84 118 -104 -70 -36 -2 " +
                    "12816 30292 -17768 -292 1985229328 -19088744",
                "81985529216486821 81985529216476655 81985529216093679 " +
                    "81985529686248943 81985795504459247 82091082332753391 " +
                    "118577276188872175 -6547313122272883217 81985529216466671 " +
                    "81985529036393967 82048785494822383 9146605679206452719 " +
                    "81985528891978256 8526495041129795055",
                "-81985529216486747 -81985529216457456 -81985529211178480 " +
                    "-81985528427957744 -81985473381912048 -82008618960670192 " +
                    "-97466652935572976 -6495111398592073200 -81985529216467217 " +
                    "-81985529072111088 -82051126251998704 9146734532195791376 " +
                    "-81985529216486895 8526495045100253712",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Byte reads and writes through int* and byte* parameters of helpers that
    /// are not inlined, passed unaligned pointers into long locals, and byte
    /// and short accesses of the elements of a local int array at constant and
    /// variable indices. Metal widened the byte store through the int*
    /// parameter to a misaligned int store and lost it.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task LocalNarrowAccessIndirect_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ReinterpretCast/LocalNarrowAccessIndirect.cs",
            ["Kernels.HelperKernel", "Kernels.ArrayKernel"],
            [
                "97456464971146735 19088759 171 1",
                "-118716317148338928 -19088777 84 254",
                "-1523296648 2023099426 322262800 165 16 22136 4917",
                "-1515467503 2023135157 -1968386320 165 17 -26699 -30036",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Byte reads and writes of short locals, which Metal reads and writes as
    /// 16-bit values, and a byte store through a pointer that moves from one
    /// int local to another in a loop, which Metal stores through a volatile
    /// pointer.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task LocalNarrowAccessShortLoop_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/ReinterpretCast/LocalNarrowAccessShortLoop.cs",
            ["Kernels.ShortKernel", "Kernels.LoopKernel"],
            [
                "52 18 52 18 4773 -23244",
                "171 137 -85 -119 -30299 -23125",
                "305419776 305419897",
                "-1985229568 -1985229520",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }
}

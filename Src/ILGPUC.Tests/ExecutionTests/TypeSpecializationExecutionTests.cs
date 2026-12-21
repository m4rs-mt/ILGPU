// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: TypeSpecializationExecutionTests.cs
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

/// <summary>
/// Type-specialized generic helpers (issue #1427): <c>typeof(T)</c> tests select
/// the arithmetic per instantiation and remove the throwing fallback at compile
/// time. The programs are compiled in Debug and in Release, because the C#
/// compiler emits different IL shapes for type tests in each.
/// </summary>
public abstract class TypeSpecializationExecutionTests : ExecutionTestBase
{
    protected TypeSpecializationExecutionTests(
        ITestOutputHelper output,
        BackendType backend)
        : base(output, backend) { }

    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task GenericSin_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/TypeSpecialization/GenericSin.cs",
            ["Kernels.Kernel2"],
            ["0.4794", "0.8415", "0.4794", "0.8415"],
            programOptimization: programOptimization);
    }

    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task GenericSinDouble_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/TypeSpecialization/GenericSinDouble.cs",
            ["Kernels.Kernel2"],
            ["0.4794", "0.8415", "0.8776", "0.5403"],
            programOptimization: programOptimization);
    }

    /// <summary>
    /// An instantiation found through a generic wrapper that throws for its type
    /// arguments is skipped at build time and throws when launched.
    /// </summary>
    [SkippableFact]
    public async Task SkippedInstantiation_ThrowsAtLaunch()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/TypeSpecialization/SkippedInstantiation.cs",
            ["Kernels.Kernel2"],
            ["0.4794", "0.8415", "KernelNotCompiledException"]);
    }

    /// <summary>
    /// Type tests in an inline lambda kernel of a generic method are evaluated
    /// for every instantiation of the method.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task InlineTypeTests_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/TypeSpecialization/InlineTypeTests.cs",
            [],
            ["2 4 6", "1 3 5"],
            programOptimization: programOptimization);
    }

    /// <summary>
    /// Type tests with patterns (<c>x is float f</c>, <c>default(T) is float</c>,
    /// <c>x.Equals(default)</c>) fold for boxed value types.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task TypeTests_ProduceCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/TypeSpecialization/TypeTests.cs",
            ["Kernels.Classify"],
            ["1", "1", "2", "1", "2", "2", "4.5", "1.5"],
            programOptimization: programOptimization);
    }

    /// <summary>
    /// Generic helpers instantiated with Nullable types box their values as .NET
    /// does: a value without a value boxes to null, so <c>value is null</c> and
    /// the other null tests hold exactly for those, and unboxing reads the
    /// underlying value.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task NullableBoxes_ProduceCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/TypeSpecialization/NullableBoxes.cs",
            ["Kernels.NullableBoxKernel"],
            [
                "138 138 138 138 5 15 6 20 0 0 1",
                "117 117 117 138 -1 -1 -1 10 1 1 1",
            ],
            programOptimization: programOptimization);
    }

    /// <summary>
    /// <c>GetType()</c> on a Nullable value in a generic helper returns the
    /// underlying type, as in .NET, both on the value and on its box. .NET throws
    /// for a value without a value (the last column); kernels return the
    /// underlying type.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task NullableGetType_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/TypeSpecialization/NullableGetType.cs",
            ["Kernels.NullableGetTypeKernel"],
            ["33 4 8 113 84 33", "33 4 8 113 84 33"],
            programOptimization: programOptimization);
    }

    /// <summary>
    /// Boxes stored in object locals (<c>object o = x</c>), which the C# compiler
    /// keeps in Debug builds and for locals that are used several times, behave as
    /// boxes on the IL stack: null tests, unboxing, type tests and
    /// <c>GetType()</c>.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release)]
    [InlineData(RoslynOptimizationLevel.Debug)]
    public async Task ObjectLocals_ProduceCorrectOutput(
        RoslynOptimizationLevel programOptimization)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/TypeSpecialization/ObjectLocals.cs",
            ["Kernels.ObjectLocalKernel"],
            [
                "2 2 2 6 7 1 3 8 -3 15 5 2 6 105 5 5 315 300",
                "2 5 5 1 -2 1 3 3 -3 0 -1 2 1 0 0 -1 300 300",
            ],
            programOptimization: programOptimization);
    }
}

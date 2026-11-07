// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorStructuresExecutionTests.cs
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

public abstract class VectorStructuresExecutionTests : ExecutionTestBase
{
    protected VectorStructuresExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task StructDivergentFieldUpdate_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/StructDivergentFieldUpdate.cs",
            ["Kernels.StructDivergentFieldUpdateKernel"],
            [
                "-10", "16", "42", "68", "109", "135", "161", "187", "213", "-10", "16",
                "42"
            ]);
    }

    /// <summary>
    /// IsInteger, IsNormal, IsOddInteger and IsEvenInteger of the fixed-point and
    /// integer vector types hold exactly when they hold for every element.
    /// </summary>
    [SkippableFact]
    public async Task VectorPredicates_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/VectorPredicates.cs",
            ["Kernels.VectorPredicatesKernel"],
            [
                // Bit mask per type: 1 IsInteger, 2 IsNormal, 4 IsOddInteger,
                // 8 IsEvenInteger
                // Lane 0: zero vectors
                "9", "9", "9", "9", "9", "9",
                // Lane 1: every element 2
                "11", "11", "11", "11", "11", "11",
                // Lane 2: every element 3
                "7", "7", "7", "7", "7", "7",
                // Lane 3: elements 3 and 2
                "3", "3", "3", "3", "3", "3",
                // Lane 4: every element 0.5 (fixed point), elements 1 and 0 (integer)
                "2", "2", "2", "1", "1", "1",
            ]);
    }

    [SkippableFact]
    public async Task TupleSelect_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/TupleSelect.cs",
            ["Kernels.TupleSelectKernel"],
            ["20", "23", "26", "31", "41", "51", "61", "71", "81", "20", "23", "26"]);
    }

    [SkippableFact]
    public async Task StructFromBranchingHelper_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/StructFromBranchingHelper.cs",
            ["Kernels.StructFromBranchingHelperKernel"],
            ["5", "4", "3", "5", "6", "7", "8", "9", "10", "5", "4", "3"]);
    }

    [SkippableFact]
    public async Task NestedStructInLoop_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/NestedStructInLoop.cs",
            ["Kernels.NestedStructInLoopKernel"],
            [
                "0", "101", "503", "1306", "2610", "3011", "2209", "2510", "2811", "0",
                "101", "503"
            ]);
    }

    /// <summary>
    /// A vector passed to a helper inlined in a loop keeps its fields for a helper
    /// after the loop, and IsZero compares every element with zero.
    /// </summary>
    [SkippableFact]
    public async Task VectorFieldsAfterInlinedCalls_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/VectorFieldsAfterInlinedCalls.cs",
            ["Kernels.VectorFieldsAfterInlinedCallsKernel"],
            [
                "0", "40", "127", "5", "80", "45", "9", "120", "45", "13", "160", "45",
                "0", "0", "0", "0", "-0", "-0", "-0", "-0", "10", "12", "14", "16",
                "-5", "-6", "-7", "-8", "18", "20", "22", "24", "-9", "-10", "-11",
                "-12", "26", "28", "30", "32", "-13", "-14", "-15", "-16"
            ]);
    }

    /// <summary>
    /// Integer vector types add integer vectors and narrower integer vectors
    /// atomically from many threads.
    /// </summary>
    [SkippableFact]
    public async Task VectorIntegerAtomics_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/VectorIntegerAtomics.cs",
            ["Kernels.VectorIntegerAtomicsKernel"],
            [
                "256", "-512", "768", "-128", "1280", "-1536", "1792", "-128", "768",
                "510"
            ]);
    }

    /// <summary>
    /// One and MultiplicativeIdentity of the fixed-point vector types hold 1 in every
    /// element: they are the identity of * and /, and ++ adds 1.
    /// </summary>
    [SkippableFact]
    public async Task FixedVectorOne_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/FixedVectorOne.cs",
            ["Kernels.FixedVectorOneKernel"],
            [
                // Lane 0: R, -R/2, -3R/4 and R/4 per element type
                "100", "-50", "-75", "25",
                "10000", "-5000", "-7500", "2500",
                "1000000", "-500000", "-750000", "250000",
                "100", "-50", "-75", "25",
                "10000", "-5000", "-7500", "2500",
                "1000000", "-500000", "-750000", "250000",
                "100000000", "-50000000", "-75000000", "25000000",
                // Lane 1: R, 5R/4, R and 2R per element type
                "100", "125", "100", "200",
                "10000", "12500", "10000", "20000",
                "1000000", "1250000", "1000000", "2000000",
                "100", "125", "100", "200",
                "10000", "12500", "10000", "20000",
                "1000000", "1250000", "1000000", "2000000",
                "100000000", "125000000", "100000000", "200000000",
            ]);
    }

    /// <summary>
    /// ==, != and Equals of the vector types compare their elements with the
    /// Equals of the element type, so NaN equals NaN and +0 equals -0 as on the
    /// host.
    /// </summary>
    [SkippableFact]
    public async Task VectorEquality_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/VectorEquality.cs",
            ["Kernels.VectorEqualityKernel"],
            [
                "29", "29", "29", "2", "2", "29", "29", "29", "2", "29", "2", "2", "2",
                "2", "2", "2", "2", "29"
            ]);
    }

    /// <summary>
    /// GetHashCode of the vector types combines the hash codes of the elements,
    /// which are the raw values for fixed-precision vectors, as on the host.
    /// </summary>
    [SkippableFact]
    public async Task VectorHashCode_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/VectorStructures/VectorHashCode.cs",
            ["Kernels.VectorHashCodeKernel"],
            [
                "0", "0", "-1521134293", "-1521134293", "1521134302", "1521134302",
                "-1", "-1", "-6127537", "-6127537"
            ]);
    }
}

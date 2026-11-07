// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnaryIntOpExecutionTests.cs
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

public abstract class UnaryIntOpExecutionTests : ExecutionTestBase
{
    protected UnaryIntOpExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task Neg_ProducesCorrectOutput()
    {
        // Input: [1,2,3,4] → [-1,-2,-3,-4]
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/Neg.cs",
            ["Kernels.NegKernel"],
            ["-1", "-2", "-3", "-4"]);
    }

    [SkippableFact]
    public async Task Not_ProducesCorrectOutput()
    {
        // Input: [0,1,2,3] → ~[0,1,2,3] = [-1,-2,-3,-4]
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/Not.cs",
            ["Kernels.NotKernel"],
            ["-1", "-2", "-3", "-4"]);
    }

    /// <summary>
    /// BitOperations.IsPow2 and int.IsPow2, long.IsPow2, short.IsPow2 and
    /// sbyte.IsPow2 (which call it) are false for negative values, as in .NET,
    /// also for 64-bit values, whose narrowing to int, short and sbyte drops the
    /// bits above the 32-bit range.
    /// </summary>
    [SkippableFact]
    public async Task SignedIsPow2_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/SignedIsPow2.cs",
            ["Kernels.SignedIsPow2Kernel"],
            [
                "0 0 0 0 0 0 0",
                "1 1 1 1 1 1 1",
                "1 1 1 1 1 1 1",
                "0 0 0 0 0 0 0",
                "0 0 0 0 0 0 0",
                "0 0 0 0 0 0 0",
                "0 0 0 0 0 0 0",
                "1 1 1 1 1 1 1",
                "0 0 0 0 0 0 0",
                "0 1 1 0 1 0 0",
                "0 0 0 0 0 0 0",
                "0 0 0 0 0 0 0",
                "mismatches 0",
            ]);
    }

    /// <summary>
    /// int.Clamp, long.Clamp, uint.Clamp and byte.Clamp (which call Math.Clamp),
    /// int.Sign, long.Sign and short.Sign (which call Math.Sign) and the
    /// INumber&lt;int&gt; members compile to their remappings and match .NET.
    /// </summary>
    [SkippableFact]
    public async Task ForwardedIntMath_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/ForwardedIntMath.cs",
            ["Kernels.ForwardedIntMathKernel"],
            [
                "2 2 10 10 2 -1 -1 -1 -1",
                "2 2 2 2 2 0 0 0 0",
                "2 2 2 2 2 1 1 1 1",
                "3 3 3 3 3 1 1 1 1",
                "7 7 7 7 7 1 1 1 1",
                "10 10 10 10 10 1 1 1 1",
                "10 10 10 10 10 1 1 1 1",
                "10 10 10 10 10 1 1 1 1",
                "2 2 10 2 2 -1 -1 0 -1",
                "10 10 10 10 10 1 1 -1 1",
                "mismatches 0",
            ]);
    }

    [SkippableFact]
    public async Task AbsInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/AbsInt.cs",
            ["Kernels.AbsKernel"],
            ["3", "1", "0", "5"]);
    }

    [SkippableFact]
    public async Task AbsLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/AbsLong.cs",
            ["Kernels.AbsKernel"],
            ["3", "1", "0", "5"]);
    }

    [SkippableFact]
    public async Task AbsSignedResult_ProducesCorrectOutput()
    {
        // The CPU backend wraps the absolute value of minimum values and reads
        // Int8 values as signed in the cpu_small_int_abs change that follows
        // this one; the review follow-up of that change enables its rows.
        Skip.If(
            Backend == BackendType.CPU,
            "The CPU integer Abs is fixed by the cpu_small_int_abs change.");
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/AbsSignedResult.cs",
            ["Kernels.AbsSignedResultKernel"],
            ["mismatches 0"]);
    }

    [SkippableFact]
    public async Task AbsSmallMinValue_ProducesCorrectOutput()
    {
        // The CPU backend computes lane-wise abs with TensorPrimitives.Abs,
        // which throws an OverflowException for minimum values like Math.Abs.
        Skip.If(
            Backend == BackendType.CPU,
            "The CPU backend throws on the Abs of a minimum value");
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/AbsSmallMinValue.cs",
            ["Kernels.AbsSmallMinValueKernel"],
            ["mismatches 0"]);
    }

    [SkippableFact]
    public async Task BitCount_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/BitCount.cs",
            ["Kernels.BitCountKernel"],
            ["mismatches 0"]);
    }

    [SkippableFact]
    public async Task UnaryOfConditional_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/UnaryOfConditional.cs",
            [
                "Kernels.NegIntKernel", "Kernels.NotIntKernel",
                "Kernels.NegLiteralsKernel", "Kernels.NotBoolKernel",
                "Kernels.NegLongKernel", "Kernels.NotLongKernel",
                "Kernels.NegSByteKernel", "Kernels.NotShortKernel",
                "Kernels.NegFloatKernel", "Kernels.RcpFloatKernel",
                "Kernels.NegHalfKernel", "Kernels.SqrtHalfKernel",
                "Kernels.FmaFloatKernel", "Kernels.FmaHalfKernel",
            ],
            ["mismatches 0"]);
    }

    [SkippableFact]
    public async Task NegLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/NegLong.cs",
            ["Kernels.NegKernel"],
            ["-1", "-2", "-3", "-4"]);
    }

    [SkippableFact]
    public async Task NegNegated_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/NegNegated.cs",
            [
                "Kernels.NegNegKernel",
                "Kernels.NegNegLongKernel",
                "Kernels.NegNegHalfKernel",
            ],
            [
                "5", "6", "7", "8",
                "5", "5", "5", "-6", "-6", "-6",
                "1.5", "-2.25",
                "9", "9",
                "5000000000", "-7",
                "1.5", "-2.25",
            ]);
    }

    [SkippableFact]
    public async Task NotLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/NotLong.cs",
            ["Kernels.NotKernel"],
            ["-1", "-2", "-3", "-4"]);
    }

    [SkippableFact]
    public async Task SignedSmallIntegers_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/UnaryIntOp/SignedSmallIntegers.cs",
            [
                "Kernels.LaneSByteKernel", "Kernels.UniformSByteKernel",
                "Kernels.LaneShortKernel", "Kernels.UniformShortKernel",
                "Kernels.LaneIntKernel", "Kernels.UniformIntKernel",
            ],
            ["mismatches 0"]);
    }
}

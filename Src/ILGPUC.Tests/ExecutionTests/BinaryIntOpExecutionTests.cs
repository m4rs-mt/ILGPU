// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BinaryIntOpExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.ExecutionTests;

public abstract class BinaryIntOpExecutionTests : ExecutionTestBase
{
    protected BinaryIntOpExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task AddInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/AddInt.cs",
            ["Kernels.AddKernel"],
            ["11", "22", "33", "44"]);
    }

    [SkippableFact]
    public async Task MulInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/MulInt.cs",
            ["Kernels.MulKernel"],
            ["20", "30", "40", "50"]);
    }

    [SkippableFact]
    public async Task SubInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SubInt.cs",
            ["Kernels.SubKernel"],
            ["9", "18", "27", "36"]);
    }

    [SkippableFact]
    public async Task SubLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SubLong.cs",
            ["Kernels.SubKernel"],
            ["9", "18", "27", "36"]);
    }

    [SkippableFact]
    public async Task DivInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/DivInt.cs",
            ["Kernels.DivKernel"],
            ["5", "5", "6", "5"]);
    }

    [SkippableFact]
    public async Task DivLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/DivLong.cs",
            ["Kernels.DivKernel"],
            ["5", "5", "6", "5"]);
    }

    [SkippableFact]
    public async Task AndInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/AndInt.cs",
            ["Kernels.AndKernel"],
            ["15", "0", "15", "0"]);
    }

    [SkippableFact]
    public async Task AndLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/AndLong.cs",
            ["Kernels.AndKernel"],
            ["15", "0", "15", "0"]);
    }

    [SkippableFact]
    public async Task OrInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/OrInt.cs",
            ["Kernels.OrKernel"],
            ["255", "255", "255", "255"]);
    }

    [SkippableFact]
    public async Task OrLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/OrLong.cs",
            ["Kernels.OrKernel"],
            ["255", "255", "255", "255"]);
    }

    [SkippableFact]
    public async Task XorInt_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/XorInt.cs",
            ["Kernels.XorKernel"],
            ["240", "255", "0", "0"]);
    }

    [SkippableFact]
    public async Task XorLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/XorLong.cs",
            ["Kernels.XorKernel"],
            ["240", "255", "0", "0"]);
    }

    [SkippableFact]
    public async Task AddLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/AddLong.cs",
            ["Kernels.AddKernel"],
            ["11", "22", "33", "44"]);
    }

    [SkippableFact]
    public async Task MulLong_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/MulLong.cs",
            ["Kernels.MulKernel"],
            ["20", "30", "40", "50"]);
    }

    /// <summary>
    /// Math and XMath Min, Max and Clamp on byte and ushort compare unsigned.
    /// </summary>
    [SkippableFact]
    public async Task SmallUnsignedMinMax_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SmallUnsignedMinMax.cs",
            ["Kernels.SmallUnsignedMinMaxKernel"],
            ["mismatches 0",
                "10 200 10 200 200 10 10 40000 10 40000 40000 10 10 40000"]);
    }

    /// <summary>
    /// Math and XMath Min and Max on byte and ushort converted to sbyte and short
    /// extend the sign of their results.
    /// </summary>
    [SkippableFact]
    public async Task SmallUnsignedMinMaxSigned_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SmallUnsignedMinMaxSigned.cs",
            ["Kernels.SmallUnsignedMinMaxSignedKernel"],
            ["mismatches 0", "10 -56 10 -25536"]);
    }

    /// <summary>
    /// Math.Min and Math.Max on uint and ulong compare unsigned.
    /// </summary>
    [SkippableFact]
    public async Task UnsignedMinMax_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/UnsignedMinMax.cs",
            ["Kernels.UnsignedMinMaxKernel"],
            ["10", "4294967280", "10", "18446744073709551600"]);
    }

    /// <summary>
    /// Math and XMath Min, Max and Clamp of sbyte, short, byte and ushort
    /// values with constant bounds match .NET.
    /// </summary>
    [SkippableFact]
    public async Task SmallIntMinMaxConstants_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SmallIntMinMaxConstants.cs",
            ["Kernels.SmallIntMinMaxConstantsKernel"],
            ["mismatches 0",
                "-128 -50 -10 -32768 1000 -300 0 50 50 0 300 300 -128 -32768"]);
    }

    /// <summary>
    /// CopySign on sbyte, short, int and long, called directly and through
    /// generic math, matches .NET; the minimum values with a positive sign
    /// wrap around.
    /// </summary>
    [SkippableFact]
    public async Task IntegerCopySign_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/IntegerCopySign.cs",
            ["Kernels.IntegerCopySignKernel"],
            ["mismatches 0", "-128 -32768 -2147483648 -9223372036854775808"]);
    }

    /// <summary>
    /// Divisions by powers of two round towards zero for negative signed
    /// values and keep the top bit of unsigned values.
    /// </summary>
    [SkippableFact]
    public async Task DivPowerOfTwo_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/DivPowerOfTwo.cs",
            ["Kernels.DivPowerOfTwoKernel"],
            ["0", "-1", "-2", "1", "0", "-1", "2147483647", "536870912",
                "9223372036854775807"]);
    }

    /// <summary>
    /// Results of unsigned divisions, remainders, shifts, Min, Max and
    /// conversions converted to the signed type of the same size are divided,
    /// compared, shifted and widened as signed values.
    /// </summary>
    [SkippableFact]
    public async Task UnsignedResultSignedUse_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/UnsignedResultSignedUse.cs",
            ["Kernels.UnsignedResultSignedUseKernel"],
            ["mismatches 0"]);
    }

    /// <summary>
    /// Signed divisions and remainders of the minimum values by -1, which
    /// throw an OverflowException in .NET, give the minimum value and zero on
    /// the GPU backends with <see cref="SignedOverflowMode.Wrap"/>. The CPU
    /// backend runs them in .NET and throws.
    /// </summary>
    [SkippableTheory]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Release)]
    [InlineData(OptimizationLevel.O0, RoslynOptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.O1, RoslynOptimizationLevel.Debug)]
    [InlineData(OptimizationLevel.O2, RoslynOptimizationLevel.Debug)]
    public async Task DivRemOverflow_ProducesCorrectOutput(
        OptimizationLevel level,
        RoslynOptimizationLevel programOptimization)
    {
        const string Program = "TestPrograms/BinaryIntOp/DivRemOverflow.cs";
        string[] kernels = ["Kernels.DivRemOverflowKernel"];
        var props = new CompilationProperties
        {
            OptimizationLevel = level,
            SignedOverflowMode = SignedOverflowMode.Wrap,
        };
        if (Backend == BackendType.CPU)
        {
            var result = await RunProgramAsync(
                Program, kernels, props, programOptimization);
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("OverflowException", result.StdErr);
            return;
        }

        await VerifyProgramOutputAsync(
            Program,
            kernels,
            [
                "-2147483648 0 -9223372036854775808 0",
                "-2147483647 0 -9223372036854775807 0",
                "-2147483648 0 -9223372036854775808 0",
                "-3 -1 -3 -1",
                "-7 0 -7 0",
                "-1073741824 0 -4611686018427387904 0",
                "1 0 1 0",
                "1 0 1 0",
            ],
            props,
            programOptimization);
    }

    /// <summary>
    /// A hash whose 64 rounds each read their intermediate value twice matches
    /// the hash computed on the host.
    /// </summary>
    [SkippableFact]
    public async Task SharedOperandChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SharedOperandChain.cs",
            ["Kernels.SharedOperandChainKernel"],
            HashSharedOperandChainOnHost());
    }

    [SkippableFact]
    public async Task SharedOperandChain_O0_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SharedOperandChain.cs",
            ["Kernels.SharedOperandChainKernel"],
            HashSharedOperandChainOnHost(),
            new CompilationProperties { OptimizationLevel = OptimizationLevel.O0 });
    }

    /// <summary>
    /// The same hash kept in a field of a local struct, whose loads become pure
    /// values when the struct is promoted to SSA values.
    /// </summary>
    [SkippableFact]
    public async Task SharedOperandFieldChain_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SharedOperandFieldChain.cs",
            ["Kernels.SharedOperandFieldChainKernel"],
            HashSharedOperandChainOnHost());
    }

    [SkippableFact]
    public async Task SharedOperandFieldChain_O0_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SharedOperandFieldChain.cs",
            ["Kernels.SharedOperandFieldChainKernel"],
            HashSharedOperandChainOnHost(),
            new CompilationProperties { OptimizationLevel = OptimizationLevel.O0 });
    }

    /// <summary>
    /// Signed and unsigned arithmetic that wraps around, followed by
    /// comparisons that a native compiler folds if it assumes that signed
    /// overflow cannot happen, matches the host if wrapping is requested.
    /// </summary>
    [SkippableFact]
    public async Task SignedWrapAround_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SignedWrapAround.cs",
            ["Kernels.SignedWrapAroundKernel"],
            SignedWrapAroundOutput,
            new CompilationProperties(SignedOverflowMode: SignedOverflowMode.Wrap));
    }

    /// <summary>
    /// The expected output of the signed wrap-around program, one digit per
    /// input value.
    /// </summary>
    private static readonly string[] SignedWrapAroundOutput =
    [
        "AddWrapCompare 1110000100",
        "MulWrapDivBack 1101001101",
        "LongShlMulSign 0001000011",
        "NegMinValue 1111101111",
        "HashCompare 1000100111",
        "UIntHash 1000101111",
    ];

    /// <summary>
    /// Arithmetic on sbyte and short values that wraps around, with the
    /// results truncated to the narrow type, matches the host if wrapping is
    /// requested.
    /// </summary>
    [SkippableFact]
    public async Task SignedWrapAroundNarrow_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/BinaryIntOp/SignedWrapAroundNarrow.cs",
            ["Kernels.SignedWrapAroundNarrowKernel"],
            SignedWrapAroundNarrowOutput(),
            new CompilationProperties(SignedOverflowMode: SignedOverflowMode.Wrap));
    }

    /// <summary>
    /// Computes the output of the narrow wrap-around program on the host.
    /// </summary>
    private static string[] SignedWrapAroundNarrowOutput()
    {
        sbyte[] bytes = [1, 100, 127, -128, -1, 50, 0, -100];
        short[] shorts = [1, 20000, 32767, -32768, -1, 300, 0, -25000];
        Func<int, int, int>[] binaries =
        [
            (a, b) => a + b,
            (a, b) => a - b,
            (a, b) => a * b,
            (a, b) => a << b,
        ];
        string[] binaryNames = ["Add", "Sub", "Mul", "Shl"];
        var result = new List<string>();
        for (int k = 0; k < binaries.Length; ++k)
        {
            result.Add($"{binaryNames[k]}SByte " + string.Join(' ', bytes.Select(
                (a, i) => ((sbyte)binaries[k](a, bytes[(i + 3) % bytes.Length]))
                    .ToString(CultureInfo.InvariantCulture))));
        }
        result.Add("NegSByte " + string.Join(' ', bytes.Select(
            a => ((sbyte)-a).ToString(CultureInfo.InvariantCulture))));
        for (int k = 0; k < binaries.Length; ++k)
        {
            result.Add($"{binaryNames[k]}Short " + string.Join(' ', shorts.Select(
                (c, i) => ((short)binaries[k](c, shorts[(i + 3) % shorts.Length]))
                    .ToString(CultureInfo.InvariantCulture))));
        }
        result.Add("NegShort " + string.Join(' ', shorts.Select(
            c => ((short)-c).ToString(CultureInfo.InvariantCulture))));
        return [.. result];
    }

    /// <summary>
    /// Computes the hashes of the shared operand chain programs on the host.
    /// </summary>
    private static string[] HashSharedOperandChainOnHost() =>
        [.. new uint[] { 0, 1, 12345, 4294967295 }.Select(x =>
        {
            for (int round = 0; round < 64; ++round)
            {
                x = x * 31 + 7;
                x ^= x >> 3;
            }
            return x.ToString(CultureInfo.InvariantCulture);
        })];
}

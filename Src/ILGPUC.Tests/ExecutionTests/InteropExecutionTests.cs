// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InteropExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Checks the device output of <c>Interop.Write</c> and <c>Interop.WriteLine</c>,
/// which the backends dropped from the generated code.
/// </summary>
public abstract class InteropExecutionTests : ExecutionTestBase
{
    protected InteropExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    private static readonly string[] WriteLineKernels =
    [
        "Kernels.IntegersKernel",
        "Kernels.EscapedKernel",
        "Kernels.DivergentKernel",
        "Kernels.LoopKernel",
    ];

    private static readonly string[] Data = ["0", "6", "8", "10"];

    /// <summary>
    /// The kernels write integers of every type with their signedness, escaped
    /// text, arguments out of order, the output of divergent lanes, the output
    /// of a loop, an enum value as the number of its underlying type (where .NET
    /// writes the name) and empty text.
    /// </summary>
    [SkippableFact]
    public async Task WriteLine_WritesDeviceOutput()
    {
        RequireDeviceOutput();
        var result = await RunProgramAsync(
            "TestPrograms/Interop/WriteLine.cs", WriteLineKernels);
        Assert.False(result.TimedOut, "Test program timed out");
        Assert.Equal(0, result.ExitCode);

        // The kernels of a launch write in the order of their lanes, which the
        // devices do not define: the lines of each launch only match as a set.
        // The launches are synchronized, so their groups follow each other.
        string[][] groups =
        [
            ["-1 255 -1 65535 -1 4294967295 -3 18446744073709551615"],
            ["100% \"quoted\" {braces} 3-1-3"],
            ["lane 1 has 6", "lane 2 has 8", "lane 3 has 10"],
            [
                "loop 0 0", "loop 1 0", "loop 0 1", "loop 1 1", "loop 1 2",
                "level 200",
            ],
            Data,
        ];
        int offset = 0;
        foreach (var group in groups)
        {
            var actual = result.StdOutLines
                .Skip(offset)
                .Take(group.Length)
                .Order(StringComparer.Ordinal);
            Assert.Equal(group.Order(StringComparer.Ordinal), actual);
            offset += group.Length;
        }
        Assert.Equal(offset, result.StdOutLines.Length);
    }

    /// <summary>
    /// The CPU formats values as .NET does, the GPU backends with the printf
    /// conversions of their types. Characters are written as unsigned 16-bit
    /// numbers.
    /// </summary>
    [SkippableFact]
    public async Task WriteLine_WritesValuesOfEveryKind()
    {
        RequireDeviceOutput();
        string output = Backend == BackendType.CPU
            ? "True 8364 0.5 1"
            : "1 8364 0.500000 1.000000";
        await VerifyProgramOutputAsync(
            "TestPrograms/Interop/WriteLineValues.cs",
            ["Kernels.ValuesKernel"],
            [output, "3", "4"]);
    }

    /// <summary>
    /// Native integers are written as the signed or unsigned 64-bit integers they
    /// were made from, as .NET writes them, and native integers read from views
    /// as the 64-bit integers of their values, not as addresses.
    /// </summary>
    [SkippableFact]
    public async Task WriteLine_WritesNativeIntegers()
    {
        RequireDeviceOutput();
        await VerifyProgramOutputAsync(
            "TestPrograms/Interop/WriteLineNativeIntegers.cs",
            ["Kernels.NativeIntegersKernel", "Kernels.NativeIntegerValuesKernel"],
            [
                "-2 18446744073709551614 -6 -2",
                "7 -3 18446744073709551611",
                "-1",
                "8",
            ]);
    }

    /// <summary>
    /// Inline PTX with Input, Output and Ref arguments writes the outputs and
    /// Ref arguments back, refers to the arguments in any order with the %n
    /// references renumbered to the operand numbers, including operands of two
    /// digits, and zero-extends unsigned bytes.
    /// </summary>
    [SkippableFact]
    public async Task InlinePtxRef_WritesBackOperands()
    {
        RequireCapability(Backend, BackendCapability.InlinePTX);
        await VerifyProgramOutputAsync(
            "TestPrograms/Interop/InlinePtxRef.cs",
            [
                "Kernels.OperandsKernel",
                "Kernels.TypesKernel",
                "Kernels.ManyOperandsKernel",
            ],
            ["operands ok", "types ok", "many ok"]);
    }

    /// <summary>
    /// Release builds disable IO operations, which removes the device output.
    /// </summary>
    [SkippableFact]
    public async Task WriteLine_Release_WritesNoDeviceOutput()
    {
        var props = new CompilationProperties().WithMode(CompilationMode.Release);
        await VerifyProgramOutputAsync(
            "TestPrograms/Interop/WriteLine.cs",
            WriteLineKernels,
            Data,
            props);
    }
}

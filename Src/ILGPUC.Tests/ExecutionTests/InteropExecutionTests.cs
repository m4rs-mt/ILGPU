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
    /// of a loop in the order of its iterations, an enum value as the number of
    /// its underlying type (where .NET writes the name) and empty text.
    /// </summary>
    [SkippableFact]
    public async Task WriteLine_WritesDeviceOutput()
    {
        RequireDeviceOutput();
        await VerifyProgramOutputAsync(
            "TestPrograms/Interop/WriteLine.cs",
            WriteLineKernels,
            [
                "-1 255 -1 65535 -1 4294967295 -3 18446744073709551615",
                "100% \"quoted\" {braces} 3-1-3",
                "lane 1 has 6",
                "lane 2 has 8",
                "lane 3 has 10",
                "loop 0 0",
                "loop 1 0",
                "loop 0 1",
                "loop 1 1",
                "loop 1 2",
                "level 200",
                .. Data,
            ]);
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

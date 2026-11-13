// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchArgumentExecutionTests.cs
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
/// Kernel arguments whose types differ from the types of their kernel
/// parameters reach the kernel converted to the parameter types, as in a
/// direct call of the kernel method.
/// </summary>
public abstract class LaunchArgumentExecutionTests : ExecutionTestBase
{
    protected LaunchArgumentExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Numeric literals, locals and constant expressions passed in order and
    /// by name to parameters of wider or floating-point types.
    /// </summary>
    [SkippableFact]
    public async Task ImplicitNumericConversions_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchArguments/ImplicitNumericConversions.cs",
            ["Kernels.ScalarKernel", "Kernels.NamedKernel"],
            [
                "intToFloat 3",
                "intToLong -5",
                "longToFloat 7",
                "byteToInt 200",
                "sbyteToInt -3",
                "charToInt 65",
                "constToFloat 8",
                "localToFloat 9",
                "named 4",
                "optional 6",
            ]);
    }

    /// <summary>
    /// Integer and float arguments passed to double parameters.
    /// </summary>
    [SkippableFact]
    public async Task ImplicitFloat64Conversions_ProducesCorrectOutput()
    {
        RequireCapability(Backend, BackendCapability.Float64);
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchArguments/ImplicitFloat64Conversions.cs",
            ["Kernels.DoubleKernel"],
            ["intToDouble 3", "floatToDouble 2.5", "longToDouble -7"]);
    }

    /// <summary>
    /// Arguments converted by user-defined implicit operators to a float, to a
    /// structure and from a buffer to its view, and the constant 0 passed to an
    /// enum parameter.
    /// </summary>
    [SkippableFact]
    public async Task ImplicitUserConversions_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchArguments/ImplicitUserConversions.cs",
            ["Kernels.UserKernel"],
            ["userToFloat 2.5", "userToStruct 1.25", "zeroToEnum 0"]);
    }

    /// <summary>
    /// Int literals passed to parameters of a generic kernel launched with
    /// explicit type arguments, directly and from a generic wrapper.
    /// </summary>
    [SkippableFact]
    public async Task GenericLaunches_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchArguments/GenericLaunches.cs",
            ["Kernels.ScaleKernel"],
            ["explicit 3 6 offsets 1 1", "wrapper 3 6 offsets 0 0"]);
    }

    /// <summary>
    /// A kernel launched first with an int and then with a float argument for
    /// the same float parameter.
    /// </summary>
    [SkippableFact]
    public async Task RepeatedLaunches_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/LaunchArguments/RepeatedLaunches.cs",
            ["Kernels.RepeatedKernel"],
            ["int 3 6", "float 2.5 5"]);
    }
}

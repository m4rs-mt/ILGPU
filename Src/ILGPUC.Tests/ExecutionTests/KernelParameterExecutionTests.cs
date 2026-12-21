// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelParameterExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.ExecutionTests;

/// <summary>
/// Kernel parameters that launchers cannot pass, nullable value types, also
/// through type arguments, structs with nullable fields and parameters passed
/// by reference, and delegates, classes and structs with delegate fields that
/// only type arguments make kernel arguments, and classes, strings, arrays and
/// structs with such fields, fail the build of a program with ILGPU1103 instead
/// of producing a launcher that does not compile, that passes a wrong value, or
/// an internal compiler error. Kernel code that creates objects fails with
/// ILGPU1200.
/// </summary>
public abstract class KernelParameterExecutionTests : ExecutionTestBase
{
    protected KernelParameterExecutionTests(
        ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    /// <summary>
    /// Builds the given test program and asserts that its kernel analysis fails
    /// with the given number of ILGPU1103 errors, each containing
    /// <paramref name="message"/>.
    /// </summary>
    private async Task AssertRejectedAsync(
        string program,
        int count,
        string message,
        RoslynOptimizationLevel programOptimization)
    {
        var exception = await Record.ExceptionAsync(() => RunProgramAsync(
            program,
            [],
            programOptimization: programOptimization));
        if (exception is SkipException)
            ExceptionDispatchInfo.Capture(exception).Throw();

        var failure = Assert.IsType<InvalidOperationException>(exception);
        Assert.StartsWith(
            "Kernel analysis failed:",
            failure.Message,
            StringComparison.Ordinal);
        Assert.Equal(count, Regex.Count(failure.Message, "error ILGPU1103: "));
        Assert.Equal(count, Regex.Count(failure.Message, Regex.Escape(message)));
    }

    /// <summary>
    /// An int? parameter called with an int literal, which Metal passed as
    /// an int (the kernel read no value), and with an int? value.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NullableParameter_FailsBuild(RoslynOptimizationLevel optimization) =>
        AssertRejectedAsync(
            "TestPrograms/KernelParameters/NullableParameter.cs",
            2,
            "Kernel parameter 'value' of 'NullableKernel' has the nullable type 'int?'",
            optimization);

    /// <summary>
    /// An inline kernel capturing an int? local.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NullableCapture_FailsBuild(RoslynOptimizationLevel optimization) =>
        AssertRejectedAsync(
            "TestPrograms/KernelParameters/NullableCapture.cs",
            1,
            "Inline kernel captures 'value' of nullable type 'int?'",
            optimization);

    /// <summary>
    /// Parameters declared in, ref readonly, ref and out.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ByRefParameters_FailBuild(RoslynOptimizationLevel optimization)
    {
        // The analysis rejects the program before any backend is involved
        // (KernelParameterDiagnosticTests covers it per launch), so the build
        // of the program is checked once, on the CPU
        Skip.If(
            Backend != BackendType.CPU,
            "The rejection does not depend on the backend: checked on the CPU");
        return AssertRejectedAsync(
            "TestPrograms/KernelParameters/ByRefParameters.cs",
            4,
            "kernel arguments are copied by value",
            optimization);
    }

    /// <summary>
    /// Generic methods launching a kernel method, an inline kernel and a kernel
    /// method with a generic struct with their T value, called with int?, which
    /// the CPU launcher could not access and Metal and OpenCL could not pass.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NullableGenericWrapper_FailsBuild(
        RoslynOptimizationLevel optimization) =>
        AssertRejectedAsync(
            "TestPrograms/KernelParameters/NullableGenericWrapper.cs",
            3,
            "with type arguments <int?>",
            optimization);

    /// <summary>
    /// Structs with an int? field as kernel method parameters and as a capture
    /// of an inline kernel, which the CPU launcher could not access.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NullableField_FailsBuild(RoslynOptimizationLevel optimization) =>
        AssertRejectedAsync(
            "TestPrograms/KernelParameters/NullableField.cs",
            3,
            "whose field 'Value' has the nullable type 'int?'",
            optimization);

    /// <summary>
    /// Generic methods launching a kernel method, an inline kernel and a kernel
    /// method with a generic struct with their T value, called with a delegate
    /// type, a class and a struct with a delegate field, which failed with an
    /// internal compiler error or an error in the kernel code instead.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task GenericUnsupportedWrapper_FailsBuild(
        RoslynOptimizationLevel optimization) =>
        AssertRejectedAsync(
            "TestPrograms/KernelParameters/GenericUnsupportedWrapper.cs",
            5,
            " with type arguments <",
            optimization);

    /// <summary>
    /// A class, a string and an array passed to kernel methods, and a struct
    /// with a string field passed to a kernel method and captured by an inline
    /// kernel.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task ReferenceParameters_FailBuild(RoslynOptimizationLevel optimization) =>
        AssertRejectedAsync(
            "TestPrograms/KernelParameters/ReferenceParameters.cs",
            5,
            "reference type '",
            optimization);

    /// <summary>
    /// A kernel that creates an object of a class fails the build with
    /// ILGPU1200, naming the kernel, instead of an internal compiler error.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public async Task ClassObjectKernel_FailsBuild(RoslynOptimizationLevel optimization)
    {
        var exception = await Record.ExceptionAsync(() => RunProgramAsync(
            "TestPrograms/KernelParameters/ClassObjectKernel.cs",
            [],
            programOptimization: optimization));
        if (exception is SkipException)
            ExceptionDispatchInfo.Capture(exception).Throw();

        var failure = Assert.IsType<KernelCompilationException>(exception);
        Assert.Equal("ILGPU1200", failure.Id);
        Assert.Equal(
            "Method 'BoxKernel' uses an unsupported construct: Class type 'Box' is " +
            "not supported",
            failure.Message);
    }
}

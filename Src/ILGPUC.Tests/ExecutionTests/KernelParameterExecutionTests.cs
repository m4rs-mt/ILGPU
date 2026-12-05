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
/// Nullable value types, also through type arguments, and structs with nullable
/// fields are passed to kernels on the GPU backends, and the CPU backend, whose
/// launcher cannot access the fields of Nullable&lt;T&gt;, fails the build with
/// ILGPU1200. Kernel parameters that launchers cannot pass, parameters passed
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
    /// Runs the given test program, which passes Nullable&lt;T&gt; values to its
    /// kernels, and verifies its output on the GPU backends. The CPU backend,
    /// whose launcher cannot access the fields of Nullable&lt;T&gt;, fails the
    /// build of the program with ILGPU1200.
    /// </summary>
    private async Task AssertNullablePassedAsync(
        string program,
        string[] expected,
        RoslynOptimizationLevel programOptimization)
    {
        if (Backend != BackendType.CPU)
        {
            await VerifyProgramOutputAsync(
                program,
                [],
                expected,
                programOptimization: programOptimization);
            return;
        }

        var exception = await Record.ExceptionAsync(() => RunProgramAsync(
            program,
            [],
            programOptimization: programOptimization));
        if (exception is SkipException)
            ExceptionDispatchInfo.Capture(exception).Throw();

        var failure = Assert.IsType<KernelCompilationException>(exception);
        Assert.Equal("ILGPU1200", failure.Id);
        Assert.Contains(
            "cannot be passed to the kernel one by one",
            failure.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// An int? parameter called with an int literal, which Metal used to pass as
    /// an int (the kernel read no value), and with an int? value.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NullableParameter_PassesValues(RoslynOptimizationLevel optimization) =>
        AssertNullablePassedAsync(
            "TestPrograms/KernelParameters/NullableParameter.cs",
            ["literal 1 3", "exact 1 3"],
            optimization);

    /// <summary>
    /// An inline kernel capturing an int? local.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NullableCapture_PassesValues(RoslynOptimizationLevel optimization) =>
        AssertNullablePassedAsync(
            "TestPrograms/KernelParameters/NullableCapture.cs",
            ["capture 1 3"],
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
    /// the CPU launcher cannot access.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NullableGenericWrapper_PassesValues(
        RoslynOptimizationLevel optimization) =>
        AssertNullablePassedAsync(
            "TestPrograms/KernelParameters/NullableGenericWrapper.cs",
            ["result 1 42"],
            optimization);

    /// <summary>
    /// Structs with an int? field as kernel method parameters and as a capture
    /// of an inline kernel, which the CPU launcher cannot access.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public Task NullableField_PassesValues(RoslynOptimizationLevel optimization) =>
        AssertNullablePassedAsync(
            "TestPrograms/KernelParameters/NullableField.cs",
            ["result 1 13"],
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

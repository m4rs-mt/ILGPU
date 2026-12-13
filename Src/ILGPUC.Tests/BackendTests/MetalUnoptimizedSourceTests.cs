// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalUnoptimizedSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the source that the Metal runtime compiles without optimizations when
/// Apple's GPU compiler fails to create the pipeline of a kernel.
/// </summary>
public sealed class MetalUnoptimizedSourceTests
{
    /// <summary>
    /// Calls a helper, which the Metal source defines as a function next to the
    /// kernel function.
    /// </summary>
    internal static void HelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Helper(data[index]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Helper(int value) => value * 3 + 1;

    private static readonly MethodInfo HelperKernelMethod =
        typeof(MetalUnoptimizedSourceTests).GetMethod(
            nameof(HelperKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private const string OptNone = "[[clang::optnone]] ";

    /// <summary>
    /// The attribute is added once, to the definition of the kernel function
    /// that the Metal backend emits, at every optimization level.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void AddOptNoneAttribute_MarksKernelFunction(OptimizationLevel level)
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var compiled = helper.GenerateBackendCode(
            HelperKernelMethod,
            BackendType.Metal,
            new CompilationProperties { OptimizationLevel = level });
        var source = compiled.SourceCode;

        var unoptimized = MetalKernel.AddOptNoneAttribute(
            source,
            compiled.EntryPointName);

        Assert.NotNull(unoptimized);
        var definition = $"\n{OptNone}kernel void {compiled.EntryPointName}(";
        int index = unoptimized.IndexOf(definition, StringComparison.Ordinal);
        Assert.True(index >= 0, unoptimized);
        Assert.Equal(
            index,
            unoptimized.LastIndexOf(OptNone, StringComparison.Ordinal) - 1);
        Assert.Equal(source, unoptimized.Replace(OptNone, "", StringComparison.Ordinal));
    }

    /// <summary>
    /// Only a definition of the kernel function at the start of a line gets the
    /// attribute, and sources without it are not rewritten.
    /// </summary>
    [Fact]
    public void AddOptNoneAttribute_FindsDefinitionAtLineStart()
    {
        const string Source =
            "// kernel void k(device int* a)\n" +
            "kernel void k2(device int* a) { }\n" +
            "kernel void k(device int* a) { }\n";

        Assert.Equal(
            "// kernel void k(device int* a)\n" +
            "kernel void k2(device int* a) { }\n" +
            OptNone + "kernel void k(device int* a) { }\n",
            MetalKernel.AddOptNoneAttribute(Source, "k"));
        Assert.Equal(
            OptNone + "kernel void k(device int* a) { }",
            MetalKernel.AddOptNoneAttribute("kernel void k(device int* a) { }", "k"));
        Assert.Null(MetalKernel.AddOptNoneAttribute(Source, "kernel"));
        Assert.Null(MetalKernel.AddOptNoneAttribute("// kernel void k(", "k"));
    }

    /// <summary>
    /// Only internal errors and crashes of Apple's GPU compiler are retried.
    /// </summary>
    [Theory]
    [InlineData("AGXMetalG16X", 3, true)]
    [InlineData("AGXMetalG13X", 2, true)]
    [InlineData("AGXMetalG16X", 1, false)]
    [InlineData("AGXMetalG16X", 4, false)]
    [InlineData("MTLLibraryErrorDomain", 3, false)]
    [InlineData("CompilerError", 2, false)]
    [InlineData(null, 3, false)]
    public void IsGPUCompilerError_MatchesAGXCompilerErrors(
        string? domain,
        long code,
        bool expected) =>
        Assert.Equal(expected, MetalKernel.IsGPUCompilerError(domain, code));

    /// <summary>
    /// A wrapper with a native binary and embedded source passes the source to
    /// the compiled kernel, with the math mode of runtime source compilation.
    /// </summary>
    [Theory]
    [InlineData(MathMode.Default, false)]
    [InlineData(MathMode.Fast, true)]
    public void Wrapper_PassesEmbeddedSource(MathMode mathMode, bool fastMath)
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var (compiled, wrapper) = helper.GenerateLauncher(
            HelperKernelMethod,
            BackendType.Metal,
            props: new CompilationProperties
            {
                MathMode = mathMode,
                EmbedKernelSource = true,
            },
            compiledBinary: [1, 2, 3]);

        Assert.Contains("KernelBinary = Convert.FromBase64String(", wrapper);
        Assert.Contains("private const string KernelSource = @\"", wrapper);
        Assert.Contains($"kernel void {compiled.EntryPointName}(", wrapper);
        int start = wrapper.IndexOf(": base(", StringComparison.Ordinal);
        var constructor = wrapper[start..wrapper.IndexOf('{', start)];
        Assert.Contains("KernelSource", constructor);
        Assert.Equal(fastMath, constructor.Contains("fastMath: true"));
        Assert.DoesNotContain("#warning", wrapper);
    }

    /// <summary>
    /// A wrapper with a native binary and no embedded source passes neither the
    /// source nor its math mode.
    /// </summary>
    [Fact]
    public void Wrapper_WithoutEmbeddedSource_PassesNoSource()
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var (_, wrapper) = helper.GenerateLauncher(
            HelperKernelMethod,
            BackendType.Metal,
            props: new CompilationProperties { MathMode = MathMode.Fast },
            compiledBinary: [1, 2, 3]);

        Assert.DoesNotContain("KernelSource", wrapper);
        Assert.DoesNotContain("fastMath", wrapper);
    }

    /// <summary>
    /// A wrapper with a native binary and embedded source of a kernel that writes
    /// device output enables logging for the source that the runtime compiles,
    /// such as in the retry without optimizations. Without embedded source, the
    /// binary is compiled with logging and the wrapper passes neither.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Wrapper_EnablesLoggingOfEmbeddedSource(bool embedSource)
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var (compiled, wrapper) = helper.GenerateLauncher(
            typeof(InteropKernels).GetMethod(nameof(InteropKernels.WriteLineKernel))!,
            BackendType.Metal,
            props: new CompilationProperties { EmbedKernelSource = embedSource },
            compiledBinary: [1, 2, 3]);

        Assert.True(compiled.UsesDeviceOutput);
        Assert.Contains("KernelBinary = Convert.FromBase64String(", wrapper);
        int start = wrapper.IndexOf(": base(", StringComparison.Ordinal);
        var constructor = wrapper[start..wrapper.IndexOf('{', start)];
        Assert.Equal(embedSource, constructor.Contains("KernelSource"));
        Assert.Equal(embedSource, constructor.Contains("enableLogging: true"));
    }

    /// <summary>
    /// When Apple's GPU compiler fails on a kernel without embedded source, the
    /// error names the option that enables the retry.
    /// </summary>
    [Fact]
    public void PipelineErrorMessage_NamesEmbedSourceOption()
    {
        const string Error = "Internal compiler error.";
        Assert.Equal(
            "Failed to create Metal pipeline state: " + Error,
            MetalKernel.GetPipelineErrorMessage(Error, needsSource: false));
        var message = MetalKernel.GetPipelineErrorMessage(Error, needsSource: true);
        Assert.StartsWith("Failed to create Metal pipeline state: " + Error, message);
        Assert.Contains("--embed-source", message);
        Assert.Contains("ILGPUEmbedSource", message);
    }

    /// <summary>
    /// The error of the retry without optimizations ends the message with a
    /// placeholder if the compiler gave no description.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void PipelineErrorMessage_NamesEmptyRetryError(string retryError)
    {
        var message = MetalKernel.GetPipelineErrorMessage(
            "Internal compiler error.",
            needsSource: false,
            retryError);
        Assert.EndsWith(
            "Compiled again without optimizations, it failed too: (no description)",
            message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Scripts the attempts of a pipeline state creation and records whether
    /// each one created the optimized (O) or the unoptimized (U) kernel.
    /// </summary>
    private sealed class PipelineScript(params MetalKernel.PipelineAttempt?[] attempts)
    {
        private readonly Queue<MetalKernel.PipelineAttempt?> _attempts = new(attempts);

        public List<char> Calls { get; } = [];

        public IntPtr Load(MetalCompiledKernel kernel) =>
            MetalKernel.CreatePipelineState(
                kernel,
                () =>
                {
                    Calls.Add('O');
                    return _attempts.Dequeue()!.Value;
                },
                () =>
                {
                    Calls.Add('U');
                    return _attempts.Dequeue();
                });

        public string Sequence => new([.. Calls]);
    }

    private static MetalCompiledKernel CreateKernel() =>
        new(
            Guid.NewGuid(),
            "k",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            MetalTargetOS.macOS,
            MetalGPUFamily.Apple7,
            source: "kernel void k(device int* a) { }");

    private static MetalKernel.PipelineAttempt Created(int state) => new(state);

    private static MetalKernel.PipelineAttempt Failed(
        long code,
        string description,
        string domain = "AGXMetalG16X") =>
        new(IntPtr.Zero, domain, code, description);

    /// <summary>
    /// After an internal compiler error, the kernel is compiled again without
    /// optimizations, and every later load, such as on a second accelerator,
    /// compiles it without optimizations right away.
    /// </summary>
    [Fact]
    public void InternalCompilerError_LoadsUnoptimizedFromThenOn()
    {
        var kernel = CreateKernel();
        var first = new PipelineScript(Failed(3, "Internal compiler error."), Created(1));
        Assert.Equal(1, first.Load(kernel));
        Assert.Equal("OU", first.Sequence);
        Assert.True(kernel.LoadsUnoptimized);

        var second = new PipelineScript(Created(2));
        Assert.Equal(2, second.Load(kernel));
        Assert.Equal("U", second.Sequence);
    }

    /// <summary>
    /// A crash of the compiler service is retried with optimizations first and
    /// does not make later loads unoptimized, also when the kernel then has to
    /// be compiled without optimizations.
    /// </summary>
    [Fact]
    public void CompilerCrash_RetriesOptimizedFirst()
    {
        var kernel = CreateKernel();
        var transient = new PipelineScript(Failed(2, "Crashed."), Created(1));
        Assert.Equal(1, transient.Load(kernel));
        Assert.Equal("OO", transient.Sequence);
        Assert.False(kernel.LoadsUnoptimized);

        var repeated = new PipelineScript(
            Failed(2, "Crashed."),
            Failed(2, "Crashed again."),
            Created(2));
        Assert.Equal(2, repeated.Load(kernel));
        Assert.Equal("OOU", repeated.Sequence);
        Assert.False(kernel.LoadsUnoptimized);

        var internalError = new PipelineScript(
            Failed(2, "Crashed."),
            Failed(3, "Internal compiler error."),
            Created(3));
        Assert.Equal(3, internalError.Load(kernel));
        Assert.Equal("OOU", internalError.Sequence);
        Assert.True(kernel.LoadsUnoptimized);
    }

    /// <summary>
    /// When the kernel compiled again without optimizations fails too, the
    /// error names both failures, and later loads try the optimized kernel.
    /// </summary>
    [Fact]
    public void FailedRetry_ReportsBothErrors()
    {
        var kernel = CreateKernel();
        var script = new PipelineScript(
            Failed(3, "Internal compiler error."),
            Failed(3, "Unoptimized error."));
        var exception = Assert.Throws<MetalException>(() => script.Load(kernel));
        Assert.Equal("OU", script.Sequence);
        Assert.Contains("Internal compiler error.", exception.Message);
        Assert.Contains("without optimizations", exception.Message);
        Assert.Contains("Unoptimized error.", exception.Message);
        Assert.False(kernel.LoadsUnoptimized);
    }

    /// <summary>
    /// Other errors are not retried, and kernels without embedded source name
    /// the option that embeds it.
    /// </summary>
    [Fact]
    public void OtherErrorsAndMissingSource_AreNotRetried()
    {
        var other = new PipelineScript(Failed(1, "Other.", "MTLLibraryErrorDomain"));
        var exception = Assert.Throws<MetalException>(() => other.Load(CreateKernel()));
        Assert.Equal("O", other.Sequence);
        Assert.Equal("Failed to create Metal pipeline state: Other.", exception.Message);

        var kernel = CreateKernel();
        var noSource = new PipelineScript(Failed(3, "Internal compiler error."), null);
        exception = Assert.Throws<MetalException>(() => noSource.Load(kernel));
        Assert.Equal("OU", noSource.Sequence);
        Assert.Contains("--embed-source", exception.Message);
        Assert.False(kernel.LoadsUnoptimized);
    }

    /// <summary>
    /// When the right-away load without optimizations fails, the optimized
    /// kernel is tried before the load fails, and the error names both
    /// failures if it fails too.
    /// </summary>
    [Fact]
    public void FailedUnoptimizedLoad_FallsBackToOptimized()
    {
        var kernel = CreateKernel();
        kernel.LoadsUnoptimized = true;

        var recovered = new PipelineScript(Failed(3, "Unoptimized error."), Created(4));
        Assert.Equal(4, recovered.Load(kernel));
        Assert.Equal("UO", recovered.Sequence);

        var thrown = new PipelineScript(
            Failed(3, "Unoptimized error."),
            Failed(3, "Internal compiler error."));
        var exception = Assert.Throws<MetalException>(() => thrown.Load(kernel));
        Assert.Equal("UO", thrown.Sequence);
        Assert.Contains("Internal compiler error.", exception.Message);
        Assert.Contains("without optimizations", exception.Message);
        Assert.Contains("Unoptimized error.", exception.Message);

        var other = new PipelineScript(
            Failed(3, "Unoptimized error."),
            Failed(1, "Other.", "MTLLibraryErrorDomain"));
        exception = Assert.Throws<MetalException>(() => other.Load(kernel));
        Assert.Equal("UO", other.Sequence);
        Assert.Contains("Other.", exception.Message);
        Assert.Contains("Unoptimized error.", exception.Message);
    }

    /// <summary>
    /// A kernel that is marked to load without optimizations but embeds no
    /// source loads the optimized kernel, and an exception while compiling
    /// without optimizations falls back to it as well.
    /// </summary>
    [Fact]
    public void UnoptimizedLoadWithoutSourceOrWithException_LoadsOptimized()
    {
        var kernel = CreateKernel();
        kernel.LoadsUnoptimized = true;

        var noSource = new PipelineScript(null, Created(5));
        Assert.Equal(5, noSource.Load(kernel));
        Assert.Equal("UO", noSource.Sequence);

        var calls = new List<char>();
        var state = MetalKernel.CreatePipelineState(
            kernel,
            () =>
            {
                calls.Add('O');
                return Created(6);
            },
            () =>
            {
                calls.Add('U');
                throw new MetalException(
                    MetalError.LibraryCompilationFailed,
                    "Library error.");
            });
        Assert.Equal(6, state);
        Assert.Equal("UO", new string([.. calls]));
    }
}

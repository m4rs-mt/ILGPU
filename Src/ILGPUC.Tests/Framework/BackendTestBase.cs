// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BackendTestBase.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Util;
using ILGPUC.Backends;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Tests.Kernels;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Base class for Stage 2 (backend code generation + native compile) tests.
/// GPU backends skip if the native compiler is not found.
/// </summary>
public abstract class BackendTestBase : DisposeBase
{
    private readonly CompilationHelper _helper;
    private readonly ITestOutputHelper _output;

    protected BackendType Backend { get; }

    protected BackendTestBase(ITestOutputHelper output, BackendType backend)
    {
        _output = output;
        Backend = backend;
        _helper = new CompilationHelper(backend);
    }

    /// <summary>
    /// Assert source generation succeeds (non-empty source, non-empty entry
    /// point). If the kernel requires backend capabilities this backend
    /// doesn't support (Float64 / Float64Atomics / Float16), skips instead.
    /// The C# of the CPU backend is also compiled together with its launcher.
    /// </summary>
    protected void AssertSourceGenerationSucceeds(
        MethodInfo kernel,
        CompilationProperties? props = null,
        BackendCapability required = BackendCapability.None)
    {
        var unsupported = BackendCapabilities.GetUnsupported(Backend, required);
        Skip.If(
            unsupported != BackendCapability.None,
            $"{Backend} does not support: {unsupported}");

        var result = Backend == BackendType.CPU
            ? AssertCpuCompilationSucceeds(kernel, props)
            : AssertionRecorder.Run(
                () => _helper.GenerateBackendCode(kernel, Backend, props));

        // The source is only written to the test output if a check fails, as it
        // would otherwise be marshalled to the test host for every passing case
        bool isSourceEmpty = string.IsNullOrWhiteSpace(result.SourceCode);
        bool isEntryPointEmpty = string.IsNullOrWhiteSpace(result.EntryPointName);
        if (isSourceEmpty || isEntryPointEmpty)
        {
            _output.WriteLine($"// Entry point: {result.EntryPointName}");
            _output.WriteLine(result.SourceCode);
        }
        Assert.False(isSourceEmpty, "Source code generation produced empty output");
        Assert.False(isEntryPointEmpty, "Entry point name is empty");
    }

    /// <summary>
    /// The kernels whose launchers are rejected by design with ILGPU1200
    /// (<see cref="KernelDiagnostic.UnsupportedConstructId"/>), and why. Their
    /// CPU rows assert the rejection and generate the kernel source only. Every
    /// other kernel must get a launcher that compiles.
    /// </summary>
    private static readonly Dictionary<MethodInfo, string> s_rejectedLaunchers =
        new()
        {
            [GetKernel(
                typeof(WideViewHolderKernels),
                nameof(WideViewHolderKernels.Int128ViewHolderKernel))] =
                "the halves of an Int128 field next to a view",
            [GetKernel(
                typeof(WideViewHolderKernels),
                nameof(WideViewHolderKernels.UInt128ViewHolderKernel))] =
                "the halves of a UInt128 field next to a view",
            [GetKernel(
                typeof(WideViewHolderKernels),
                nameof(WideViewHolderKernels.PaddedInt128ViewHolderKernel))] =
                "the halves of a padded Int128 field next to a view",
            [GetKernel(
                typeof(WideViewHolderKernels),
                nameof(WideViewHolderKernels.NestedInt128ViewHolderKernel))] =
                "the halves of an Int128 field next to a view in a nested structure",
        };

    /// <summary>
    /// Generates the C# of a CPU kernel and its launcher as the build command
    /// does for a launch site and asserts that it compiles without warnings,
    /// which only the execution tests would check otherwise.
    /// </summary>
    private CodeGenerationResult AssertCpuCompilationSucceeds(
        MethodInfo kernel,
        CompilationProperties? props)
    {
        var (launch, typeNames, fieldAccessors) = CpuSourceCompiler.GetLaunch(kernel);
        (CodeGenerationResult, CompiledKernelGenerationResult) Generate() =>
            AssertionRecorder.Run(
                () => _helper.GenerateCompiledKernel(
                    kernel, Backend, launch, typeNames, fieldAccessors, props));

        if (s_rejectedLaunchers.TryGetValue(kernel, out var reason))
        {
            // Launchers cannot reach the fields of Int128 values one by one (see
            // StructParameterLauncherTests)
            bool isRejected = false;
            try
            {
                var exception = Assert.Throws<KernelCompilationException>(
                    () => Generate());
                Assert.Equal(KernelDiagnostic.UnsupportedConstructId, exception.Id);
                isRejected = true;
            }
            finally
            {
                // The note is only written if a check fails
                if (!isRejected)
                    _output.WriteLine($"// No launcher, it cannot reach {reason}");
            }
            return AssertionRecorder.Run(
                () => _helper.GenerateBackendCode(kernel, Backend, props));
        }

        var (compiled, compiledKernel) = Generate();
        var diagnostics = CpuSourceCompiler.GetDiagnostics(compiledKernel.SourceCode);
        if (!diagnostics.IsEmpty)
            _output.WriteLine(compiledKernel.SourceCode);
        Assert.True(
            diagnostics.IsEmpty,
            "The generated C# does not compile without warnings:" +
            Environment.NewLine +
            CpuSourceCompiler.Format(diagnostics));
        return compiled;
    }

    /// <summary>
    /// Assert native compilation succeeds (skips if compiler unavailable or
    /// the kernel requires capabilities this backend does not support).
    /// </summary>
    protected async Task AssertNativeCompilationSucceeds(
        MethodInfo kernel,
        CompilationProperties? props = null,
        BackendCapability required = BackendCapability.None)
    {
        // Skip if kernel requires unsupported capabilities
        var unsupported = BackendCapabilities.GetUnsupported(Backend, required);
        Skip.If(
            unsupported != BackendCapability.None,
            $"{Backend} does not support: {unsupported}");

        var available = await Availability.IsCompilerAvailableAsync(Backend);
        Skip.IfNot(available, $"Native compiler for {Backend} is not available");

        var result = await AssertionRecorder.RunAsync(
            () => _helper.CompileToNativeAsync(kernel, Backend, props));

        Assert.NotNull(result);
        Assert.True(
            result!.Success,
            $"Native compilation failed: {result.StdErr}");
    }

    /// <summary>
    /// Resolve kernel method by name from a kernel class.
    /// </summary>
    protected static MethodInfo GetKernel(Type kernelClass, string name) =>
        kernelClass.GetMethod(
            name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new ArgumentException(
            $"Method '{name}' not found on type '{kernelClass.Name}'");

    protected override void Dispose(bool disposing)
    {
        _helper.Dispose();
        base.Dispose(disposing);
    }
}

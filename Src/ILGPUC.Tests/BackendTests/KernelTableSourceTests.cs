// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelTableSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that generated kernels keep no loaded kernel of their own: the registrar
/// registers one instance of each compiled kernel, and the launchers pass it to the
/// accelerator of the stream, which keeps the loaded kernel of each accelerator.
/// </summary>
public sealed partial class KernelTableSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// An implicitly grouped kernel. Declared outside the <c>ILGPUC.Tests.Kernels</c>
    /// namespace so that <c>KernelRegistry</c> does not discover it.
    /// </summary>
    private static class ImplicitKernels
    {
        public static void Implicit1DKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = index;
    }

    /// <summary>
    /// Each backend with the kernel type its launchers request.
    /// </summary>
    public static TheoryData<BackendType, string> LaunchedKernels => new()
    {
        { BackendType.CPU, "Kernel" },
        { BackendType.Cuda, "CudaKernel" },
        { BackendType.ROCm, "ROCmKernel" },
        { BackendType.OpenCL, "CLKernel" },
        { BackendType.Metal, "MetalKernel" },
    };

    [GeneratedRegex(@"internal sealed class (\w+) :")]
    private static partial Regex ClassNameRegex();

    /// <summary>
    /// The generated kernel has one static instance and no static loaded kernel, and
    /// its launcher gets the loaded kernel of the stream's accelerator for it.
    /// </summary>
    [Theory]
    [MemberData(nameof(LaunchedKernels))]
    public void Launcher_GetsLoadedKernelOfStreamAccelerator(
        BackendType backend,
        string kernelType)
    {
        var wrapper = GenerateWrapper(backend);
        var className = ClassNameRegex().Match(wrapper).Groups[1].Value;
        Assert.NotEmpty(className);

        Assert.Contains(
            $"public static readonly {className} Instance = new();",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            $"stream.GetCompiledKernel<{kernelType}>({className}.Instance, ",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "public override string DisplayName => ",
            wrapper,
            StringComparison.Ordinal);
        Assert.DoesNotContain("_runtimeKernel", wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("OnKernelLoaded", wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "stream.VerifyCompiledKernel(",
            wrapper,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The kernel is reported under the name that ILGPUC gives it, in its load
    /// statuses and in the errors of its launcher, instead of the generated name.
    /// </summary>
    [Theory]
    [MemberData(nameof(LaunchedKernels))]
    public void Wrapper_ReportsTheDisplayName(BackendType backend, string kernelType)
    {
        const string DisplayName = "Demo.Host.Kernel (Program.cs:12)";
        var wrapper = GenerateWrapper(backend, DisplayName);

        Assert.Contains(
            $"public override string DisplayName => \"{DisplayName}\";",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            $"stream.GetCompiledKernel<{kernelType}>(",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            $", \"{DisplayName}\", ILGPU.Runtime.AcceleratorType.",
            wrapper,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The registrar registers the static instance of each generated kernel.
    /// </summary>
    [Fact]
    public void Registrar_RegistersKernelInstances()
    {
        var registrar = KernelRegistrarGenerator.Generate(
            AcceleratorType.Metal,
            ["First_CompiledKernel", "Second_CompiledKernel"]);
        output.WriteLine(registrar);
        Assert.Contains(
            "Context.RegisterKernels<First_CompiledKernel>" +
                "([First_CompiledKernel.Instance]);",
            registrar,
            StringComparison.Ordinal);
        Assert.Contains(
            "Context.RegisterKernels<Second_CompiledKernel>" +
                "([Second_CompiledKernel.Instance]);",
            registrar,
            StringComparison.Ordinal);
        Assert.DoesNotContain("new ", registrar, StringComparison.Ordinal);
    }

    /// <summary>
    /// Generates the launcher wrapper of the implicitly grouped kernel.
    /// </summary>
    private string GenerateWrapper(BackendType backend, string? displayName = null)
    {
        var kernel = typeof(ImplicitKernels).GetMethod(
            nameof(ImplicitKernels.Implicit1DKernel),
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var (_, wrapper) = AssertionRecorder.Run(() => helper.GenerateLauncher(
            kernel,
            backend,
            EntryPointLaunch.Implicit(1),
            displayName: displayName));
        output.WriteLine($"// ----- {backend} -----");
        output.WriteLine(wrapper);
        return wrapper;
    }
}

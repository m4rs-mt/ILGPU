// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UncheckedAssertionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;
using Location = ILGPUC.IR.Location;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that kernels containing assertions are reported once per kernel with a
/// warning (ILGPU1221) when assertions are enabled, as no backend checks them, and
/// that the checks of the ILGPU library are not reported.
/// </summary>
public sealed class UncheckedAssertionTests
{
    #region Kernels

    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry. The reported lines are marked with a comment naming them,
    // which the tests look up to check the reported location. Trace.Assert is
    // compiled in Debug and Release builds of this project, Debug.Assert only in
    // Debug builds.
    private static class Kernels
    {
        private static int Checked(int value)
        {
            Trace.Assert(value != int.MinValue, "Overflow"); // Checked
            return Math.Abs(value);
        }

        public static void ManyAssertionsKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Trace.Assert(index < data.Length, "Index out of range"); // ManyAssertions
            Trace.Assert(data[index] >= 0);
            Debug.Assert(data[index] < 1000, "Value too large");
            if (data[index] == 42)
                Debug.Fail("Unexpected value");
            data[index] = Checked(data[index]);
        }

        public static void FirstHelperKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Checked(data[index]);
        }

        public static void SecondHelperKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Checked(data[index] + 1);
        }

        public static void ConstantTrueAssertionKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Trace.Assert(true, "Always true");
            data[index] = index;
        }

        public static void LibraryChecksKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var tail = data.SubView(1, data.Length - 1);
            tail[index] = data[index] + 1;
        }

        public static void AsAligned16Kernel(
            Index1D index,
            ArrayView<int> data)
        {
            var aligned = data.AsAligned16();
            if (index < aligned.Length)
                aligned[index] = index;
        }

        public static void AsAlignedKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            int alignment)
        {
            var aligned = data.AsAligned(alignment);
            if (index < aligned.Length)
                aligned[index] = index;
        }
    }

    private static MethodInfo GetKernel(string name) =>
        typeof(Kernels).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException($"Kernel method '{name}' not found.");

    /// <summary>
    /// Compiles the given kernel for the given backend and returns the warnings
    /// about its code.
    /// </summary>
    private static async Task<KernelCompilationWarning[]> GetWarningsAsync(
        string kernelName,
        BackendType backend = BackendType.CPU,
        CompilationProperties? properties = null)
    {
        var result = await new KernelCompiler(properties).CompileKernelAsync(
            GetKernel(kernelName),
            CompilationHelper.CreateBackend(backend));
        return [.. result.Warnings];
    }

    /// <summary>
    /// Asserts that the given location points at the line of this file marked
    /// with the given comment.
    /// </summary>
    private static void AssertLocation(
        Location location,
        string marker,
        [CallerFilePath] string sourcePath = "")
    {
        var fileLocation = Assert.IsAssignableFrom<FileLocation>(location);
        Assert.Equal(
            Path.GetFileName(sourcePath),
            Path.GetFileName(fileLocation.FileName));
        var lines = File.ReadAllLines(sourcePath);
        int line = Array.FindIndex(
            lines,
            l => l.EndsWith("// " + marker, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, $"Marker '{marker}' not found");
        Assert.Equal(line, fileLocation.StartLine);
    }

    #endregion

    #region Warnings

    [Fact]
    public async Task ManyAssertions_ReportOneWarningAtTheFirstAssertion()
    {
        var warning = Assert.Single(
            await GetWarningsAsync(nameof(Kernels.ManyAssertionsKernel)));

        Assert.Equal("ILGPU1221", warning.Id);
        Assert.Equal(
            "Kernel 'ManyAssertionsKernel' contains assertions, which are not " +
            "checked in kernels: a failing Debug.Assert, Trace.Assert or Debug.Fail " +
            "neither stops the kernel nor reports an error. Check the results of " +
            "the kernel on the host instead.",
            warning.Message);
        AssertLocation(warning.Location, "ManyAssertions");
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public async Task EveryBackend_ReportsTheSameWarning(BackendType backend)
    {
        var expected = Assert.Single(
            await GetWarningsAsync(nameof(Kernels.ManyAssertionsKernel)));
        var warning = Assert.Single(
            await GetWarningsAsync(nameof(Kernels.ManyAssertionsKernel), backend));

        // Reported once by the build, which removes warnings that are equal
        Assert.Equal(
            KernelCompilationErrors.CreateWarning(expected, null).ToString(),
            KernelCompilationErrors.CreateWarning(warning, null).ToString());
    }

    [Fact]
    public async Task AssertionInHelper_IsReportedForEveryKernelCallingIt()
    {
        var first = Assert.Single(
            await GetWarningsAsync(nameof(Kernels.FirstHelperKernel)));
        var second = Assert.Single(
            await GetWarningsAsync(nameof(Kernels.SecondHelperKernel)));

        Assert.StartsWith(
            "Kernel 'FirstHelperKernel' contains assertions",
            first.Message,
            StringComparison.Ordinal);
        Assert.StartsWith(
            "Kernel 'SecondHelperKernel' contains assertions",
            second.Message,
            StringComparison.Ordinal);
        AssertLocation(first.Location, "Checked");
        AssertLocation(second.Location, "Checked");
    }

    [Fact]
    public async Task DisabledAssertions_ReportNoWarning() =>
        Assert.Empty(await GetWarningsAsync(
            nameof(Kernels.ManyAssertionsKernel),
            properties: new CompilationProperties { EnableAssertions = false }));

    [Fact]
    public async Task ConstantTrueAssertion_ReportsNoWarning() =>
        Assert.Empty(
            await GetWarningsAsync(nameof(Kernels.ConstantTrueAssertionKernel)));

    [Fact]
    public async Task LibraryChecks_ReportNoWarning()
    {
        // The view accesses contain the index checks of the ILGPU library
        using var helper = new CompilationHelper(BackendType.CPU);
        var properties = new CompilationProperties();
        var module = Optimizer.CreateTransformer(properties.OptimizationLevel).Apply(
            properties,
            helper.TypeManager,
            helper.CompileToModule(
                GetKernel(nameof(Kernels.LibraryChecksKernel)),
                properties));
        var assertions = new List<DebugAssertOperation>();
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var entry in block)
                {
                    if (entry.Value is DebugAssertOperation assertion)
                        assertions.Add(assertion);
                }
            }
        }
        Assert.NotEmpty(assertions);
        Assert.All(assertions, assertion => Assert.True(assertion.IsLibraryCheck));

        Assert.Empty(await GetWarningsAsync(nameof(Kernels.LibraryChecksKernel)));
    }

    /// <summary>
    /// The alignment checks of AsAligned and AsAligned16 are checks of the ILGPU
    /// library: kernels that only mark views as aligned contain no assertion of
    /// their own.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.AsAligned16Kernel))]
    [InlineData(nameof(Kernels.AsAlignedKernel))]
    public async Task AsAligned_ReportsNoWarning(string kernelName)
    {
        foreach (var backend in new[] { BackendType.CPU, BackendType.Metal })
            Assert.Empty(await GetWarningsAsync(kernelName, backend));
    }

    #endregion

    #region Build Diagnostics

    /// <summary>
    /// A program launching two kernels with assertions, one of them in a helper
    /// shared with a kernel without assertions of its own.
    /// </summary>
    private const string BuildSource = """
        using System.Diagnostics;
        using ILGPU;
        using ILGPU.Runtime;

        static class K
        {
            static int Half(int value)
            {
                Debug.Assert(value % 2 == 0, "Odd value"); // helper
                return value / 2;
            }

            public static void First(Index1D index, ArrayView<int> view)
            {
                Debug.Assert(index < view.Length); // first
                Debug.Assert(view[index] >= 0, "Negative value");
                if (view[index] > 100)
                    Debug.Fail("Too large");
                view[index] = Half(view[index]);
            }

            public static void Second(Index1D index, ArrayView<int> view) =>
                view[index] = Half(index * 2);

            public static void Third(Index1D index, ArrayView<int> view) =>
                view[index] = index;
        }

        static class Program
        {
            static void Main()
            {
                using var context = Context.Create(b => b.Default());
                using var accelerator = context.GetPreferredDevice(preferCPU: true)
                    .CreateAccelerator(context);
                var stream = accelerator.DefaultStream;
                using var buffer = stream.Allocate1D<int>(4);
                var view = buffer.View;
                stream.Launch((Index1D)4, index => K.First(index, view));
                stream.Launch((Index1D)4, index => K.Second(index, view));
                stream.Launch((Index1D)4, index => K.Third(index, view));
                stream.Synchronize();
            }
        }
        """;

    /// <summary>
    /// Returns the line of <see cref="BuildSource"/> marked with the given comment.
    /// </summary>
    private static int GetLine(string marker) =>
        Array.FindIndex(
            BuildSource.Split('\n'),
            l => l.TrimEnd().EndsWith("// " + marker, StringComparison.Ordinal)) + 1;

    /// <summary>
    /// Builds <see cref="BuildSource"/> for the CPU, Cuda and Metal backends and
    /// returns the reported diagnostics.
    /// </summary>
    /// <param name="optimizationLevel">The optimization level of the IL.</param>
    /// <param name="defineDebug">True to define the DEBUG symbol.</param>
    /// <param name="properties">The kernel compilation properties.</param>
    private static async Task<string[]> BuildAsync(
        RoslynOptimizationLevel optimizationLevel,
        bool defineDebug,
        CompilationProperties? properties = null)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [BuildSource],
            "AssertionTest",
            optimizationLevel: optimizationLevel);
        if (defineDebug)
        {
            // Debug.Assert calls are only compiled with the DEBUG symbol
            var tree = compilation.SyntaxTrees.Single();
            var options = ((CSharpParseOptions)tree.Options)
                .WithPreprocessorSymbols("DEBUG");
            compilation = compilation.ReplaceSyntaxTree(
                tree,
                CSharpSyntaxTree.ParseText(BuildSource, options, tree.FilePath));
        }
        var analysis = CompilationRewriter.Analyze(compilation);
        Assert.Empty(analysis.Diagnostics);

        var provider = await MainKernelProvider.CreateAsync(
            compilation,
            analysis,
            [
                CompilationHelper.CreateBackend(BackendType.CPU),
                CompilationHelper.CreateBackend(BackendType.Cuda),
                CompilationHelper.CreateBackend(BackendType.Metal),
            ],
            new KernelCompiler(properties));
        return [.. provider.Diagnostics.Select(diagnostic => diagnostic.ToString())];
    }

    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public async Task Build_ReportsOneWarningPerKernelWithAssertions(
        RoslynOptimizationLevel optimizationLevel)
    {
        var diagnostics = await BuildAsync(optimizationLevel, defineDebug: true);

        Assert.Equal(2, diagnostics.Length);
        Assert.All(diagnostics, diagnostic => Assert.Contains(
            "): warning ILGPU1221: Kernel '",
            diagnostic,
            StringComparison.Ordinal));
        Assert.Single(diagnostics, diagnostic =>
            diagnostic.StartsWith(
                $"source0.cs({GetLine("first")},",
                StringComparison.Ordinal) &&
            diagnostic.Contains("Kernel 'First'", StringComparison.Ordinal));
        Assert.Single(diagnostics, diagnostic =>
            diagnostic.StartsWith(
                $"source0.cs({GetLine("helper")},",
                StringComparison.Ordinal) &&
            diagnostic.Contains("Kernel 'Second'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public async Task Build_WithDisabledAssertions_ReportsNoWarning(
        RoslynOptimizationLevel optimizationLevel) =>
        Assert.Empty(await BuildAsync(
            optimizationLevel,
            defineDebug: true,
            new CompilationProperties { EnableAssertions = false }));

    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public async Task Build_WithoutDebugSymbol_ReportsNoWarning(
        RoslynOptimizationLevel optimizationLevel) =>
        Assert.Empty(await BuildAsync(optimizationLevel, defineDebug: false));

    #endregion
}

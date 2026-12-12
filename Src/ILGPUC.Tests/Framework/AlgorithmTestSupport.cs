// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmTestSupport.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Compilers;
using ILGPUC.Roslyn.Algorithms;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Roslyn.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// The result of instantiating and analyzing the algorithm calls of a program.
/// </summary>
/// <param name="Original">The compilation of the program.</param>
/// <param name="Instantiation">The instantiation of its algorithm calls.</param>
/// <param name="Analysis">
/// The analysis of the instantiated compilation, or null if the instantiation failed.
/// </param>
internal sealed record AlgorithmBuild(
    CSharpCompilation Original,
    AlgorithmInstantiation Instantiation,
    AnalysisResult? Analysis)
{
    /// <summary>
    /// Returns all diagnostics of the instantiation and the analysis.
    /// </summary>
    internal IEnumerable<BuildDiagnostic> Diagnostics =>
        Instantiation.Diagnostics.Concat(Analysis?.Diagnostics ?? []);
}

/// <summary>
/// Shared helpers of the tests of the ILGPU algorithms that ILGPUC compiles at their
/// calls: the build path of the build command up to the analysis, compile-only builds
/// of the algorithm kernels, assertions of their diagnostics, and the shared sources of
/// the algorithm test programs.
/// </summary>
public static class AlgorithmTestSupport
{
    /// <summary>
    /// The shared source of the Metal programs that load every algorithm kernel again
    /// with a lower limit of threads per group (<c>AlgorithmKernelLimits.Limit</c>).
    /// </summary>
    public const string KernelLimitsSource =
        "TestPrograms/Algorithms/Shared/AlgorithmKernelLimits.cs";

    /// <summary>
    /// The warp size of the CPU device that programs emulate to run every kernel with
    /// groups of two threads (<c>CPUDevice.Emulated(2)</c>); execution tests set
    /// <c>CpuSimdWidth</c> to it.
    /// </summary>
    public const int EmulatedWarpSize = 2;

    /// <summary>
    /// The using directives of programs that call algorithms.
    /// </summary>
    public const string Usings = AlgorithmCallSamples.Usings;

    /// <summary>
    /// Instantiates and analyzes the algorithm calls of the given sources like the
    /// build command does.
    /// </summary>
    /// <param name="sources">The sources of the program.</param>
    /// <param name="assemblyName">The name of the assembly.</param>
    /// <param name="isLibrary">True to build a library.</param>
    /// <param name="parseOptions">The parse options, or the defaults.</param>
    /// <param name="options">The compilation options, or the defaults.</param>
    /// <param name="generatedSources">Sources that a source generator produced.</param>
    /// <returns>The build.</returns>
    internal static AlgorithmBuild Build(
        string[] sources,
        string assemblyName = "program",
        bool isLibrary = false,
        CSharpParseOptions? parseOptions = null,
        CSharpCompilationOptions? options = null,
        string[]? generatedSources = null)
    {
        parseOptions ??= RoslynCompiler.ParseOptions;
        var trees = sources.Select((source, i) => CSharpSyntaxTree.ParseText(
            source,
            parseOptions,
            path: $"source{i}.cs")).ToList();
        var generated = (generatedSources ?? []).Select((source, i) =>
            CSharpSyntaxTree.ParseText(
                source,
                parseOptions,
                path: $"generated{i}.g.cs")).ToList();
        var compilation = CSharpCompilation.Create(
            assemblyName,
            trees.Concat(generated),
            RoslynCompiler.GetDefaultReferences(),
            options ?? RoslynCompiler.CreateOptions(
                isLibrary ? OutputKind.DynamicallyLinkedLibrary
                    : OutputKind.ConsoleApplication));
        var instantiation = AlgorithmInstantiator.Instantiate(
            compilation,
            assemblyName,
            parseOptions,
            generated.ToHashSet(),
            CancellationToken.None);
        if (instantiation.HasErrors)
            return new AlgorithmBuild(compilation, instantiation, null);
        var analysis = CompilationRewriter.Analyze(
            instantiation.Compilation,
            new AnalysisOptions(
                GeneratedTrees: generated.ToHashSet(),
                AssemblyName: assemblyName,
                IsLibrary: isLibrary,
                Algorithms: instantiation));
        return new AlgorithmBuild(compilation, instantiation, analysis);
    }

    /// <summary>
    /// Builds the given program sources and compiles all of their kernels for the
    /// given backend through the kernel compilation of the build command, without
    /// running them, and natively when the compiler of the backend is available.
    /// </summary>
    /// <param name="backend">The backend.</param>
    /// <param name="sources">The sources of the program.</param>
    /// <returns>The build and the diagnostics of the kernel compilation.</returns>
    internal static async Task<(AlgorithmBuild Build, IReadOnlyList<BuildDiagnostic>
        Diagnostics)> BuildAlgorithmProgramAsync(
        BackendType backend,
        params string[] sources)
    {
        var build = Build(sources);
        Assert.False(
            build.Diagnostics.Any(d => d.IsError),
            string.Join("\n", build.Diagnostics));
        ICompilerManager? manager = null;
        if (backend != BackendType.CPU &&
            await Availability.IsCompilerAvailableAsync(backend) &&
            Availability.MapToTarget(backend) is { } target)
        {
            manager = await CompilerManagerFactory.ResolveAsync(target);
        }
        var provider = await MainKernelProvider.CreateAsync(
            build.Instantiation.Compilation,
            build.Analysis!,
            [CompilationHelper.CreateBackend(backend)],
            new KernelCompiler(new CompilationProperties()),
            manager);
        return (build, provider.Diagnostics);
    }

    /// <summary>
    /// Builds the given program sources for the given backend and asserts that the
    /// kernel compilation fails with error ILGPU1223 at the given line and column of
    /// the first source, naming the algorithm, the parameter and the collective.
    /// </summary>
    /// <param name="backend">The backend.</param>
    /// <param name="source">The source of the program.</param>
    /// <param name="line">The one-based line of the user's argument.</param>
    /// <param name="column">The one-based column of the user's argument.</param>
    /// <param name="algorithm">The public name of the algorithm.</param>
    /// <param name="parameter">The parameter of the operation.</param>
    /// <param name="collective">The collective, such as Group.Reduce.</param>
    internal static async Task AssertAlgorithmOperationError(
        BackendType backend,
        string source,
        int line,
        int column,
        string algorithm,
        string parameter,
        string collective)
    {
        var exception = await Assert.ThrowsAsync<KernelDiagnosticException>(
            () => BuildAlgorithmProgramAsync(backend, source));
        var diagnostic = exception.Diagnostic;
        Assert.Equal(KernelDiagnostic.UnsupportedAlgorithmOperationId, diagnostic.Id);
        DiagnosticLocationAssert.At(diagnostic.Location, "source0.cs", line, column);
        Assert.Contains(
            $"ILGPU algorithm '{algorithm}",
            diagnostic.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"takes as '{parameter}'",
            diagnostic.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            $"values with {collective},",
            diagnostic.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Returns the source of a C# helper for test programs that counts the elements
    /// of two arrays that differ and prints them with a label.
    /// </summary>
    public const string PrintMismatches = """
        static void PrintMismatches<T>(string label, T[] expected, T[] actual)
            where T : System.IEquatable<T>
        {
            int mismatches = 0;
            for (int i = 0; i < expected.Length; ++i)
            {
                if (!expected[i].Equals(actual[i]))
                    ++mismatches;
            }
            System.Console.WriteLine($"{label} mismatches {mismatches}");
        }
        """;
}

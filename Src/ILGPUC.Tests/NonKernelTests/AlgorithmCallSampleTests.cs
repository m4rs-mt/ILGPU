// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmCallSampleTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using System.Linq;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Compiles the sample calls of every algorithm family
/// (<see cref="IAlgorithmCallSamples"/>) in one consumer program: every
/// <c>[CompiledAtCallSite]</c> method of ILGPU is called, every call compiles and
/// analyzes without diagnostics (also in a library whose internals are visible to a
/// friend assembly, and under strict consumer settings), and every call is the call
/// site of its own kernels.
/// </summary>
public sealed class AlgorithmCallSampleTests
{
    /// <summary>
    /// The IVT prefix of the library variant of the program.
    /// </summary>
    private const string FriendPrefix =
        "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Friend\")]";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Samples_CompileWithoutDiagnostics(bool isLibrary)
    {
        var source = AlgorithmCallSamples.BuildProgram(
            AlgorithmCallSamples.Families,
            isLibrary ? FriendPrefix : string.Empty);
        var build = AlgorithmTestSupport.Build(
            [source],
            isLibrary ? "SamplesLibrary" : "program",
            isLibrary);
        Assert.Empty(build.Diagnostics.Select(d => d.ToString()));
        Assert.NotNull(build.Analysis);
    }

    /// <summary>
    /// Every marked method of ILGPU is called by at least one sample.
    /// </summary>
    [Fact]
    public void Samples_CoverEveryMarkedMethod()
    {
        var build = AlgorithmTestSupport.Build(
            [AlgorithmCallSamples.BuildProgram(AlgorithmCallSamples.Families)]);
        var called = build.Instantiation.Calls.Select(c => c.OriginalDocId).ToHashSet();
        var marked = typeof(ILGPU.Grid).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<CompiledAtCallSiteAttribute>() is not null)
            .ToList();
        Assert.NotEmpty(marked);
        var compilation = build.Original;
        foreach (var method in marked)
        {
            var symbol = compilation
                .GetTypeByMetadataName(method.DeclaringType!.FullName!)!
                .GetMembers(method.Name)
                .OfType<IMethodSymbol>()
                .Where(m => m.Parameters.Length == method.GetParameters().Length &&
                    m.TypeParameters.Length == method.GetGenericArguments().Length &&
                    m.Parameters.Select(p => p.Name).SequenceEqual(
                        method.GetParameters().Select(p => p.Name)))
                .Select(m => m.GetDocumentationCommentId())
                .ToList();
            Assert.True(
                symbol.Any(id => id is not null && called.Contains(id)),
                $"No sample calls '{method.DeclaringType!.Name}.{method.Name}' " +
                $"({string.Join(
                    ", ",
                    method.GetParameters().Select(p => p.ParameterType.Name))}); " +
                $"add a sample to the family's IAlgorithmCallSamples.");
        }
    }

    /// <summary>
    /// The samples compile under strict consumer settings: overflow checks,
    /// warnings as errors and nullable annotations.
    /// </summary>
    [Fact]
    public void Samples_CompileUnderStrictSettings()
    {
        var options = RoslynCompiler.CreateOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithOverflowChecks(true)
            .WithGeneralDiagnosticOption(ReportDiagnostic.Error)
            .WithNullableContextOptions(NullableContextOptions.Enable);
        var build = AlgorithmTestSupport.Build(
            ["global using System.Linq;\n" +
                AlgorithmCallSamples.BuildProgram(AlgorithmCallSamples.Families)],
            "Strict",
            options: options);
        Assert.Empty(build.Diagnostics.Select(d => d.ToString()));
    }

    /// <summary>
    /// Every call has exactly one tree, every launch in an algorithm tree is an
    /// inline kernel, and no kernel name or compiled kernel class belongs to two
    /// trees.
    /// </summary>
    [Fact]
    public void Samples_HaveOneTreeAndOwnKernelsPerCall()
    {
        var build = AlgorithmTestSupport.Build(
            [AlgorithmCallSamples.BuildProgram(AlgorithmCallSamples.Families)]);
        var instantiation = build.Instantiation;
        Assert.Equal(instantiation.Calls.Count, instantiation.AlgorithmTrees.Count);
        Assert.Equal(
            instantiation.Calls.Count,
            instantiation.Calls.Select(c => c.Tree).Distinct().Count());
        var kernels = build.Analysis!.AllKernels
            .Where(k => instantiation.AlgorithmTrees.Contains(
                k.LaunchInfo.Invocation.SyntaxTree))
            .ToList();
        Assert.NotEmpty(kernels);
        Assert.All(kernels, k => Assert.Null(k.KernelMethod));
        var treesByName = kernels
            .GroupBy(k => k.KernelName)
            .Where(g => g.Select(k => k.LaunchInfo.Invocation.SyntaxTree).Distinct()
                .Count() > 1)
            .Select(g => g.Key);
        Assert.Empty(treesByName);
        Assert.Equal(
            build.Analysis.UniqueKernels.Count,
            build.Analysis.UniqueKernels.Select(k => k.KernelName).Distinct().Count());
        DiagnosticLocationAssert.NoneInGeneratedTrees(
            instantiation,
            build.Diagnostics.Select(d => d.Location));
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BuildOptimizationOptionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System.CommandLine;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Xunit;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that the <c>--optimize</c> option of <c>ilgpuc build</c> selects the Roslyn
/// optimization level of the project's sources, and thereby the IL kernels are
/// compiled from. The MSBuild integration tests cannot tell, since their kernels
/// produce the same output from debug and optimized IL.
/// </summary>
public sealed class BuildOptimizationOptionTests
{
    private const string Source =
        "public static class C { public static int F(int x) " +
        "{ int y = x + 1; return y; } }";

    private static CSharpCompilationOptions ParseOptions(params string[] args)
    {
        var root = new RootCommand();
        var build = new Program.BuildCommand(root);
        return build.CreateCompilationOptions(root.Parse(["build", .. args]));
    }

    private static byte[] CompileAndGetIL(CSharpCompilationOptions options)
    {
        var trusted = (string)System.AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!;
        var references = trusted
            .Split(Path.PathSeparator)
            .Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create(
            "OptimizationOptionTest",
            [CSharpSyntaxTree.ParseText(Source)],
            references,
            options);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("\n", result.Diagnostics));
        stream.Position = 0;
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(stream);
            return assembly.GetType("C")!
                .GetMethod("F", BindingFlags.Public | BindingFlags.Static)!
                .GetMethodBody()!
                .GetILAsByteArray()!;
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public void Optimize_SelectsReleaseOptimizationLevel() =>
        Assert.Equal(
            RoslynOptimizationLevel.Release,
            ParseOptions("--optimize").OptimizationLevel);

    [Fact]
    public void NoOptimize_SelectsDebugOptimizationLevel() =>
        Assert.Equal(
            RoslynOptimizationLevel.Debug,
            ParseOptions().OptimizationLevel);

    [Fact]
    public void Optimize_ChangesTheEmittedIL()
    {
        var debug = CompileAndGetIL(ParseOptions());
        var release = CompileAndGetIL(ParseOptions("--optimize"));

        // Debug IL starts with a nop and keeps the local of the source; the optimized
        // IL is reduced to ldarg, ldc, add and ret
        Assert.Equal(0x00, debug[0]);
        Assert.True(release.Length < debug.Length);
        Assert.NotEqual(0x00, release[0]);
    }
}

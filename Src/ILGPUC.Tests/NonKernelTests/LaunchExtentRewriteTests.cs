// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchExtentRewriteTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.IO;
using System.Linq;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the extents that rewritten launch sites pass to the generated launchers:
/// the per-dimension extents of 2D and 3D launches over long indices go through a
/// range check, grouped launches pass no user extent, implicitly grouped launches
/// evaluate their stream and extent once into locals of the launch parameter
/// types, and the number of threads of 2D and 3D launches is computed with an
/// overflow check.
/// </summary>
public sealed class LaunchExtentRewriteTests(ITestOutputHelper output) : IDisposable
{
    private const string LaunchDimension =
        "global::ILGPU.Runtime.AcceleratorStream.GetLaunchDimension(";

    private readonly string _outputDir = Path.Combine(
        Path.GetTempPath(),
        $"ilgpu_extent_tests_{Guid.NewGuid():N}");

    /// <summary>
    /// Removes the output directory.
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_outputDir))
            Directory.Delete(_outputDir, recursive: true);
    }

    /// <summary>
    /// Rewrites the given program to disk, compiles the rewritten source together
    /// with the generated sources, and returns the rewritten launch of each
    /// method of the program by method name: the launch statement, or the block
    /// of its locals and the launch statement.
    /// </summary>
    private ILookup<string, string> RewriteAndCompile(string program)
    {
        var compilation = RoslynCompiler.CreateCompilation([program], "ExtentTest");
        int count = new CompilationRewriter().RewriteToDisk(
            compilation,
            CompilationRewriter.Analyze(compilation),
            _outputDir);
        Assert.Equal(1, count);

        var parseOptions = CSharpParseOptions.Default
            .WithLanguageVersion(LanguageVersion.CSharp13);
        var rewritten = CSharpSyntaxTree.ParseText(
            File.ReadAllText(Path.Combine(_outputDir, "rewritten", "source0.cs")),
            parseOptions);
        var generated = Directory
            .GetFiles(Path.Combine(_outputDir, "generated"), "*.cs")
            .Select(file => CSharpSyntaxTree.ParseText(
                File.ReadAllText(file),
                parseOptions,
                path: file));

        var result = compilation
            .RemoveAllSyntaxTrees()
            .AddSyntaxTrees([rewritten, .. generated]);
        var errors = result.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var launches = rewritten.GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Where(m => m.Body is not null)
            .SelectMany(m => m.Body!.Statements
                .Where(s => s is ExpressionStatementSyntax or BlockSyntax)
                .Select(s => (m.Identifier.ValueText, s.ToString())))
            .Where(l => l.Item2.Contains("_CompiledKernel", StringComparison.Ordinal))
            .ToLookup(l => l.ValueText, l => l.Item2);
        foreach (var launch in launches.SelectMany(l => l.Select(s => (l.Key, s))))
            output.WriteLine($"{launch.Key}: {launch.s}");
        return launches;
    }

    /// <summary>
    /// Returns the number of occurrences of the given text.
    /// </summary>
    private static int Count(string text, string value) =>
        (text.Length - text.Replace(value, "", StringComparison.Ordinal).Length)
        / value.Length;

    /// <summary>
    /// The <c>Launch</c> overloads and <c>Launch2D</c>/<c>Launch3D</c> for long
    /// indices check the extent of each dimension, and so do launches over int
    /// indices.
    /// </summary>
    [Fact]
    public void MultiDimensionalLaunches_CheckDimensions()
    {
        var launches = RewriteAndCompile("""
            using ILGPU;
            using ILGPU.Runtime;

            static class Program
            {
                static void Launch2D(AcceleratorStream stream, ArrayView<long> view)
                {
                    stream.Launch(
                        new LongIndex2D(5, 3),
                        (LongIndex2D i) => view[i.Y * 5 + i.X] = i.X);
                }

                static void Launch3D(
                    AcceleratorStream stream, ArrayView<long> view, LongIndex3D extent)
                {
                    stream.Launch(extent, i => view[i.X] = i.Z);
                }

                static void Launch2DStride(AcceleratorStream stream, ArrayView<long> view)
                {
                    stream.Launch2D<Stride2D.DenseX>(
                        new LongIndex2D(5, 3),
                        i => view[i.Y * 5 + i.X] = i.Y);
                }

                static void LaunchInt2D(AcceleratorStream stream, ArrayView<int> view)
                {
                    stream.Launch(
                        new Index2D(5, 3),
                        (Index2D i) => view[i.Y * 5 + i.X] = i.X);
                }

                static void Main() { }
            }
            """);

        var launch2D = Assert.Single(launches["Launch2D"]);
        Assert.Equal(2, Count(launch2D, LaunchDimension));
        Assert.Contains(
            LaunchDimension + "_ilgpuc_extent.X), " +
                LaunchDimension + "_ilgpuc_extent.Y)",
            launch2D,
            StringComparison.Ordinal);

        var launch3D = Assert.Single(launches["Launch3D"]);
        Assert.Contains(
            LaunchDimension + "_ilgpuc_extent.X), " +
                LaunchDimension + "_ilgpuc_extent.Y), " +
                LaunchDimension + "_ilgpuc_extent.Z)",
            launch3D,
            StringComparison.Ordinal);

        var launch2DStride = Assert.Single(launches["Launch2DStride"]);
        Assert.Equal(2, Count(launch2DStride, LaunchDimension));

        var launchInt2D = Assert.Single(launches["LaunchInt2D"]);
        Assert.Contains(
            LaunchDimension + "_ilgpuc_extent.X), " +
                LaunchDimension + "_ilgpuc_extent.Y)",
            launchInt2D,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Grouped launches pass 0 as the user extent, as their launchers take the
    /// launch geometry from the resolved launch configuration, so the launch site
    /// evaluates the configuration expression once.
    /// </summary>
    [Fact]
    public void GroupedLaunch_PassesNoUserExtent()
    {
        var launches = RewriteAndCompile("""
            using ILGPU;
            using ILGPU.Runtime;

            static class Program
            {
                static KernelConfig NextConfig() => new KernelConfig(4, 0);

                static void LaunchGrouped(AcceleratorStream stream, ArrayView<int> view)
                {
                    stream.Launch(
                        NextConfig(),
                        (KernelIndex i) => view[i.GridIndex] = 1);
                }

                static void Main() { }
            }
            """);

        var grouped = Assert.Single(launches["LaunchGrouped"]);
        Assert.Contains("(stream, NextConfig(), 0L, ", grouped, StringComparison.Ordinal);
        Assert.Equal(1, Count(grouped, "NextConfig()"));
    }

    /// <summary>
    /// Implicitly grouped launches bind their stream and extent to locals, the
    /// extent with the type of the launch parameter, so that the launch site
    /// evaluates both once and in their original order.
    /// </summary>
    [Fact]
    public void ImplicitLaunches_EvaluateStreamAndExtentOnce()
    {
        var launches = RewriteAndCompile("""
            using ILGPU;
            using ILGPU.Runtime;

            static class Program
            {
                static AcceleratorStream NextStream() => null!;
                static int NextSize() => 5;
                static Index2D NextExtent2D() => new Index2D(5, 3);
                static Index3D NextExtent3D() => new Index3D(5, 3, 2);
                static LongIndex2D NextLongExtent2D() => new LongIndex2D(5, 3);
                static LongIndex3D NextLongExtent3D() => new LongIndex3D(5, 3, 2);

                static void Launch1D(ArrayView<int> view)
                {
                    NextStream().Launch(NextSize(), i => view[i] = 1);
                }

                static void Launch2D(ArrayView<int> view)
                {
                    NextStream().Launch(
                        NextExtent2D(),
                        (Index2D i) => view[i.Y * 5 + i.X] = 1);
                }

                static void Launch3D(ArrayView<int> view)
                {
                    NextStream().Launch(
                        NextExtent3D(),
                        (Index3D i) => view[i.Z * 15 + i.Y * 5 + i.X] = 1);
                }

                static void LaunchLong2D(ArrayView<long> view)
                {
                    NextStream().Launch(
                        NextLongExtent2D(),
                        (LongIndex2D i) => view[i.Y * 5 + i.X] = 1);
                }

                static void LaunchLong3D(ArrayView<long> view)
                {
                    NextStream().Launch3D<Stride3D.DenseXY>(
                        NextLongExtent3D(),
                        i => view[i.Z * 15 + i.Y * 5 + i.X] = 1);
                }

                static void Main() { }
            }
            """);

        foreach (var (name, extent, type) in new[]
        {
            ("Launch1D", "NextSize()", "global::ILGPU.Index1D"),
            ("Launch2D", "NextExtent2D()", "global::ILGPU.Index2D"),
            ("Launch3D", "NextExtent3D()", "global::ILGPU.Index3D"),
            ("LaunchLong2D", "NextLongExtent2D()", "global::ILGPU.LongIndex2D"),
            ("LaunchLong3D", "NextLongExtent3D()", "global::ILGPU.LongIndex3D"),
        })
        {
            var launch = Assert.Single(launches[name]);
            Assert.Equal(1, Count(launch, "NextStream()"));
            Assert.Equal(1, Count(launch, extent));
            Assert.StartsWith(
                "{ global::ILGPU.Runtime.AcceleratorStream _ilgpuc_stream = " +
                    "NextStream(); " +
                    type + " _ilgpuc_extent = " + extent + "; ",
                launch,
                StringComparison.Ordinal);
            Assert.Contains(
                "_CompiledKernel.Launch(_ilgpuc_stream, " +
                    "global::ILGPU.KernelConfig.ForThreads(",
                launch,
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                "ComputeKernelConfig",
                launch,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Variables declared by the stream or extent expression of an implicitly
    /// grouped launch (out variables and pattern variables) stay in scope after
    /// the launch, like in the original statement: the locals of the launch are
    /// not wrapped in a block, and several launches of a method get distinct
    /// local names.
    /// </summary>
    [Fact]
    public void ImplicitLaunches_KeepExpressionVariablesInScope()
    {
        var launches = RewriteAndCompile("""
            using ILGPU;
            using ILGPU.Runtime;

            static class Program
            {
                static int Next(out int value)
                {
                    value = 5;
                    return value;
                }

                static AcceleratorStream Pick(out int value)
                {
                    value = 3;
                    return null!;
                }

                static void LaunchOut(
                    AcceleratorStream stream,
                    ArrayView<int> view,
                    object boxed,
                    int[] array)
                {
                    stream.Launch(Next(out var n), i => view[i] = 1);
                    view[0] = n;
                    stream.Launch(Next(out int m), i => view[i] = 2);
                    view[1] = m;
                    Pick(out var s).Launch(5, i => view[i] = 3);
                    view[2] = s;
                    stream.Launch(boxed is var p ? 5 : 1, i => view[i] = 4);
                    view[3] = p.GetHashCode();
                    stream.Launch(array is [..] items ? 5 : 1, i => view[i] = 5);
                }

                static void Main() { }
            }
            """);

        var all = launches["LaunchOut"].ToList();
        Assert.Equal(5, all.Count);
        for (int i = 0; i < all.Count; ++i)
        {
            Assert.DoesNotContain("{", all[i], StringComparison.Ordinal);
            Assert.Contains($"_ilgpuc_extent{i + 1}", all[i], StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The extents of 2D and 3D launches may be value tuples, which convert to
    /// the index type of the launch parameter, and target-typed expressions.
    /// </summary>
    [Fact]
    public void TupleExtents_ConvertToLaunchIndex()
    {
        var launches = RewriteAndCompile("""
            using ILGPU;
            using ILGPU.Runtime;

            static class Program
            {
                static void Launch2D(AcceleratorStream stream, ArrayView<int> view)
                {
                    stream.Launch((5, 3), (Index2D i) => view[i.Y * 5 + i.X] = 1);
                }

                static void Launch3D(AcceleratorStream stream, ArrayView<int> view)
                {
                    stream.Launch3D(
                        (5, 3, 2),
                        (Index3D i) => view[i.Z * 15 + i.Y * 5 + i.X] = 1);
                }

                static void LaunchLong2D(
                    AcceleratorStream stream, ArrayView<long> view, long width)
                {
                    var extent = (Width: width, Height: 3L);
                    stream.Launch(extent, (LongIndex2D i) => view[i.Y * 5 + i.X] = 1);
                }

                static void LaunchStride2D(AcceleratorStream stream, ArrayView<int> view)
                {
                    stream.Launch2D<Stride2D.DenseY>(
                        (5, 3),
                        i => view[i.Y * 5 + i.X] = 1);
                }

                static void LaunchNew2D(AcceleratorStream stream, ArrayView<int> view)
                {
                    stream.Launch(new(5, 3), (Index2D i) => view[i.Y * 5 + i.X] = 1);
                }

                static void Main() { }
            }
            """);

        foreach (var (name, declaration) in new[]
        {
            ("Launch2D", "global::ILGPU.Index2D _ilgpuc_extent = (5, 3);"),
            ("Launch3D", "global::ILGPU.Index3D _ilgpuc_extent = (5, 3, 2);"),
            ("LaunchLong2D", "global::ILGPU.LongIndex2D _ilgpuc_extent = extent;"),
            ("LaunchStride2D", "global::ILGPU.Index2D _ilgpuc_extent = (5, 3);"),
            ("LaunchNew2D", "global::ILGPU.Index2D _ilgpuc_extent = new(5, 3);"),
        })
        {
            var launch = Assert.Single(launches[name]);
            Assert.Contains(declaration, launch, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The number of threads of 2D and 3D launches is widened to <c>long</c>
    /// before multiplying the dimensions: 65537 x 65537 threads of an Index2D
    /// launch are 2^32 + 131073 threads, not 131073.
    /// </summary>
    [Fact]
    public void MultiDimensionalLaunches_ComputeCheckedThreadCount()
    {
        var launches = RewriteAndCompile("""
            using ILGPU;
            using ILGPU.Runtime;

            static class Program
            {
                static void Launch2D(AcceleratorStream stream, ArrayView<int> view)
                {
                    stream.Launch(
                        new Index2D(65537, 65537),
                        (Index2D i) => view[i.X] = 1);
                }

                static void Launch3D(AcceleratorStream stream, ArrayView<int> view)
                {
                    stream.Launch3D(
                        new Index3D(65537, 1, 65537),
                        (Index3D i) => view[i.X] = 1);
                }

                static void Main() { }
            }
            """);

        const string Count2D =
            "global::ILGPU.Runtime.AcceleratorStream.GetLaunchThreadCount(" +
            "_ilgpuc_extent.X, _ilgpuc_extent.Y)";
        var launch2D = Assert.Single(launches["Launch2D"]);
        Assert.Contains(
            "KernelConfig.ForThreads(" + Count2D + "), " + Count2D + ", ",
            launch2D,
            StringComparison.Ordinal);

        const string Count3D =
            "global::ILGPU.Runtime.AcceleratorStream.GetLaunchThreadCount(" +
            "_ilgpuc_extent.X, _ilgpuc_extent.Y, _ilgpuc_extent.Z)";
        var launch3D = Assert.Single(launches["Launch3D"]);
        Assert.Contains(
            "KernelConfig.ForThreads(" + Count3D + "), " + Count3D + ", ",
            launch3D,
            StringComparison.Ordinal);
    }
}

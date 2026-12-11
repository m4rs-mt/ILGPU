// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ManifestWriterTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that the build command removes the sources of earlier builds, which the
/// build targets would otherwise compile next to the current ones.
/// </summary>
public sealed class ManifestWriterTests : IDisposable
{
    private readonly string _outputDir = Path.Combine(
        Path.GetTempPath(),
        $"ilgpu_manifest_tests_{Guid.NewGuid():N}");

    /// <summary>
    /// Removes the output directory.
    /// </summary>
    public void Dispose()
    {
        if (Directory.Exists(_outputDir))
            Directory.Delete(_outputDir, recursive: true);
    }

    /// <summary>
    /// Creates the files of an earlier build, and a file of another tool.
    /// </summary>
    private void CreateStaleOutput()
    {
        foreach (var path in new[]
        {
            "rewritten/Old.cs",
            "rewritten/Sub/Nested.cs",
            "generated/Old_CompiledKernel.cs",
            "generated/CPUKernelRegistrar.cs",
            "generated/ILGPUKernelDispatch.cs",
            "manifest.txt",
            "dump/kernel.il",
        })
        {
            var full = Path.Combine(_outputDir, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "stale");
        }
    }

    private string[] ListFiles() =>
        [.. Directory.GetFiles(_outputDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_outputDir, f).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)];

    [Fact]
    public void Clean_RemovesOnlyTheSourcesAndManifestOfEarlierBuilds()
    {
        CreateStaleOutput();

        ManifestWriter.Clean(_outputDir);

        Assert.Equal(new[] { "dump/kernel.il" }, ListFiles());
    }

    [Fact]
    public void Clean_IgnoresMissingOutputDirectory() =>
        ManifestWriter.Clean(_outputDir);

    [Fact]
    public void RewriteToDisk_WithoutLaunches_RemovesSourcesOfRemovedLaunches()
    {
        CreateStaleOutput();
        var compilation = RoslynCompiler.CreateCompilation(
            ["static class Program { static void Main() { } }"],
            "NoLaunchTest");

        int count = new CompilationRewriter().RewriteToDisk(
            compilation,
            CompilationRewriter.Analyze(compilation),
            _outputDir);

        Assert.Equal(0, count);
        Assert.Equal(new[] { "dump/kernel.il", "manifest.txt" }, ListFiles());
        Assert.Equal("", File.ReadAllText(Path.Combine(_outputDir, "manifest.txt")));
    }

    [Fact]
    public void RewriteToDisk_WithLaunches_ReplacesSourcesOfEarlierBuilds()
    {
        CreateStaleOutput();
        var compilation = RoslynCompiler.CreateCompilation(
            ["""
            using ILGPU;
            using ILGPU.Runtime;

            static class Program
            {
                static void Run(
                    AcceleratorStream stream,
                    ArrayView1D<int, Stride1D.Dense> view)
                {
                    stream.Launch((Index1D)4, i => view[i] = 1);
                }
            }
            """],
            "LaunchTest");

        int count = new CompilationRewriter().RewriteToDisk(
            compilation,
            CompilationRewriter.Analyze(compilation),
            _outputDir);

        Assert.Equal(1, count);
        var files = ListFiles();
        Assert.DoesNotContain("rewritten/Old.cs", files);
        Assert.DoesNotContain("rewritten/Sub/Nested.cs", files);
        Assert.DoesNotContain("generated/Old_CompiledKernel.cs", files);
        Assert.DoesNotContain("generated/CPUKernelRegistrar.cs", files);
        Assert.Contains("rewritten/source0.cs", files);
        Assert.Contains("dump/kernel.il", files);
    }
}

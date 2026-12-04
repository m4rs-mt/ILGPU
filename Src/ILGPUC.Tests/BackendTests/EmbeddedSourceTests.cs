// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: EmbeddedSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using System;
using System.CommandLine;
using System.IO;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that compiled kernel classes with a native binary embed the kernel
/// source only if <see cref="CompilationProperties.EmbedKernelSource"/> asks
/// for it, on every backend.
/// </summary>
public sealed class EmbeddedSourceTests
{
    internal static void AddKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] += 1;
    }

    /// <summary>
    /// A kernel without views, whose generated class compiles on its own: the
    /// classes of view arguments are emitted separately from it.
    /// </summary>
    internal static void ScalarKernel(Index1D index, int value)
    {
        if (index.X < value)
            Warp.Barrier();
    }

    private static readonly MethodInfo Scalar =
        typeof(EmbeddedSourceTests).GetMethod(
            nameof(ScalarKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo Add = typeof(EmbeddedSourceTests).GetMethod(
        nameof(AddKernel),
        BindingFlags.NonPublic | BindingFlags.Static)!;

    private const string SourceConstant = "private const string KernelSource = @\"";
    private const string SourceOverride = "GetSourceAsString() => KernelSource;";
    private const string BinaryOverride = "GetCompiledBinary() => KernelBinary;";

    /// <summary>
    /// Returns the wrapper of <see cref="AddKernel"/> with a binary or, if
    /// the binary is omitted, in source mode.
    /// </summary>
    private static (string Source, string Wrapper) Generate(
        BackendType backend,
        bool embedSource,
        bool withBinary = true,
        MethodInfo? method = null)
    {
        using var helper = new CompilationHelper(backend);
        var (compiled, wrapper) = helper.GenerateLauncher(
            method ?? Add,
            backend,
            props: new CompilationProperties { EmbedKernelSource = embedSource },
            compiledBinary: withBinary ? [1, 2, 3] : null);
        return (compiled.SourceCode, wrapper);
    }

    private static (string Source, string Wrapper) GenerateWithBinary(
        BackendType backend,
        bool embedSource) =>
        Generate(backend, embedSource);

    /// <summary>
    /// Compiles the wrapper with Roslyn and creates the compiled kernel.
    /// </summary>
    private static CompiledKernel CreateCompiledKernel(string wrapper)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [wrapper],
            "EmbeddedSourceKernel",
            OutputKind.DynamicallyLinkedLibrary);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var kernelType = Assert.Single(
            assembly.GetTypes(),
            type => typeof(CompiledKernel).IsAssignableFrom(type) &&
                !type.IsNested);
        return (CompiledKernel)Activator.CreateInstance(kernelType)!;
    }

    /// <summary>
    /// By default, a class with a binary embeds no source.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void Binary_EmbedsNoSourceByDefault(BackendType backend)
    {
        var (_, wrapper) = GenerateWithBinary(backend, embedSource: false);

        Assert.Contains(BinaryOverride, wrapper);
        Assert.DoesNotContain("KernelSource", wrapper);
    }

    /// <summary>
    /// With the opt-in, a class with a binary embeds the source as well and
    /// returns it from <c>GetSourceAsString</c>.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void Binary_EmbedsSourceWhenRequested(BackendType backend)
    {
        var (source, wrapper) = GenerateWithBinary(backend, embedSource: true);

        Assert.Contains(BinaryOverride, wrapper);
        Assert.Contains(SourceConstant, wrapper);
        Assert.Contains(SourceOverride, wrapper);
        Assert.Contains(source.Replace("\"", "\"\""), wrapper);
    }

    /// <summary>
    /// Without a binary, a class always embeds the source, whatever the option
    /// says, and no binary.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, false)]
    [InlineData(BackendType.Cuda, true)]
    [InlineData(BackendType.ROCm, false)]
    [InlineData(BackendType.ROCm, true)]
    [InlineData(BackendType.OpenCL, false)]
    [InlineData(BackendType.OpenCL, true)]
    [InlineData(BackendType.Metal, false)]
    [InlineData(BackendType.Metal, true)]
    public void SourceMode_AlwaysEmbedsSource(BackendType backend, bool embedSource)
    {
        var (source, wrapper) = Generate(backend, embedSource, withBinary: false);

        Assert.Contains(SourceConstant, wrapper);
        Assert.Contains(SourceOverride, wrapper);
        Assert.Contains(source.Replace("\"", "\"\""), wrapper);
        Assert.DoesNotContain("KernelBinary", wrapper);
    }

    /// <summary>
    /// The generated classes compile in every mode, and return the source of
    /// the kernel if and only if they embed it.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, true, false)]
    [InlineData(BackendType.Cuda, true, true)]
    [InlineData(BackendType.Cuda, false, false)]
    [InlineData(BackendType.ROCm, true, false)]
    [InlineData(BackendType.ROCm, true, true)]
    [InlineData(BackendType.ROCm, false, false)]
    [InlineData(BackendType.OpenCL, true, false)]
    [InlineData(BackendType.OpenCL, true, true)]
    [InlineData(BackendType.OpenCL, false, false)]
    [InlineData(BackendType.Metal, true, false)]
    [InlineData(BackendType.Metal, true, true)]
    [InlineData(BackendType.Metal, false, false)]
    public void GeneratedClass_CompilesAndReturnsEmbeddedSource(
        BackendType backend,
        bool withBinary,
        bool embedSource)
    {
        var (source, wrapper) = Generate(
            backend,
            embedSource,
            withBinary,
            Scalar);
        var kernel = CreateCompiledKernel(wrapper);

        if (!withBinary || embedSource)
        {
            // The verbatim string starts on a new line
            Assert.Equal(source, kernel.GetSourceAsString().TrimStart('\n'));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(
                () => kernel.GetSourceAsString());
        }
        Assert.Equal(withBinary, kernel.GetCompiledBinaryOrDefault().Length > 0);
    }

    /// <summary>
    /// CPU kernels are C# code, which the option does not change.
    /// </summary>
    [Fact]
    public void CPU_IgnoresOption()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        foreach (var embedSource in new[] { false, true })
        {
            var (_, wrapper) = helper.GenerateLauncher(
                Add,
                BackendType.CPU,
                props: new CompilationProperties { EmbedKernelSource = embedSource });
            Assert.DoesNotContain("KernelSource", wrapper);
        }
    }

    /// <summary>
    /// The source is not embedded next to binaries unless the command line
    /// asks for it.
    /// </summary>
    [Theory]
    [InlineData(new string[0], false)]
    [InlineData(new[] { "--embed-source" }, true)]
    [InlineData(new[] { "--embed-source", "true" }, true)]
    [InlineData(new[] { "--embed-source", "false" }, false)]
    public void CommandLine_SelectsEmbedSource(string[] args, bool expected)
    {
        Assert.False(new CompilationProperties().EmbedKernelSource);

        var command = new Command("compile");
        var options = new Program.CompilationPropertiesOptions(command);
        var result = command.Parse(args);

        Assert.Empty(result.Errors);
        Assert.Equal(expected, options.GetProperties(result).EmbedKernelSource);
    }
}

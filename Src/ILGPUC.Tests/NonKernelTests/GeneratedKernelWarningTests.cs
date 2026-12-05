// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GeneratedKernelWarningTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// The compiled kernel classes and registrars generated for every backend
/// compile without warnings, which projects built with TreatWarningsAsErrors
/// turn into errors: the classes inherit <c>GeneralAcceleratorType</c> from their
/// base classes instead of hiding it (CS0108), embedding the source instead of
/// a binary is not a <c>#warning</c> (CS1030), and every generated file is marked
/// <c>&lt;auto-generated/&gt;</c>, so that analyzers skip it and the compiler
/// gives it a disabled nullable context, in which the string temporaries of CPU
/// kernels with assertions do not trip nullable reference types (CS8600).
/// </summary>
public sealed class GeneratedKernelWarningTests
{
    /// <summary>
    /// Declared outside the <c>ILGPUC.Tests.Kernels</c> namespace so that the
    /// kernel registry does not discover it.
    /// </summary>
    private static class WarningKernels
    {
        public static void DoubleKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = index.X * 2;
    }

    [Theory]
    [InlineData(BackendType.CPU, CompilationMode.Debug)]
    [InlineData(BackendType.CPU, CompilationMode.Release)]
    [InlineData(BackendType.Metal, CompilationMode.Debug)]
    [InlineData(BackendType.Metal, CompilationMode.Release)]
    [InlineData(BackendType.Cuda, CompilationMode.Debug)]
    [InlineData(BackendType.Cuda, CompilationMode.Release)]
    [InlineData(BackendType.OpenCL, CompilationMode.Debug)]
    [InlineData(BackendType.OpenCL, CompilationMode.Release)]
    [InlineData(BackendType.ROCm, CompilationMode.Debug)]
    [InlineData(BackendType.ROCm, CompilationMode.Release)]
    public void GeneratedClasses_CompileWithoutWarnings(
        BackendType backend,
        CompilationMode mode)
    {
        // The build command names the parameters and their fields as Roslyn
        // sees them
        var references = RoslynCompiler.CreateCompilation(
            [],
            "References",
            OutputKind.DynamicallyLinkedLibrary);
        var viewType = references
            .GetTypeByMetadataName(typeof(ArrayView1D<,>).FullName!)!
            .Construct(
                references.GetSpecialType(SpecialType.System_Int32),
                references.GetTypeByMetadataName(typeof(Stride1D.Dense).FullName!)!);

        using var helper = new CompilationHelper();
        var kernel = typeof(WarningKernels).GetMethod(
            nameof(WarningKernels.DoubleKernel))!;
        var (compiled, wrapper) = helper.GenerateLauncher(
            kernel,
            backend,
            props: new CompilationProperties().WithMode(mode),
            launchParamTypeNames:
                [LauncherStubGenerator.FormatTypeNamePublic(viewType)],
            launchParamFieldAccessors:
                [LauncherStubGenerator.ExtractFieldAccessors(viewType)]);

        // The registrar needs the class to implement ICompiledKernelKind
        var className = $"{compiled.EntryPointName}_CompiledKernel";
        var acceleratorType = Enum.Parse<AcceleratorType>(backend.ToString());
        var registrar = KernelRegistrarGenerator.Generate(
            acceleratorType,
            [className]);

        var compilation = RoslynCompiler.CreateCompilation(
            [wrapper, registrar],
            "GeneratedKernelWarnings",
            OutputKind.DynamicallyLinkedLibrary);
        compilation = compilation.WithOptions(
            compilation.Options.WithWarningLevel(9999));
        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity >= DiagnosticSeverity.Warning)
            .ToArray();
        Assert.True(
            diagnostics.Length == 0,
            string.Join('\n', diagnostics.Select(d => d.ToString())) +
            "\n" + wrapper);
    }

    /// <summary>
    /// A program with a lambda kernel, a generic kernel launched through a
    /// generic wrapper, a kernel with a struct parameter holding a view and a 2D
    /// kernel.
    /// </summary>
    private const string KernelShapesProgram = """
        using System;
        using System.Numerics;
        using ILGPU;
        using ILGPU.Runtime;

        struct Scaled
        {
            public ArrayView1D<int, Stride1D.Dense> Data;
            public int Factor;
        }

        static class Kernels
        {
            public static void ScaleStruct(Index1D index, Scaled scaled) =>
                scaled.Data[index] = scaled.Data[index] * scaled.Factor;

            public static void Scale<T>(
                Index1D index,
                ArrayView1D<T, Stride1D.Dense> data,
                T factor)
                where T : unmanaged, INumber<T> =>
                data[index] = data[index] * factor;

            public static void Fill2D(
                Index2D index,
                ArrayView1D<int, Stride1D.Dense> data,
                int width) =>
                data[index.X + index.Y * width] = index.X + index.Y * 1000;
        }

        static class Program
        {
            static void Run<T>(
                AcceleratorStream stream,
                ArrayView1D<T, Stride1D.Dense> data,
                T factor)
                where T : unmanaged, INumber<T>
            {
                stream.Launch(data.IntExtent, i => Kernels.Scale(i, data, factor));
            }

            static void Main()
            {
                using var context = Context.Create(b => b.Default());
                using var accelerator = context.GetPreferredDevice(preferCPU: true)
                    .CreateAccelerator(context);
                var stream = accelerator.DefaultStream;
                using var buffer = stream.Allocate1D<int>(4);
                var view = buffer.View;
                int offset = 5;
                stream.Launch((Index1D)4, i => view[i] = i + offset);
                var scaled = new Scaled { Data = view, Factor = 2 };
                stream.Launch((Index1D)4, i => Kernels.ScaleStruct(i, scaled));
                Run(stream, view, 3);
                stream.Launch(new Index2D(2, 2), i => Kernels.Fill2D(i, view, 2));
                stream.Synchronize();
                Console.WriteLine(string.Join(" ", buffer.GetAsArray1D()));
            }
        }
        """;

    [Theory]
    [InlineData("CPU", CompilationMode.Debug)]
    [InlineData("CPU", CompilationMode.Release)]
    [InlineData("Metal", CompilationMode.Debug)]
    [InlineData("Cuda", CompilationMode.Debug)]
    [InlineData("OpenCL", CompilationMode.Debug)]
    [InlineData("ROCm", CompilationMode.Debug)]
    [InlineData("CPU;Metal;Cuda;OpenCL;ROCm", CompilationMode.Debug)]
    [InlineData("CPU;Metal;Cuda;OpenCL;ROCm", CompilationMode.Release)]
    public async Task GeneratedBuild_KernelShapes_CompileWithoutWarnings(
        string backends,
        CompilationMode mode)
    {
        // The build command without --compile: the GPU kernels embed their
        // source, so no native compiler is needed
        var compilation = RoslynCompiler.CreateCompilation(
            [KernelShapesProgram],
            "GeneratedKernelShapes");
        var analysis = CompilationRewriter.Analyze(compilation);
        Assert.Empty(analysis.Diagnostics);
        Assert.Equal(4, analysis.UniqueKernels.Count);
        var backendList = backends
            .Split(';')
            .Select(b => CompilationHelper.CreateBackend(Enum.Parse<BackendType>(b)))
            .ToArray();
        var provider = await MainKernelProvider.CreateAsync(
            compilation,
            analysis,
            backendList,
            new KernelCompiler(new CompilationProperties().WithMode(mode)));
        var rewritten = new CompilationRewriter(provider).Rewrite(
            compilation,
            analysis);

        // The registrars list the compiled kernel classes of each backend, as
        // the build command writes them
        var classNames = new Dictionary<AcceleratorType, List<string>>();
        foreach (var kernel in analysis.UniqueKernels)
        {
            var backendSources = provider.GetBackendKernelSources(kernel).ToArray();
            var classes = backendSources.Length > 0
                ? backendSources.Select(s => (s.AcceleratorType, s.ClassName))
                : backendList.Select(b =>
                    (b.AcceleratorType, $"{kernel.KernelName}_CompiledKernel"));
            foreach (var (type, className) in classes)
            {
                if (!classNames.TryGetValue(type, out var names))
                    classNames[type] = names = [];
                names.Add(className);
            }
        }
        var registrars = classNames
            .Select(e => KernelRegistrarGenerator.Generate(e.Key, e.Value))
            .ToArray();

        var generated = rewritten.GeneratedSources.Concat(registrars).ToArray();
        Assert.All(generated, source =>
            Assert.StartsWith("// <auto-generated/>", source, StringComparison.Ordinal));

        var final = rewritten.Compilation
            .AddSyntaxTrees(registrars.Select(r => CSharpSyntaxTree.ParseText(r)));
        final = final.WithOptions(final.Options.WithWarningLevel(9999));
        var diagnostics = final.GetDiagnostics()
            .Where(d => d.Severity >= DiagnosticSeverity.Warning)
            .ToArray();
        Assert.True(
            diagnostics.Length == 0,
            string.Join('\n', diagnostics.Select(d => d.ToString())) + "\n" +
            string.Join('\n', generated));
    }
}

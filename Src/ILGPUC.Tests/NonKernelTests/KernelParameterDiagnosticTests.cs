// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelParameterDiagnosticTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using System.IO;
using System.Linq;
using Xunit;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Kernel arguments that launchers cannot pass are reported at the launch
/// site as <see cref="KernelDiagnostic.UnsupportedArgumentId"/>: nullable
/// value types and structs with nullable fields, as parameters of kernel
/// methods called by launch lambdas and as captures of inline kernels, also
/// when only the type arguments of a generic launching method make them
/// nullable, kernel method parameters passed by reference, and reference types
/// and structs with fields of reference types.
/// </summary>
public sealed class KernelParameterDiagnosticTests
{
    private const string NullableMessage =
        "Kernel parameter 'value' of 'NullableKernel' has the nullable type " +
        "'int?', which cannot be passed to a kernel. Pass the value and a " +
        "separate flag that tells whether it is set instead.";

    /// <summary>
    /// Analyzes the given statements in a method that can use <c>stream</c>
    /// and <c>view</c>, next to the given kernel class, compiled with the
    /// given optimization level.
    /// </summary>
    private static AnalysisResult Analyze(
        string kernels,
        string statements,
        RoslynOptimizationLevel optimizationLevel)
    {
        var source = $$"""
            using System;
            using ILGPU;
            using ILGPU.Runtime;

            {{kernels}}

            static class Host
            {
                static void Run(
                    AcceleratorStream stream,
                    ArrayView1D<int, Stride1D.Dense> view)
                {
                    {{statements}}
                }
            }
            """;
        return AnalyzeSource(source, optimizationLevel);
    }

    /// <summary>
    /// Analyzes the given program compiled with the given optimization level.
    /// </summary>
    private static AnalysisResult AnalyzeSource(
        string source,
        RoslynOptimizationLevel optimizationLevel)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [source],
            "KernelParameterDiagnosticTest",
            optimizationLevel: optimizationLevel);
        return CompilationRewriter.Analyze(compilation);
    }

    /// <summary>
    /// Asserts that exactly the given ILGPU1103 errors were reported, in order,
    /// at the given source texts.
    /// </summary>
    private static void AssertDiagnostics(
        AnalysisResult analysis,
        params (string Source, string Message)[] expected)
    {
        Assert.Equal(expected.Length, analysis.Diagnostics.Count);
        foreach (var (diagnostic, (source, message)) in
            analysis.Diagnostics.Zip(expected))
        {
            Assert.Equal(KernelDiagnostic.UnsupportedArgumentId, diagnostic.Code);
            Assert.True(diagnostic.IsError);
            Assert.Contains(message, diagnostic.Message);
            var location = diagnostic.Location!;
            var text = location.SourceTree!.GetText().ToString(location.SourceSpan);
            Assert.Equal(source, text);
        }
    }

    private const string NullableKernel = """
        static class Kernels
        {
            public static void NullableKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, int? value)
            {
                output[0] = value.HasValue ? 1 : 0;
                output[1] = value.GetValueOrDefault();
            }

            public static void OptionalKernel(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> output,
                int? value = null) =>
                output[0] = value ?? -1;

            public static void GenericKernel<T>(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, T value) =>
                output[0] = 1;
        }
        """;

    /// <summary>
    /// An int literal passed to an int? parameter, which converts to the
    /// parameter type at the call, and an int? argument are both rejected.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void NullableParameter_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            NullableKernel,
            """
            stream.Launch((Index1D)1, i => Kernels.NullableKernel(i, view, 3));
            int? exact = 3;
            stream.Launch((Index1D)1, i => Kernels.NullableKernel(i, view, exact));
            stream.Launch((Index1D)1, i => Kernels.NullableKernel(i, view, null));
            """,
            level);

        AssertDiagnostics(
            analysis,
            ("3", NullableMessage),
            ("exact", NullableMessage),
            ("null", NullableMessage));
    }

    /// <summary>
    /// An omitted optional int? argument is reported at the kernel call.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void OmittedNullableParameter_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            NullableKernel,
            "stream.Launch((Index1D)1, i => Kernels.OptionalKernel(i, view));",
            level);

        AssertDiagnostics(
            analysis,
            ("Kernels.OptionalKernel(i, view)",
                "Kernel parameter 'value' of 'OptionalKernel' has the nullable " +
                "type 'int?'"));
    }

    /// <summary>
    /// A generic kernel method instantiated with int? has an int? parameter.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void NullableTypeArgument_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            NullableKernel,
            "stream.Launch((Index1D)1, i => Kernels.GenericKernel<int?>(i, view, 3));",
            level);

        AssertDiagnostics(
            analysis,
            ("3",
                "Kernel parameter 'value' of 'GenericKernel' has the nullable " +
                "type 'int?'"));
    }

    /// <summary>
    /// An inline kernel capturing an int? local is rejected at the capture.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void NullableCapture_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            "",
            """
            int? value = 3;
            stream.Launch((Index1D)1, i =>
            {
                view[0] = value.HasValue ? 1 : 0;
                view[1] = value.GetValueOrDefault();
            });
            """,
            level);

        AssertDiagnostics(
            analysis,
            ("value",
                "Inline kernel captures 'value' of nullable type 'int?', which " +
                "cannot be passed to a kernel. Capture the value and a separate " +
                "flag that tells whether it is set instead."));
    }

    /// <summary>
    /// Kernel method parameters declared in, ref readonly, ref and out are
    /// rejected at their arguments.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void ByRefParameters_Report1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            """
            static class Kernels
            {
                public static void InKernel(
                    Index1D i, ArrayView1D<int, Stride1D.Dense> output, in int value) =>
                    output[0] = value;

                public static void RefReadOnlyKernel(
                    Index1D i,
                    ArrayView1D<int, Stride1D.Dense> output,
                    ref readonly int value) =>
                    output[0] = value;

                public static void RefKernel(
                    Index1D i, ArrayView1D<int, Stride1D.Dense> output, ref int value) =>
                    output[0] = value;

                public static void OutKernel(
                    Index1D i, ArrayView1D<int, Stride1D.Dense> output, out int value)
                {
                    value = 5;
                    output[0] = 5;
                }
            }
            """,
            """
            int four = 4;
            stream.Launch((Index1D)1, i => Kernels.InKernel(i, view, 3));
            stream.Launch((Index1D)1, i => Kernels.RefReadOnlyKernel(i, view, in four));
            stream.Launch((Index1D)1, i => Kernels.RefKernel(i, view, ref four));
            stream.Launch((Index1D)1, i => Kernels.OutKernel(i, view, out four));
            """,
            level);

        static string Message(string kernel, string modifier) =>
            $"Kernel parameter 'value' of '{kernel}' is declared '{modifier}', " +
            $"which cannot be passed to a kernel: kernel arguments are copied by " +
            $"value. Declare it without '{modifier}', and write results to a view.";
        AssertDiagnostics(
            analysis,
            ("3", Message("InKernel", "in")),
            ("four", Message("RefReadOnlyKernel", "ref readonly")),
            ("four", Message("RefKernel", "ref")),
            ("four", Message("OutKernel", "out")));
    }

    /// <summary>
    /// An index parameter declared in or ref is rejected at the lambda's index
    /// argument, although the runtime supplies the index.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void ByRefIndexParameter_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            """
            static class Kernels
            {
                public static void InIndexKernel(
                    in Index1D i, ArrayView1D<int, Stride1D.Dense> output) =>
                    output[i] = i;

                public static void RefIndexKernel(
                    ref Index1D i, ArrayView1D<int, Stride1D.Dense> output) =>
                    output[i] = i;
            }
            """,
            """
            stream.Launch((Index1D)1, i => Kernels.InIndexKernel(i, view));
            stream.Launch((Index1D)1, i => Kernels.RefIndexKernel(ref i, view));
            """,
            level);

        static string Message(string kernel, string modifier) =>
            $"Kernel parameter 'i' of '{kernel}' is declared '{modifier}', " +
            $"which cannot be passed to a kernel: kernel arguments are copied by " +
            $"value. Declare it without '{modifier}', and write results to a view.";
        AssertDiagnostics(
            analysis,
            ("i", Message("InIndexKernel", "in")),
            ("i", Message("RefIndexKernel", "ref")));
    }

    /// <summary>
    /// The value and a flag that tells whether it is set, the replacement the
    /// diagnostics suggest, and generic kernels instantiated with non-nullable
    /// types are accepted.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void NonNullableParameters_NoDiagnostics(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            """
            static class Kernels
            {
                public static void FlagKernel(
                    Index1D index,
                    ArrayView1D<int, Stride1D.Dense> output,
                    bool hasValue,
                    int value) =>
                    output[0] = hasValue ? value : -1;

                public static void GenericKernel<T>(
                    Index1D index, ArrayView1D<int, Stride1D.Dense> output, T value)
                    where T : struct =>
                    output[0] = 1;
            }
            """,
            """
            int? value = 3;
            bool hasValue = value.HasValue;
            int v = value.GetValueOrDefault();
            stream.Launch((Index1D)1, i => Kernels.FlagKernel(i, view, hasValue, v));
            stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, 3));
            """,
            level);

        Assert.Empty(analysis.Diagnostics);
        Assert.Equal(2, analysis.UniqueKernels.Count);
    }

    /// <summary>
    /// Asserts that exactly the given ILGPU1103 errors were reported, in any
    /// order, at the given source texts.
    /// </summary>
    private static void AssertDiagnosticsInAnyOrder(
        AnalysisResult analysis,
        params (string Source, string Message)[] expected)
    {
        Assert.Equal(expected.Length, analysis.Diagnostics.Count);
        var remaining = expected.ToList();
        foreach (var diagnostic in analysis.Diagnostics)
        {
            Assert.Equal(KernelDiagnostic.UnsupportedArgumentId, diagnostic.Code);
            Assert.True(diagnostic.IsError);
            var location = diagnostic.Location!;
            var text = location.SourceTree!.GetText().ToString(location.SourceSpan);
            int index = remaining.FindIndex(e =>
                e.Source == text && diagnostic.Message.Contains(e.Message));
            Assert.True(index >= 0, $"Unexpected diagnostic at '{text}': {diagnostic}");
            remaining.RemoveAt(index);
        }
    }

    private const string GenericKernels = """
        struct Generic<T> { public T Value; public int B; }

        static class Kernels
        {
            public static void GenericKernel<T>(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, T value) =>
                output[0] = 1;

            public static void GenericHolderKernel<T>(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> output,
                Generic<T> g) =>
                output[0] = g.B;
        }
        """;

    private const string FieldKernels = """
        struct Holder { public int? Value; public int B; }

        struct Outer { public Holder Inner; public float X; }

        static class FieldKernels
        {
            public static void HolderKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, Holder h) =>
                output[0] = h.B;

            public static void OuterKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, Outer o) =>
                output[0] = o.Inner.B;

            public static void TupleKernel(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> output,
                (int? A, int B) t) =>
                output[0] = t.B;

            public static void ClosedKernel(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> output,
                Generic<int?> g) =>
                output[0] = g.B;

            public static void ViewKernel(
                Index1D index,
                ArrayView1D<Holder, Stride1D.Dense> input,
                ArrayView1D<int, Stride1D.Dense> output) =>
                output[index] = input[index].B;
        }
        """;

    private const string FieldAdvice =
        "which cannot be passed to a kernel. Store the value and a separate flag " +
        "that tells whether it is set instead.";

    /// <summary>
    /// Structs with a nullable field, also in a nested struct, a tuple and a
    /// generic struct instantiated with int?, are rejected at their arguments.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void NullableField_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            GenericKernels + FieldKernels,
            """
            var h = new Holder { Value = 3, B = 1 };
            var o = new Outer { Inner = h };
            (int? A, int B) t = (3, 1);
            var g = new Generic<int?> { Value = 3, B = 1 };
            stream.Launch((Index1D)1, i => FieldKernels.HolderKernel(i, view, h));
            stream.Launch((Index1D)1, i => FieldKernels.OuterKernel(i, view, o));
            stream.Launch((Index1D)1, i => FieldKernels.TupleKernel(i, view, t));
            stream.Launch((Index1D)1, i => FieldKernels.ClosedKernel(i, view, g));
            """,
            level);

        AssertDiagnostics(
            analysis,
            ("h",
                "Kernel parameter 'h' of 'HolderKernel' has the type 'Holder', " +
                "whose field 'Value' has the nullable type 'int?', " + FieldAdvice),
            ("o",
                "Kernel parameter 'o' of 'OuterKernel' has the type 'Outer', " +
                "whose field 'Inner.Value' has the nullable type 'int?', " +
                FieldAdvice),
            ("t",
                "Kernel parameter 't' of 'TupleKernel' has the type " +
                "'(int? A, int B)', whose field '"),
            ("g",
                "Kernel parameter 'g' of 'ClosedKernel' has the type " +
                "'Generic<int?>', whose field 'Value' has the nullable type " +
                "'int?', " + FieldAdvice));
    }

    /// <summary>
    /// An inline kernel capturing a struct with a nullable field is rejected at
    /// the capture.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void NullableFieldCapture_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            GenericKernels + FieldKernels,
            """
            var h = new Holder { Value = 3, B = 1 };
            stream.Launch((Index1D)1, i => view[0] = h.B);
            """,
            level);

        AssertDiagnostics(
            analysis,
            ("h",
                "Inline kernel captures 'h' of type 'Holder', whose field " +
                "'Value' has the nullable type 'int?', " + FieldAdvice));
    }

    /// <summary>
    /// Views of structs with nullable fields pass the elements in memory, not
    /// through launchers, and are accepted.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void NullableFieldView_NoDiagnostics(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            GenericKernels + FieldKernels,
            """
            using var buffer = stream.Allocate1D<Holder>(1);
            var input = buffer.View;
            stream.Launch((Index1D)1, i => FieldKernels.ViewKernel(i, input, view));
            """,
            level);

        Assert.Empty(analysis.Diagnostics);
    }

    /// <summary>
    /// The host methods of the generic wrapper tests: generic methods that
    /// launch kernels with their type parameter, and a generic method that
    /// forwards to one of them.
    /// </summary>
    private const string GenericHost = """
        static class Host
        {
            static void Run<T>(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
            {
                stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, value));
            }

            static void Forward<T>(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
            {
                Run(stream, view, value);
            }

            static void RunInline<T>(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
            {
                stream.Launch((Index1D)1, i => view[0] = value is null ? 0 : 1);
            }

            static void RunGeneric<T>(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
            {
                var g = new Generic<T> { Value = value, B = 1 };
                stream.Launch((Index1D)1, i => Kernels.GenericHolderKernel(i, view, g));
            }

            static void Caller(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view)
            {
                {{CALLS}}
            }
        }
        """;

    /// <summary>
    /// Analyzes the generic host methods, called with the given statements and
    /// with non-nullable type arguments, so that every launch site has a closed
    /// instantiation.
    /// </summary>
    private static AnalysisResult AnalyzeGeneric(
        string calls,
        RoslynOptimizationLevel level) =>
        AnalyzeSource(
            $"""
            using System;
            using ILGPU;
            using ILGPU.Runtime;

            {GenericKernels}

            {GenericHost.Replace("{{CALLS}}", calls)}
            """,
            level);

    /// <summary>
    /// Calls of every generic host method with non-nullable type arguments.
    /// </summary>
    private const string NonNullableCalls = """
        Run(stream, view, 4);
        RunInline(stream, view, 6);
        RunGeneric(stream, view, 7f);
        """;

    /// <summary>
    /// A generic method launching a kernel method with its T value, which the
    /// launch site cannot reject, is reported at the argument for the type
    /// arguments that make the parameter nullable: int? directly and long?
    /// through a generic method that forwards its type argument.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void GenericWrapper_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeGeneric(
            """
            Run<int?>(stream, view, 3);
            Forward<long?>(stream, view, null);
            """ + NonNullableCalls,
            level);

        AssertDiagnosticsInAnyOrder(
            analysis,
            ("value",
                "Kernel parameter 'value' of 'GenericKernel' with type arguments " +
                "<int?> has the nullable type 'int?', which cannot be passed to a " +
                "kernel. Pass the value and a separate flag that tells whether it " +
                "is set instead."),
            ("value",
                "Kernel parameter 'value' of 'GenericKernel' with type arguments " +
                "<long?> has the nullable type 'long?'"));
    }

    /// <summary>
    /// An inline kernel in a generic method capturing its T value is reported
    /// at the launch for int?.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void GenericInlineKernel_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeGeneric(
            """
            RunInline<int?>(stream, view, 3);
            """ + NonNullableCalls,
            level);

        AssertDiagnostics(
            analysis,
            ("stream.Launch((Index1D)1, i => view[0] = value is null ? 0 : 1)",
                "Inline kernel with type arguments <int?> captures 'value' of " +
                "nullable type 'int?', which cannot be passed to a kernel. Capture " +
                "the value and a separate flag that tells whether it is set " +
                "instead."));
    }

    /// <summary>
    /// A generic struct whose field has the type parameter of the launching
    /// method is reported at the argument for int?.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void GenericStructField_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeGeneric(
            """
            RunGeneric<int?>(stream, view, 3);
            """ + NonNullableCalls,
            level);

        AssertDiagnostics(
            analysis,
            ("g",
                "Kernel parameter 'g' of 'GenericHolderKernel' with type arguments " +
                "<int?> has the type 'Generic<int?>', whose field 'Value' has the " +
                "nullable type 'int?', " + FieldAdvice));
    }

    /// <summary>
    /// Generic methods called with non-nullable type arguments are accepted.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void GenericWrapperNonNullable_NoDiagnostics(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeGeneric(
            """
            Forward(stream, view, 5L);
            """ + NonNullableCalls,
            level);

        Assert.Empty(analysis.Diagnostics);
    }

    /// <summary>
    /// An application calling a public generic method of a library with int?,
    /// which instantiates the library's kernel in the application's build, is
    /// reported at the call.
    /// </summary>
    [Fact]
    public void ExternalInstantiation_Reports1103()
    {
        var library = RoslynCompiler.CreateCompilation(
            ["""
            using ILGPU;
            using ILGPU.Runtime;

            namespace TestLib;

            public static class Kernels
            {
                public static void GenericKernel<T>(
                    Index1D index, ArrayView1D<int, Stride1D.Dense> output, T value) =>
                    output[0] = 1;
            }

            public static class Library
            {
                public static void Run<T>(
                    AcceleratorStream stream,
                    ArrayView1D<int, Stride1D.Dense> view,
                    T value)
                {
                    stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, value));
                }
            }
            """],
            "TestLib",
            OutputKind.DynamicallyLinkedLibrary);
        var libraryAnalysis = CompilationRewriter.Analyze(
            library,
            new AnalysisOptions(AssemblyName: "TestLib"));
        Assert.Empty(libraryAnalysis.Diagnostics);
        var rewritten = new CompilationRewriter().Rewrite(library, libraryAnalysis);
        using var stream = new MemoryStream();
        var emit = rewritten.Compilation.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));

        var application = RoslynCompiler.CreateCompilation(
            ["""
            using ILGPU;
            using ILGPU.Runtime;

            public static class App
            {
                public static void Main(
                    AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view)
                {
                    TestLib.Library.Run<int?>(stream, view, 3);
                    TestLib.Library.Run(stream, view, 4);
                }
            }
            """],
            "TestApp",
            OutputKind.DynamicallyLinkedLibrary,
            [MetadataReference.CreateFromImage(stream.ToArray())]);
        var analysis = CompilationRewriter.Analyze(
            application,
            new AnalysisOptions(AssemblyName: "TestApp"));

        AssertDiagnostics(
            analysis,
            ("TestLib.Library.Run<int?>(stream, view, 3)",
                "Kernel parameter 'value' of 'GenericKernel' with type arguments " +
                "<int?> has the nullable type 'int?'"));
    }

    private const string UnsupportedKernels = """
        class Box { public int X; }

        struct WithOp { public Func<int, int> Op; public int B; }

        static class Kernels
        {
            public static void GenericKernel<T>(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, T value) =>
                output[0] = 1;

            public static void GenericHolderKernel<T>(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> output,
                Generic<T> g) =>
                output[0] = g.B;
        }

        struct Generic<T> { public T Value; public int B; }

        static class Host
        {
            static void Run<T>(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
            {
                stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, value));
            }

            static void RunInline<T>(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
            {
                stream.Launch((Index1D)1, i => view[0] = value is null ? 0 : 1);
            }

            static void RunGeneric<T>(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
            {
                var g = new Generic<T> { Value = value, B = 1 };
                stream.Launch((Index1D)1, i => Kernels.GenericHolderKernel(i, view, g));
            }

            static void RunGenericInline<T>(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
            {
                var g = new Generic<T> { Value = value, B = 1 };
                stream.Launch((Index1D)1, i => view[0] = g.B);
            }

            static void Forward<T>(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view, T value)
            {
                Run(stream, view, value);
            }

            static void Caller(
                AcceleratorStream stream, ArrayView1D<int, Stride1D.Dense> view)
            {
                {{CALLS}}
            }
        }
        """;

    /// <summary>
    /// Calls of every generic host method of <see cref="UnsupportedKernels"/>
    /// with supported type arguments.
    /// </summary>
    private const string SupportedCalls = """
        Run(stream, view, 1);
        RunInline(stream, view, 2f);
        RunGeneric(stream, view, 3L);
        RunGenericInline(stream, view, (byte)4);
        Forward(stream, view, 5.0);
        """;

    /// <summary>
    /// Analyzes the generic host methods of <see cref="UnsupportedKernels"/>,
    /// called with the given statements and with supported type arguments, so
    /// that every launch site has a closed instantiation.
    /// </summary>
    private static AnalysisResult AnalyzeUnsupported(
        string calls,
        RoslynOptimizationLevel level) =>
        AnalyzeSource(
            $"""
            using System;
            using ILGPU;
            using ILGPU.Runtime;

            {UnsupportedKernels.Replace("{{CALLS}}", calls + SupportedCalls)}
            """,
            level);

    private const string InlineLaunch =
        "stream.Launch((Index1D)1, i => view[0] = value is null ? 0 : 1)";

    private const string GenericInlineLaunch =
        "stream.Launch((Index1D)1, i => view[0] = g.B)";

    private const string DelegateAdvice =
        "which cannot be passed to a kernel. Pass a lambda expression or a static " +
        "method directly at the call inside the kernel, or use a generic struct " +
        "implementing an interface instead.";

    private const string DelegateFieldAdvice =
        "Delegates cannot be kernel arguments; pass the other fields separately " +
        "and the delegate as a delegate parameter of the kernel method.";

    /// <summary>
    /// A delegate type as the type argument of a generic method launching a
    /// kernel method or an inline kernel with its T value, which the launch site
    /// only shows as T, is reported at the argument and at the launch.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void GenericDelegate_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeUnsupported(
            """
            Run<Func<int, int>>(stream, view, x => x + 1);
            RunInline<Func<int, int>>(stream, view, x => x + 1);
            """,
            level);

        AssertDiagnosticsInAnyOrder(
            analysis,
            ("value",
                "Kernel parameter 'value' of 'GenericKernel' with type arguments " +
                "<System.Func<int, int>> has the delegate type " +
                "'System.Func<int, int>', " + DelegateAdvice),
            (InlineLaunch,
                "Inline kernel with type arguments <System.Func<int, int>> " +
                "captures 'value' of delegate type 'System.Func<int, int>', " +
                DelegateAdvice));
    }

    /// <summary>
    /// Classes, strings, arrays and buffers as type arguments of a generic
    /// method whose inline kernel captures its T value are reported at the
    /// launch: buffers are only passed as their views if the launch site shows
    /// their type.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void GenericReferenceCapture_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeUnsupported(
            """
            RunInline(stream, view, new Box());
            RunInline(stream, view, "text");
            RunInline(stream, view, new int[1]);
            using var buffer = stream.Allocate1D<int>(1);
            RunInline(stream, view, buffer);
            """,
            level);

        const string Advice =
            "which cannot be passed to a kernel. Capture a view or a value type " +
            "instead.";
        AssertDiagnosticsInAnyOrder(
            analysis,
            (InlineLaunch,
                "Inline kernel with type arguments <Box> captures 'value' of " +
                "reference type 'Box', " + Advice),
            (InlineLaunch,
                "Inline kernel with type arguments <string> captures 'value' of " +
                "reference type 'string', " + Advice),
            (InlineLaunch,
                "Inline kernel with type arguments <int[]> captures 'value' of " +
                "reference type 'int[]', " + Advice),
            (InlineLaunch,
                "Inline kernel with type arguments " +
                "<ILGPU.Runtime.MemoryBuffer1D<int, ILGPU.Stride1D.Dense>> captures " +
                "'value' of reference type " +
                "'ILGPU.Runtime.MemoryBuffer1D<int, ILGPU.Stride1D.Dense>', " +
                Advice));
    }

    /// <summary>
    /// Structs with a delegate field, a struct declaring one passed as T and a
    /// generic struct whose field has the type parameter instantiated with a
    /// delegate type, are reported at the argument of a kernel method and at
    /// the launch of an inline kernel.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void GenericDelegateField_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeUnsupported(
            """
            var op = new WithOp { Op = x => x + 1, B = 2 };
            Run(stream, view, op);
            RunInline(stream, view, op);
            RunGeneric<Func<int, int>>(stream, view, x => x + 1);
            RunGenericInline<Func<int, int>>(stream, view, x => x + 1);
            """,
            level);

        AssertDiagnosticsInAnyOrder(
            analysis,
            ("value",
                "Kernel argument 'value' of 'GenericKernel' with type arguments " +
                "<WithOp> has the type 'WithOp' with the delegate field 'Op'. " +
                DelegateFieldAdvice),
            (InlineLaunch,
                "Inline kernel with type arguments <WithOp> captures 'value' of " +
                "type 'WithOp', whose field 'Op' is a delegate."),
            ("g",
                "Kernel argument 'g' of 'GenericHolderKernel' with type arguments " +
                "<System.Func<int, int>> has the type " +
                "'Generic<System.Func<int, int>>' with the delegate field 'Value'. " +
                DelegateFieldAdvice),
            (GenericInlineLaunch,
                "Inline kernel with type arguments <System.Func<int, int>> captures " +
                "'g' of type 'Generic<System.Func<int, int>>', whose field 'Value' " +
                "is a delegate."));
    }

    /// <summary>
    /// Each unsupported instantiation is reported once, also through a generic
    /// method forwarding its type argument, next to accepted instantiations of
    /// the same launch sites.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void GenericUnsupported_ReportsEachInstantiationOnce(
        RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeUnsupported(
            """
            Run<Func<int, int>>(stream, view, x => x);
            Run<Func<int, int>>(stream, view, x => x + 1);
            Forward<Func<int, long>>(stream, view, x => x);
            Forward<Func<int, int>>(stream, view, x => x);
            """,
            level);

        AssertDiagnosticsInAnyOrder(
            analysis,
            ("value", "with type arguments <System.Func<int, int>> has the delegate"),
            ("value", "with type arguments <System.Func<int, long>> has the delegate"));
    }

    /// <summary>
    /// The same types at launch sites that show them keep the diagnostics of
    /// the extractor, which are not reported again after instantiation.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void ClosedUnsupported_ReportedOnceByExtractor(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeUnsupported(
            """
            var op = new WithOp { Op = x => x + 1, B = 2 };
            stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, op));
            var box = new Box();
            stream.Launch((Index1D)1, i => view[0] = box.X);
            var g = new Generic<Func<int, int>>();
            stream.Launch((Index1D)1, i => view[0] = g.B);
            """,
            level);

        AssertDiagnostics(
            analysis,
            ("op",
                "Kernel argument 'op' of type 'WithOp' has the delegate field 'Op'. " +
                DelegateFieldAdvice),
            ("box",
                "Inline kernel captures 'box' of reference type 'Box?', which " +
                "cannot be passed to a kernel."),
            ("g",
                "Inline kernel captures 'g' of type 'Generic<System.Func<int, int>>', " +
                "whose field 'Value' is a delegate."));
    }

    private const string ReferenceKernels = """
        class Box { public int X; }

        sealed class SealedBox { public int X; }

        interface IValue { int Get(); }

        struct Value : IValue { public int Get() => 1; }

        struct Named { public string Name; public int B; }

        struct Outer { public Named Inner; public int B; }

        struct Boxed { public Box Box; public int B; }

        struct WithView { public ArrayView1D<int, Stride1D.Dense> View; public int B; }

        static class Kernels
        {
            public static void BoxKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, Box value) =>
                output[0] = 1;

            public static void SealedKernel(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> output,
                SealedBox value) =>
                output[0] = value.X;

            public static void StringKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, string text) =>
                output[0] = 1;

            public static void ArrayKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, int[] values) =>
                output[0] = 1;

            public static void InterfaceKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, IValue value) =>
                output[0] = 1;

            public static void GenericKernel<T>(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, T value) =>
                output[0] = 1;

            public static void NamedKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, Named named) =>
                output[0] = named.B;

            public static void OuterKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, Outer outer) =>
                output[0] = outer.B;

            public static void BoxedKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, Boxed boxed) =>
                output[0] = boxed.B;

            public static void ViewKernel(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> output,
                ArrayView1D<int, Stride1D.Dense> input) =>
                output[0] = input[0];

            public static void WithViewKernel(
                Index1D index, ArrayView1D<int, Stride1D.Dense> output, WithView w) =>
                output[0] = w.View[0] + w.B;
        }
        """;

    private const string ReferenceAdvice =
        "which cannot be passed to a kernel. Pass a view or a value type instead.";

    /// <summary>
    /// Classes, sealed classes, strings, arrays and interfaces passed to kernel
    /// methods by launch lambdas, also as null, boxed into an interface or as
    /// the inferred type argument of a generic kernel, are reported at the
    /// argument instead of failing while compiling the kernel.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void ReferenceParameters_Report1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            ReferenceKernels,
            """
            stream.Launch((Index1D)1, i => Kernels.BoxKernel(i, view, new Box()));
            stream.Launch((Index1D)1, i => Kernels.BoxKernel(i, view, null));
            var sealedBox = new SealedBox();
            stream.Launch((Index1D)1, i => Kernels.SealedKernel(i, view, sealedBox));
            stream.Launch((Index1D)1, i => Kernels.StringKernel(i, view, "text"));
            var values = new int[1];
            stream.Launch((Index1D)1, i => Kernels.ArrayKernel(i, view, values));
            stream.Launch((Index1D)1, i => Kernels.InterfaceKernel(i, view, new Value()));
            stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, new Box()));
            """,
            level);

        AssertDiagnostics(
            analysis,
            ("new Box()",
                "Kernel argument 'new Box()' has the reference type 'Box', " +
                ReferenceAdvice),
            ("null", "Kernel argument 'null' has the reference type 'Box', "),
            ("sealedBox",
                "Kernel argument 'sealedBox' has the reference type 'SealedBox', "),
            ("\"text\"", "Kernel argument '\"text\"' has the reference type 'string', "),
            ("values", "Kernel argument 'values' has the reference type 'int[]', "),
            ("new Value()",
                "Kernel argument 'new Value()' has the reference type 'IValue', "),
            ("new Box()",
                "Kernel argument 'new Box()' has the reference type 'Box', "));
    }

    /// <summary>
    /// Structs with a string or class field, also in a nested struct, passed to
    /// kernel methods or captured by inline kernels, are reported at the
    /// argument and at the capture.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void ReferenceFields_Report1103(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            ReferenceKernels,
            """
            var named = new Named { Name = "a", B = 1 };
            stream.Launch((Index1D)1, i => Kernels.NamedKernel(i, view, named));
            var outer = new Outer();
            stream.Launch((Index1D)1, i => Kernels.OuterKernel(i, view, outer));
            var boxed = new Boxed();
            stream.Launch((Index1D)1, i => Kernels.BoxedKernel(i, view, boxed));
            stream.Launch((Index1D)1, i => view[0] = named.B);
            stream.Launch((Index1D)1, i => view[0] = outer.Inner.Name.Length);
            """,
            level);

        const string ArgumentAdvice =
            "which cannot be passed to a kernel. Pass the other fields separately " +
            "instead.";
        const string CaptureAdvice =
            "which cannot be passed to a kernel. Capture the other fields " +
            "separately instead.";
        AssertDiagnostics(
            analysis,
            ("named",
                "Kernel argument 'named' of type 'Named' has the field 'Name' of " +
                "reference type 'string', " + ArgumentAdvice),
            ("outer",
                "Kernel argument 'outer' of type 'Outer' has the field 'Inner.Name' " +
                "of reference type 'string', "),
            ("boxed",
                "Kernel argument 'boxed' of type 'Boxed' has the field 'Box' of " +
                "reference type 'Box', "),
            ("named",
                "Inline kernel captures 'named' of type 'Named', whose field 'Name' " +
                "has the reference type 'string', " + CaptureAdvice),
            ("outer",
                "Inline kernel captures 'outer' of type 'Outer', whose field " +
                "'Inner.Name' has the reference type 'string', "));
    }

    /// <summary>
    /// Buffers passed to view parameters, which convert to their views at the
    /// call, captured buffers and structs whose view fields hold references
    /// internally remain accepted.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void ViewsAndBuffers_NoReferenceDiagnostics(RoslynOptimizationLevel level)
    {
        var analysis = Analyze(
            ReferenceKernels,
            """
            using var buffer = stream.Allocate1D<int>(1);
            stream.Launch((Index1D)1, i => Kernels.ViewKernel(i, view, buffer));
            stream.Launch((Index1D)1, i => view[0] = buffer.View[0]);
            var w = new WithView { View = view, B = 1 };
            stream.Launch((Index1D)1, i => Kernels.WithViewKernel(i, view, w));
            stream.Launch((Index1D)1, i => view[0] = w.View[0] + w.B);
            stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, 1));
            """,
            level);

        Assert.Empty(analysis.Diagnostics);
        Assert.Equal(5, analysis.AllKernels.Count);
    }

    /// <summary>
    /// Classes, strings, arrays and structs with string fields that only type
    /// arguments of generic launching methods make kernel arguments are
    /// reported at the argument of a kernel method and at the launch of an
    /// inline kernel, naming the type arguments.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void GenericReferenceArgument_Reports1103(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeUnsupported(
            """
            Run(stream, view, new Box());
            Run<string>(stream, view, "text");
            Run(stream, view, new int[1]);
            RunGeneric(stream, view, "text");
            RunGenericInline(stream, view, new Box());
            """,
            level);

        AssertDiagnosticsInAnyOrder(
            analysis,
            ("value",
                "Kernel argument 'value' of 'GenericKernel' with type arguments " +
                "<Box> has the reference type 'Box', " + ReferenceAdvice),
            ("value",
                "Kernel argument 'value' of 'GenericKernel' with type arguments " +
                "<string> has the reference type 'string', "),
            ("value",
                "Kernel argument 'value' of 'GenericKernel' with type arguments " +
                "<int[]> has the reference type 'int[]', "),
            ("g",
                "Kernel argument 'g' of 'GenericHolderKernel' with type arguments " +
                "<string> has the type 'Generic<string>' with the field 'Value' of " +
                "reference type 'string', "),
            (GenericInlineLaunch,
                "Inline kernel with type arguments <Box> captures 'g' of type " +
                "'Generic<Box>', whose field 'Value' has the reference type 'Box', "));
    }

    /// <summary>
    /// The same reference types and fields at launch sites that show them keep
    /// the diagnostics of the extractor, which are not reported again after
    /// instantiation.
    /// </summary>
    [Theory]
    [InlineData(RoslynOptimizationLevel.Debug)]
    [InlineData(RoslynOptimizationLevel.Release)]
    public void ClosedReference_ReportedOnceByExtractor(RoslynOptimizationLevel level)
    {
        var analysis = AnalyzeUnsupported(
            """
            stream.Launch((Index1D)1, i => Kernels.GenericKernel(i, view, "text"));
            var g = new Generic<Box>();
            stream.Launch((Index1D)1, i => Kernels.GenericHolderKernel(i, view, g));
            stream.Launch((Index1D)1, i => view[0] = g.B);
            """,
            level);

        AssertDiagnostics(
            analysis,
            ("\"text\"",
                "Kernel argument '\"text\"' has the reference type 'string', "),
            ("g",
                "Kernel argument 'g' of type 'Generic<Box>' has the field 'Value' of " +
                "reference type 'Box', "),
            ("g",
                "Inline kernel captures 'g' of type 'Generic<Box>', whose field " +
                "'Value' has the reference type 'Box', "));
    }
}

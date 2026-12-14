// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmInstantiatorTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Algorithms;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the instantiation of ILGPU algorithm calls: every direct user call of an
/// algorithm becomes the call site of its own kernels (a generated tree of closed
/// copies per call, the call redirected to its copy), uses that ILGPUC cannot compile
/// are reported, and every diagnostic is reported at the user's original line and
/// column.
/// </summary>
public sealed class AlgorithmInstantiatorTests
{
    /// <summary>
    /// Returns a program whose method <c>Run</c> has the predefined views and the
    /// given body.
    /// </summary>
    private static string Program(string body, string declarations = "") => $$"""
        {{AlgorithmTestSupport.Usings}}

        public struct UserStruct { public int A; public float B; }
        {{declarations}}
        internal static class Host
        {
            internal static void Run(
                AcceleratorStream stream,
                ArrayView<int> intView,
                ArrayView<float> floatView,
                ArrayView<long> longView,
                ArrayView<UserStruct> structView,
                ArrayView<(int, float)> tupleView,
                ArrayView1D<int, Stride1D.General> intGeneralView,
                ArrayView1D<float, Stride1D.General> floatGeneralView)
            {
        {{body}}
            }
        }
        """;

    /// <summary>
    /// Builds the given program and asserts that neither the instantiation nor the
    /// analysis reports anything.
    /// </summary>
    private static AlgorithmBuild BuildClean(string body, string declarations = "")
    {
        var build = AlgorithmTestSupport.Build([Program(body, declarations)]);
        Assert.Empty(build.Diagnostics.Select(d => d.ToString()));
        Assert.NotNull(build.Analysis);
        return build;
    }

    /// <summary>
    /// Returns the diagnostics of a build as strings.
    /// </summary>
    private static string[] GetDiagnostics(AlgorithmBuild build) =>
        [.. build.Diagnostics.Select(d => d.ToString())];

    /// <summary>
    /// Returns the kernels of a build that were launched from algorithm trees.
    /// </summary>
    private static List<KernelDescriptor> GetAlgorithmKernels(AlgorithmBuild build) =>
    [
        .. build.Analysis!.AllKernels.Where(k =>
            build.Instantiation.AlgorithmTrees.Contains(
                k.LaunchInfo.Invocation.SyntaxTree)),
    ];

    #region Redirect shapes

    public static TheoryData<string> CallShapes => new()
    {
        "stream.Initialize(intView, 1);",
        "Initializer.Initialize(stream, intView, 1);",
        "ILGPU.Initialization.Initializer.Initialize(stream, intGeneralView, 2);",
        "stream.Initialize<int>(intView, 3);",
        "stream.Initialize<int, Stride1D.General>(intGeneralView, 4);",
        "stream.Sequence(longView, index => index, sequenceBatchLength: 2);",
        "stream.Sequence(longView, sequenceBatchLength: 2, sequencer: index => index, " +
            "sequenceLength: 8);",
        "Sequencer.Sequence(target: longView, stream: stream, sequencer: i => i);",
        "stream.Initialize(structView, new UserStruct { A = 1 });",
        "stream.Initialize(tupleView, (1, 2f));",
        "stream.Transform(intGeneralView, floatGeneralView, v => (float)v);",
        "stream\n            .Transform(intView, floatView, v => v * 2f);",
        "stream /* receiver */ . /* dot */ Transform( // open\n" +
            "    intView, floatView, v => v * 2f);",
        "Action a = () => stream.Initialize(intView, 1); a();",
        "var x = Math.Max(1, 2); stream.Reorder(intView, intView, (i, v) => i);",
        "stream.Reorder(intView, floatView, (i, v) => i, v => v + 0.5f);",
        "stream.FillUniform(floatView, (ref XorShift32 r) => r.NextFloat());",
    };

    /// <summary>
    /// Every call shape is redirected to its copy and analyzed without diagnostics;
    /// each call has its own tree, and the redirected tree keeps every line.
    /// </summary>
    [Theory]
    [MemberData(nameof(CallShapes))]
    public void CallShapes_AreRedirected(string call)
    {
        var build = BuildClean(call);
        var instantiation = build.Instantiation;
        Assert.Single(instantiation.Calls);
        Assert.Single(instantiation.AlgorithmTrees);
        var redirected = Assert.Single(instantiation.RedirectedTrees);
        var original = build.Original.SyntaxTrees.Single();
        var redirectedText = redirected.GetText();
        var originalText = original.GetText();
        Assert.Equal(originalText.Lines.Count, redirectedText.Lines.Count);
        Assert.Contains(
            $"global::ILGPU.",
            redirected.ToString(),
            StringComparison.Ordinal);
        Assert.NotEmpty(GetAlgorithmKernels(build));
    }

    /// <summary>
    /// The redirect replaces only the call prefix: every line keeps its text outside
    /// the prefix, and lines without calls are unchanged.
    /// </summary>
    [Fact]
    public void Redirect_KeepsLinesOutsideTheCallPrefix()
    {
        var build = BuildClean("""
                    // before
                    stream.Initialize(intView, 1); stream.Initialize(intView, 2);
                    stream
                        .Transform(intView, floatView, v => v * 2f);
                    // after
            """);
        var original = build.Original.SyntaxTrees.Single().GetText();
        var redirected = build.Instantiation.RedirectedTrees.Single().GetText();
        Assert.Equal(original.Lines.Count, redirected.Lines.Count);
        for (int i = 0; i < original.Lines.Count; ++i)
        {
            var before = original.Lines[i].ToString();
            var after = redirected.Lines[i].ToString();
            if (!before.Contains("stream", StringComparison.Ordinal) &&
                !before.Contains(".Transform(", StringComparison.Ordinal))
            {
                Assert.Equal(before, after);
            }
        }
        var redirectedSource = redirected.ToString();
        Assert.Contains(
            "(stream, intView, 1); global::ILGPU.Initialization.",
            redirectedSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "Transformer.Transform__0(stream, \n            intView",
            redirectedSource.Replace("\r\n", "\n", StringComparison.Ordinal),
            StringComparison.Ordinal);
        Assert.Equal(3, build.Instantiation.Calls.Count);
    }

    #endregion

    #region Per-call identity

    /// <summary>
    /// Two Transform calls with different lambdas give two trees and two kernels,
    /// each bound to exactly the lambda of its own call.
    /// </summary>
    [Fact]
    public void TwoCalls_HaveTheirOwnKernels()
    {
        var build = BuildClean("""
                    stream.Transform(intView, floatView, v => v * 2f);
                    stream.Transform(intView, floatView, v => v + 1f);
            """);
        var instantiation = build.Instantiation;
        Assert.Equal(2, instantiation.Calls.Count);
        Assert.Equal(2, instantiation.AlgorithmTrees.Count);
        var kernels = GetAlgorithmKernels(build);
        Assert.Equal(2, kernels.Count);
        Assert.Equal(2, kernels.Select(k => k.KernelName).Distinct().Count());
        var stubs = build.Analysis!.DelegateDispatchStubs;
        Assert.Equal(2, stubs.Count);
        foreach (var stub in stubs)
            Assert.Single(stub.Bindings);
        Assert.Equal(2, build.Analysis.DelegateRegistrations.Count);
    }

    /// <summary>
    /// Two identical calls are two call sites with their own trees and kernels.
    /// </summary>
    [Fact]
    public void IdenticalCalls_AreTwoCallSites()
    {
        var build = BuildClean("""
                    stream.Transform(intView, floatView, v => v * 2f);
                    stream.Transform(intView, floatView, v => v * 2f);
            """);
        Assert.Equal(2, build.Instantiation.AlgorithmTrees.Count);
        Assert.Equal(2, GetAlgorithmKernels(build).Count);
    }

    /// <summary>
    /// Launches in algorithm trees are inline kernels, also when the lambda would
    /// otherwise be a shared named kernel, so two equal Initialize calls never share
    /// a kernel.
    /// </summary>
    [Fact]
    public void EqualInitializeCalls_GetInlineKernels()
    {
        var build = BuildClean("""
                    stream.Initialize(intView, 0);
                    stream.Initialize(intView, 0);
            """);
        var kernels = GetAlgorithmKernels(build);
        Assert.Equal(2, kernels.Count);
        Assert.All(kernels, k => Assert.Null(k.KernelMethod));
        Assert.All(kernels, k => Assert.StartsWith(
            "InlineKernel_ILGPUAlgorithm_program_",
            k.KernelName,
            StringComparison.Ordinal));
        Assert.Equal(2, kernels.Select(k => k.KernelName).Distinct().Count());
    }

    /// <summary>
    /// The nested call of Sequence's public method to its internal launching method
    /// is part of the same call: it is copied into the same tree.
    /// </summary>
    [Fact]
    public void NestedCall_IsPartOfTheCall()
    {
        var build = BuildClean("stream.Sequence(longView, index => index);");
        var tree = build.Instantiation.AlgorithmTrees.Single().ToString();
        Assert.Contains("Sequence__0(", tree, StringComparison.Ordinal);
        Assert.Contains("SequenceInternal__1(", tree, StringComparison.Ordinal);
        Assert.DoesNotContain("ThrowNotCompiled", tree, StringComparison.Ordinal);
    }

    /// <summary>
    /// Call numbers, tree names and kernel names are stable across builds.
    /// </summary>
    [Fact]
    public void CallNumbers_AreStable()
    {
        const string Body = """
                    stream.Initialize(intView, 0);
                    stream.Transform(intView, floatView, v => v * 2f);
            """;
        var first = BuildClean(Body);
        var second = BuildClean(Body);
        Assert.Equal(
            first.Instantiation.AlgorithmTrees.Select(t => t.FilePath).Order(),
            second.Instantiation.AlgorithmTrees.Select(t => t.FilePath).Order());
        Assert.Equal(
            first.Instantiation.Calls.Select(c => (c.Index, c.DisplayName)),
            second.Instantiation.Calls.Select(c => (c.Index, c.DisplayName)));
        Assert.Equal(
            GetAlgorithmKernels(first).Select(k => k.KernelName).Order(),
            GetAlgorithmKernels(second).Select(k => k.KernelName).Order());
    }

    #endregion

    #region Diagnostics

    /// <summary>
    /// Asserts that the build reports exactly one error with the given id at the
    /// first occurrence of the given marker.
    /// </summary>
    private static void AssertError(
        AlgorithmBuild build,
        string source,
        string id,
        string marker,
        string message)
    {
        var errors = build.Diagnostics.Where(d => d.IsError).ToList();
        var error = Assert.Single(errors);
        Assert.Equal(id, error.Code);
        var (line, column) = DiagnosticLocationAssert.Find(source, marker);
        DiagnosticLocationAssert.At(error.Location, "source0.cs", line, column);
        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        DiagnosticLocationAssert.NoneInGeneratedTrees(
            build.Instantiation,
            build.Diagnostics.Select(d => d.Location));
    }

    [Fact]
    public void OpenTypeArguments_AreError1016()
    {
        const string Declarations = """
            internal static class Wrapper
            {
                internal static void Fill<T>(AcceleratorStream stream, ArrayView<T> view)
                    where T : unmanaged =>
                    stream.Initialize(view, default(T));
            }
            """;
        var source = Program("Wrapper.Fill(stream, intView);", Declarations);
        var build = AlgorithmTestSupport.Build([source]);
        AssertError(
            build,
            source,
            BuildDiagnosticCodes.OpenAlgorithmCall,
            "stream.Initialize(view, default(T))",
            "Call of ILGPU algorithm 'ILGPU.Initialization.Initializer.Initialize<T>' " +
                "has open type arguments (T).");
    }

    /// <summary>
    /// Uses of algorithms other than direct calls. (Dynamic arguments of an
    /// extension call are C# error CS1973, so the late-bound row uses the static
    /// form.)
    /// </summary>
    public static TheoryData<string, string, string> NotRewritableUses => new()
    {
        {
            "Action<AcceleratorStream, ArrayView<int>, int> a = Initializer.Initialize;",
            "Initialize;",
            "is used as a method group"
        },
        {
            "var a = new Action<AcceleratorStream, ArrayView<int>, int>(" +
                "Initializer.Initialize);",
            "Initialize);",
            "is used as a delegate creation"
        },
        {
            "System.Linq.Expressions.Expression<Action> e = () => " +
                "stream.Initialize(intView, 1);",
            "Initialize(intView, 1)",
            "is used as an expression tree"
        },
        {
            "AcceleratorStream? s = stream; s?.Initialize(intView, 1);",
            "Initialize(intView, 1)",
            "is used as a conditional access"
        },
        {
            "dynamic value = 1; Initializer.Initialize(stream, intView, value);",
            "Initialize(stream, intView, value)",
            "is used as a late-bound call with dynamic arguments"
        },
    };

    [Theory]
    [MemberData(nameof(NotRewritableUses))]
    public void NotRewritableUses_AreError1017(string body, string marker, string use)
    {
        var source = Program(body);
        var build = AlgorithmTestSupport.Build([source]);
        AssertError(
            build,
            source,
            BuildDiagnosticCodes.AlgorithmCallNotRewritable,
            marker,
            use);
    }

    [Fact]
    public void CallsInGeneratedCode_AreWarning1020()
    {
        var generated = """
            using ILGPU;
            using ILGPU.Runtime;
            using ILGPU.Initialization;

            internal static class Generated
            {
                internal static void Fill(
                    AcceleratorStream stream,
                    ArrayView<int> view) =>
                    stream.Initialize(view, 1);
            }
            """;
        var build = AlgorithmTestSupport.Build(
            [Program("Generated.Fill(stream, intView);")],
            generatedSources: [generated]);
        var warning = Assert.Single(build.Instantiation.Diagnostics);
        Assert.False(warning.IsError);
        Assert.Equal(BuildDiagnosticCodes.AlgorithmCallInGeneratedCode, warning.Code);
        Assert.Contains(
            "throws KernelNotCompiledException",
            warning.Message,
            StringComparison.Ordinal);
        Assert.Empty(build.Instantiation.Calls);
    }

    [Fact]
    public void InaccessibleTypeArguments_AreError1011()
    {
        const string Declarations = """
            internal static class Owner
            {
                private struct Hidden { public int Value; }

                internal static void Fill(AcceleratorStream stream) =>
                    stream.Initialize(default(ArrayView<Hidden>), new Hidden());
            }
            """;
        var source = Program("Owner.Fill(stream);", Declarations);
        var build = AlgorithmTestSupport.Build([source]);
        AssertError(
            build,
            source,
            BuildDiagnosticCodes.InaccessibleKernelType,
            "stream.Initialize(default(ArrayView<Hidden>)",
            "is called with the type 'Owner.Hidden'");
    }

    [Fact]
    public void OldLanguageVersions_AreError1018()
    {
        var source = Program("stream.Initialize(intView, 1);")
            .Replace(
                "ArrayView<(int, float)> tupleView,",
                string.Empty,
                StringComparison.Ordinal);
        var build = AlgorithmTestSupport.Build(
            [source],
            parseOptions: RoslynCompiler.ParseOptions.WithLanguageVersion(
                LanguageVersion.CSharp10));
        AssertError(
            build,
            source,
            BuildDiagnosticCodes.AlgorithmNotCompilable,
            "stream.Initialize(intView, 1)",
            "it requires C# 11 or later (LangVersion is 10.0)");
    }

    [Fact]
    public void OtherIlgpuVersions_AreWarning1021()
    {
        Assert.Null(AlgorithmInstantiator.CheckVersion(new(2, 0), new(2, 0)));
        var warning = AlgorithmInstantiator.CheckVersion(new(1, 5), new(2, 0));
        Assert.NotNull(warning);
        Assert.False(warning.IsError);
        Assert.Equal(BuildDiagnosticCodes.AlgorithmSourceVersion, warning.Code);
        Assert.Equal(
            "ILGPUC 2.0 compiles ILGPU algorithms from the sources of ILGPU 2.0, but " +
            "the project references ILGPU 1.5. Use matching ILGPU and ILGPUC packages.",
            warning.Message);
    }

    #endregion

    #region Locations

    /// <summary>
    /// A capturing lambda on the first line of a call is reported as ILGPU1107 at
    /// its original line and column with the public name of the algorithm, also when
    /// the receiver is on another line and when two calls share a line.
    /// </summary>
    [Theory]
    [InlineData("float scale = 2f;\n        " +
        "stream.Transform(intView, floatView, value => value * scale);")]
    [InlineData("float scale = 2f;\n        stream\n            " +
        ".Transform(intView, floatView, value => value * scale);")]
    [InlineData("float scale = 2f;\n        stream.Initialize(intView, 1); " +
        "stream.Transform(intView, floatView, value => value * scale);")]
    public void CapturingLambda_IsReportedAtTheOriginalLocation(string body)
    {
        var source = Program(body);
        var build = AlgorithmTestSupport.Build([source]);
        var error = Assert.Single(build.Diagnostics.Where(d => d.IsError));
        Assert.Equal(KernelDiagnostic.CapturingDelegateArgumentId, error.Code);
        var (line, column) = DiagnosticLocationAssert.Find(source, "scale)");
        DiagnosticLocationAssert.At(error.Location, "source0.cs", line, column);
        Assert.Contains(
            "'ILGPU.Initialization.Transformer.Transform<int, float>' " +
            "(call at source0.cs(",
            error.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ILGPUC_", error.Message, StringComparison.Ordinal);
        DiagnosticLocationAssert.NoneInGeneratedTrees(
            build.Instantiation,
            build.Diagnostics.Select(d => d.Location));
    }

    /// <summary>
    /// A lambda declared in a generic method is ILGPU1104 at the lambda, and a
    /// delegate variable is ILGPU1108 at the argument, both at their original lines
    /// and columns on the first line of the call.
    /// </summary>
    [Fact]
    public void GenericContextAndUntraceableDelegates_AreReportedAtTheOriginalLocation()
    {
        const string Declarations = """
            internal static class Generic
            {
                internal static void Run<T>(
                    AcceleratorStream stream,
                    ArrayView<int> a,
                    ArrayView<float> b)
                {
                    stream.Transform(a, b, value => value * 2f);
                }
            }
            """;
        var source = Program(
            "Generic.Run<int>(stream, intView, floatView);",
            Declarations);
        var build = AlgorithmTestSupport.Build([source]);
        var error = Assert.Single(build.Diagnostics.Where(d => d.IsError));
        Assert.Equal(KernelDiagnostic.GenericContextId, error.Code);
        var (line, column) = DiagnosticLocationAssert.Find(source, "value => value * 2f");
        DiagnosticLocationAssert.At(error.Location, "source0.cs", line, column);

        source = Program(
            "Func<int, float> f = v => v; stream.Transform(intView, floatView, f);");
        build = AlgorithmTestSupport.Build([source]);
        error = Assert.Single(build.Diagnostics.Where(d => d.IsError));
        Assert.Equal(KernelDiagnostic.UntraceableDelegateArgumentId, error.Code);
        (line, column) = DiagnosticLocationAssert.Find(source, "f);");
        DiagnosticLocationAssert.At(error.Location, "source0.cs", line, column);
        Assert.DoesNotContain("ILGPUC_", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Creates a location map of one change that replaces 5 characters at position 10
    /// with 20 characters, and one that replaces 3 characters at position 30 with 8.
    /// </summary>
    private static (AlgorithmLocationMap Map, SyntaxTree Redirected, SyntaxTree Original)
        CreateMap()
    {
        var original = CSharpSyntaxTree.ParseText(new string('a', 100), path: "x.cs");
        var redirected = CSharpSyntaxTree.ParseText(new string('b', 120), path: "x.cs");
        var map = new AlgorithmLocationMap();
        map.Add(
            redirected,
            original,
            [new(new TextSpan(30, 3), 8), new(new TextSpan(10, 5), 20)]);
        return (map, redirected, original);
    }

    [Theory]
    // Before, inside and after the first change
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(29, 10)]
    [InlineData(30, 15)]
    // Between the changes, inside and after the second change
    [InlineData(40, 25)]
    [InlineData(45, 30)]
    [InlineData(52, 30)]
    [InlineData(53, 33)]
    [InlineData(100, 80)]
    public void MapPosition_MapsAroundChanges(int position, int expected)
    {
        AlgorithmTextChange[] changes =
        [
            new(new TextSpan(10, 5), 20),
            new(new TextSpan(30, 3), 8),
        ];
        Assert.Equal(expected, AlgorithmLocationMap.MapPosition(changes, position));
    }

    [Fact]
    public void MapToOriginal_MapsSpansOfRedirectedTreesOnly()
    {
        var (map, redirected, original) = CreateMap();

        // A span that crosses the inserted prefix starts at the start of the call
        var mapped = map.MapToOriginal(
            Location.Create(redirected, TextSpan.FromBounds(20, 40)));
        Assert.Same(original, mapped.SourceTree);
        Assert.Equal(TextSpan.FromBounds(10, 25), mapped.SourceSpan);

        // Other trees are returned unchanged
        var other = CSharpSyntaxTree.ParseText("class C { }", path: "y.cs");
        var location = Location.Create(other, new TextSpan(1, 2));
        Assert.Same(location, map.MapToOriginal(location));
        Assert.Same(Location.None, map.MapToOriginal(Location.None));
    }

    [Fact]
    public void MapToOriginal_KeepsLineDirectives()
    {
        const string Body = """
            #line 100 "User.cs"
                    stream.Transform(intView, floatView, value => value * scale);
            #line default
            """;
        var source = Program("float scale = 2f;\n" + Body);
        var build = AlgorithmTestSupport.Build([source]);
        var error = Assert.Single(build.Diagnostics.Where(d => d.IsError));
        var (_, column) = DiagnosticLocationAssert.Find(source, "scale)");
        DiagnosticLocationAssert.At(error.Location, "User.cs", 100, column);
    }

    #endregion

    #region Monomorphizer

    /// <summary>
    /// A template whose generic method calls another generic method twice with the
    /// same type arguments and a non-generic private helper that uses a constant.
    /// </summary>
    private const string SyntheticTemplate = """
        using ILGPU.CodeGeneration;
        using ILGPU.Runtime;

        namespace ILGPU.Initialization;

        public static class Synthetic
        {
            private const int Offset = 3;

            [CompiledAtCallSite]
            public static int Run<T>(this AcceleratorStream stream, ArrayView<T> view)
                where T : unmanaged
            {
                int count = Count<T>(view) + Count<T>(view);
                return Helper(count);
            }

            internal static int Count<T>(ArrayView<T> view) where T : unmanaged =>
                (int)view.Length + Interop.SizeOf<T>();

            private static int Helper(int value) => value + Offset;
        }
        """;

    /// <summary>
    /// A nested call used twice within one call shares one copy, and reached
    /// non-generic members of the template class are copied (internal, with the same
    /// rewrite) into the class of the call.
    /// </summary>
    [Fact]
    public void Monomorphizer_SharesNestedCopiesAndCopiesReachedMembers()
    {
        var source = new AlgorithmTemplateSource(
            "Initialization",
            "Synthetic.cs",
            SyntheticTemplate);
        var template = AlgorithmTemplateSources.Parse(
            source,
            RoslynCompiler.ParseOptions)!;
        Assert.Equal(["Run"], template.MarkedMethods);
        var compilation = CSharpCompilation.Create(
            "Scratch",
            [template.Tree],
            RoslynCompiler.GetDefaultReferences(),
            RoslynCompiler.CreateOptions(OutputKind.DynamicallyLinkedLibrary));
        var monomorphizer = new AlgorithmMonomorphizer(
            compilation,
            new Dictionary<SyntaxTree, AlgorithmTemplate> { [template.Tree] = template },
            new Dictionary<string, AlgorithmTemplateSource>(),
            "ILGPUC_test_Call0");
        var run = compilation.GetTypeByMetadataName(
            "ILGPU.Initialization.ILGPUC_Template.Synthetic")!
            .GetMembers("Run").OfType<IMethodSymbol>().Single();
        monomorphizer.Enqueue(run, ["int"]);
        monomorphizer.Run();
        Assert.Empty(monomorphizer.Errors);
        Assert.Equal(
            ["Run__0", "Count__1"],
            monomorphizer.Items.Select(i => i.CopyName));
        var text = monomorphizer.GetSourceText(["test"]);
        Assert.Contains(
            "global::ILGPU.Initialization.ILGPUC_test_Call0.Synthetic.Count__1(view) + " +
                "global::ILGPU.Initialization.ILGPUC_test_Call0.Synthetic.Count__1(view)",
            text,
            StringComparison.Ordinal);
        Assert.Contains("internal const int Offset = 3;", text, StringComparison.Ordinal);
        Assert.Contains(
            "internal static int Helper(int value) => value + Offset;",
            text,
            StringComparison.Ordinal);
        Assert.Contains("Interop.SizeOf<int>()", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<T>", text, StringComparison.Ordinal);

        // The copies compile in a compilation of their own
        var copies = CSharpSyntaxTree.ParseText(text, RoslynCompiler.ParseOptions);
        var errors = CSharpCompilation.Create(
                "Copies",
                [copies],
                RoslynCompiler.GetDefaultReferences(),
                RoslynCompiler.CreateOptions(OutputKind.DynamicallyLinkedLibrary))
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString());
        Assert.Empty(errors);
    }

    #endregion

    #region Libraries and names

    /// <summary>
    /// A library that makes its internals visible to a friend assembly passes a
    /// lambda to an algorithm without ILGPU1111 (the copies are hidden), while its
    /// own public method that forwards a delegate still gets ILGPU1111 (an error of
    /// the analysis).
    /// </summary>
    [Fact]
    public void InternalsVisibleTo_HidesTheCopies()
    {
        const string Library = """
            using System;
            using ILGPU;
            using ILGPU.Runtime;
            using ILGPU.Initialization;

            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("App")]

            public static class LibraryCalls
            {
                public static void Fill(AcceleratorStream stream, ArrayView<int> view) =>
                    stream.Initialize(view, i => (int)i * 2);

                public static void Forward(
                    AcceleratorStream stream,
                    ArrayView<int> view,
                    Func<long, int> initializer) =>
                    stream.Initialize(view, initializer);

                internal static void Caller(
                    AcceleratorStream stream,
                    ArrayView<int> view) =>
                    Forward(stream, view, i => (int)i);
            }
            """;
        var build = AlgorithmTestSupport.Build([Library], "Lib", isLibrary: true);
        var diagnostic = Assert.Single(build.Diagnostics);
        Assert.Equal(KernelDiagnostic.VisibleLaunchingMethodId, diagnostic.Code);
        Assert.Contains(
            "'LibraryCalls.Forward'",
            diagnostic.Message,
            StringComparison.Ordinal);
        var (line, column) = DiagnosticLocationAssert.Find(Library, "Forward(\n");
        DiagnosticLocationAssert.At(diagnostic.Location, "source0.cs", line, column);
    }

    [Fact]
    public void Tags_AreUniquePerAssembly()
    {
        var first = AlgorithmInstantiator.GetTag("my-lib");
        var second = AlgorithmInstantiator.GetTag("my.lib");
        Assert.StartsWith("my_lib_", first, StringComparison.Ordinal);
        Assert.StartsWith("my_lib_", second, StringComparison.Ordinal);
        Assert.NotEqual(first, second);

        const string Body = "stream.Initialize(intView, 0);";
        var library = AlgorithmTestSupport.Build([Program(Body)], "my-lib");
        var app = AlgorithmTestSupport.Build([Program(Body)], "my.lib");
        Assert.Empty(library.Diagnostics);
        Assert.Empty(app.Diagnostics);
        var libraryKernels = GetAlgorithmKernels(library).Select(k => k.KernelName);
        var appKernels = GetAlgorithmKernels(app).Select(k => k.KernelName);
        Assert.Empty(libraryKernels.Intersect(appKernels));
        Assert.NotEqual(
            Path.GetFileName(library.Instantiation.AlgorithmTrees.Single().FilePath),
            Path.GetFileName(app.Instantiation.AlgorithmTrees.Single().FilePath));
        Assert.Contains(
            $"namespace ILGPU.Initialization.ILGPUC_{first}_Call0",
            library.Instantiation.AlgorithmTrees.Single().ToString(),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A consumer that declares types named like the types the copies use, in the
    /// global namespace and in its own namespace, with global usings and strict
    /// settings, does not change what the copies bind to.
    /// </summary>
    [Fact]
    public void HostileConsumer_DoesNotChangeTheCopies()
    {
        const string Hostile = """
            global using System.Linq;
            global using static System.Math;

            public class Grid { }
            public class Group { }
            public class AcceleratorStream { }
            public static class InitializationKernels { }
            public static class RadixSortKernels { }
            public static class ScanKernels { }
            public static class AlgorithmSupport
            {
                public static void ThrowNotCompiled(string algorithm) { }
            }
            public class Initializer { }

            namespace Consumer
            {
                public static class InitializationKernels { }
                public static class AlgorithmSupport { }
                public class Transformer { }

                internal static class Calls
                {
                    internal static void Run(
                        ILGPU.Runtime.AcceleratorStream stream,
                        ILGPU.ArrayView<int> ints,
                        ILGPU.ArrayView<float> floats,
                        ILGPU.ArrayView<long> longs)
                    {
                        ILGPU.Initialization.Initializer.Initialize(stream, ints, 1);
                        ILGPU.Initialization.Sequencer.Sequence(stream, longs, i => i);
                        ILGPU.Initialization.Transformer.Transform(
                            stream, ints, floats, v => v * 2f);
                    }
                }
            }
            """;
        var options = RoslynCompiler.CreateOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithOverflowChecks(true)
            .WithGeneralDiagnosticOption(ReportDiagnostic.Error)
            .WithNullableContextOptions(NullableContextOptions.Enable);
        var build = AlgorithmTestSupport.Build([Hostile], "Hostile", options: options);
        Assert.Empty(GetDiagnostics(build));
        Assert.Equal(3, build.Instantiation.Calls.Count);
        var errors = build.Instantiation.Compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.ToString());
        Assert.Empty(errors);
    }

    #endregion
}

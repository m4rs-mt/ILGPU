// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CrossAssemblyDispatchTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that a library summarizes the kernel launches of its public generic
/// methods, and that an application referencing it instantiates and registers the
/// kernels for the type arguments it uses.
/// </summary>
public sealed class CrossAssemblyDispatchTests
{
    private const string Library = """
        using ILGPU;
        using ILGPU.Runtime;

        namespace TestLib;

        public struct Pair<T> where T : unmanaged { public T A; public T B; }

        public static class Kernels
        {
            public static void Fill<T>(
                Index1D index,
                ArrayView1D<T, Stride1D.Dense> data)
                where T : unmanaged
            {
                data[index] = default;
            }
        }

        public static class Library
        {
            public static void Run<T>(AcceleratorStream stream) where T : unmanaged
            {
                Launch<T>(stream);
                Launch<Pair<T>>(stream);
            }

            public static void RunInt(AcceleratorStream stream) => Run<int>(stream);

            static void Launch<T>(AcceleratorStream stream) where T : unmanaged
            {
                using var buffer = stream.Allocate1D<T>(4);
                var view = buffer.View;
                stream.Launch((Index1D)4, i => Kernels.Fill(i, view));
            }
        }
        """;

    /// <summary>
    /// Analyzes the library, emits it with its generated code and returns the
    /// analysis and a reference to the emitted assembly.
    /// </summary>
    private static (AnalysisResult Analysis, MetadataReference Reference) BuildLibrary()
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [Library],
            "TestLib",
            OutputKind.DynamicallyLinkedLibrary);
        var analysis = CompilationRewriter.Analyze(
            compilation,
            new AnalysisOptions(AssemblyName: "TestLib"));
        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));

        var rewritten = new CompilationRewriter().Rewrite(compilation, analysis);
        using var stream = new MemoryStream();
        var emit = rewritten.Compilation.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return (analysis, MetadataReference.CreateFromImage(stream.ToArray()));
    }

    [Fact]
    public void Library_SummarizesPublicGenericLaunches()
    {
        var (analysis, _) = BuildLibrary();

        // The open launch is covered by the summary, so no ILGPU1001
        Assert.DoesNotContain(
            analysis.Diagnostics,
            d => d.Code == BuildDiagnosticCodes.OpenLaunchSite);

        // Run<T> is public; Launch<T> is not; RunInt has no type parameters
        var entry = Assert.Single(analysis.Summaries!);
        Assert.StartsWith(
            "M:TestLib.Library.Run``1",
            entry.Method,
            StringComparison.Ordinal);
        var stub = Assert.Single(analysis.DispatchStubs);
        Assert.Equal($"TestLib:{stub.Name}", stub.DispatchKey);
        Assert.Equal(
            ["!0", "TestLib|TestLib.Pair`1<!0>"],
            entry.Launches
                .Select(l => l.TypeArguments.Single())
                .Order(StringComparer.Ordinal));
        Assert.All(entry.Launches, l =>
        {
            Assert.Equal(stub.DispatchKey, l.DispatchKey);
            Assert.Equal(1, l.SkippedParameters);
        });

        // RunInt's instantiation is compiled into the library itself
        Assert.Equal(
            ["TestLib.Pair<int>", "int"],
            stub.Specializations
                .Select(s => GenericContext.GetKey(s.ConcreteTypeArgs!.Value))
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Application_InstantiatesAndRegistersLibraryKernels()
    {
        var (library, reference) = BuildLibrary();
        var stub = Assert.Single(library.DispatchStubs);

        var compilation = RoslynCompiler.CreateCompilation(
            ["""
            using ILGPU.Runtime;

            public struct Point { public float X; public float Y; }

            public static class App
            {
                public static void Main(AcceleratorStream stream) => Run<Point>(stream);

                static void Run<T>(AcceleratorStream stream) where T : unmanaged
                {
                    TestLib.Library.Run<float>(stream);
                    TestLib.Library.Run<T>(stream);
                }
            }
            """],
            "TestApp",
            OutputKind.DynamicallyLinkedLibrary,
            [reference]);
        var analysis = CompilationRewriter.Analyze(
            compilation,
            new AnalysisOptions(AssemblyName: "TestApp"));
        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));

        var registrations = analysis.DispatchRegistrations!;
        Assert.All(registrations, r => Assert.Equal(stub.DispatchKey, r.Key));
        Assert.Equal(
            ["Point", "TestLib.Pair<Point>", "TestLib.Pair<float>", "float"],
            registrations
                .Select(r => GenericContext.GetKey(r.Kernel.ConcreteTypeArgs!.Value))
                .Order(StringComparer.Ordinal));
        Assert.All(registrations, r => Assert.Contains(r.Kernel, analysis.UniqueKernels));

        // The registrations compile against the generated kernel classes
        var rewritten = new CompilationRewriter().Rewrite(compilation, analysis);
        var errors = rewritten.Compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    }

    /// <summary>
    /// Analyzes a library consisting of <paramref name="source"/> with summaries
    /// enabled, or an executable if <paramref name="isLibrary"/> is false.
    /// </summary>
    private static AnalysisResult AnalyzeLibrary(
        string source,
        bool isLibrary = true,
        GenericInstantiationLimits? limits = null)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [source],
            "TestLib",
            OutputKind.DynamicallyLinkedLibrary);
        return CompilationRewriter.Analyze(
            compilation,
            new AnalysisOptions(
                Limits: limits,
                AssemblyName: "TestLib",
                IsLibrary: isLibrary));
    }

    /// <summary>
    /// An inline lambda kernel in a public generic method has no definition
    /// that the builds of other assemblies can compile for their type arguments,
    /// so it is a build error (ILGPU1012) instead of a launch that throws in the
    /// application, even if the library instantiates it itself. Other
    /// assemblies do not call executables, which compile it for their own type
    /// arguments and summarize no launches.
    /// </summary>
    [Fact]
    public void Library_InlineKernelInPublicGenericMethod_IsError()
    {
        const string Source = """
            using ILGPU;
            using ILGPU.Runtime;

            namespace TestLib;

            public static class Library
            {
                public static void Fill<T>(AcceleratorStream stream, T value)
                    where T : unmanaged
                {
                    using var buffer = stream.Allocate1D<T>(4);
                    var view = buffer.View;
                    stream.Launch((Index1D)4, i => view[i] = value);
                }

                public static void FillInt(AcceleratorStream stream) =>
                    Fill(stream, 1);
            }
            """;
        var analysis = AnalyzeLibrary(Source);

        Assert.True(analysis.HasErrors);
        var error = Assert.Single(analysis.Diagnostics);
        Assert.True(error.IsError);
        Assert.Equal(BuildDiagnosticCodes.LocalKernelInPublicEntryPoint, error.Code);
        Assert.Equal(
            "source0.cs(13,35): error ILGPU1012: The kernel launched in " +
            "'TestLib.Library.Fill<T>(ILGPU.Runtime.AcceleratorStream, T)' is a " +
            "lambda expression or local function, which other assemblies cannot " +
            "compile for their own type arguments, but " +
            "'TestLib.Library.Fill<T>(ILGPU.Runtime.AcceleratorStream, T)' is " +
            "visible to them. Make the kernel a method, or make " +
            "'TestLib.Library.Fill<T>(ILGPU.Runtime.AcceleratorStream, T)' " +
            "internal.",
            error.ToString());

        var executable = AnalyzeLibrary(Source, isLibrary: false);
        Assert.Empty(executable.Diagnostics);
        Assert.Empty(executable.Summaries!);
        var stub = Assert.Single(executable.DispatchStubs);
        Assert.Null(stub.DispatchKey);
        var specialization = Assert.Single(stub.Specializations);
        Assert.Equal(
            "int",
            GenericContext.GetKey(specialization.ConcreteTypeArgs!.Value));
    }

    /// <summary>
    /// A local function kernel in a private method that a public generic method
    /// passes its type arguments to is reported at the local function, naming
    /// the public method.
    /// </summary>
    [Fact]
    public void Library_LocalFunctionKernelReachedFromPublicMethod_IsError()
    {
        var analysis = AnalyzeLibrary("""
            using ILGPU;
            using ILGPU.Runtime;

            namespace TestLib;

            public class Library
            {
                protected static void Run<T>(AcceleratorStream stream)
                    where T : unmanaged => Launch<T>(stream);

                static void Launch<T>(AcceleratorStream stream) where T : unmanaged
                {
                    using var buffer = stream.Allocate1D<T>(4);
                    var view = buffer.View;
                    static void Clear(Index1D i, ArrayView1D<T, Stride1D.Dense> v) =>
                        v[i] = default;
                    stream.Launch((Index1D)4, i => Clear(i, view));
                }
            }
            """);

        var error = Assert.Single(analysis.Diagnostics);
        Assert.True(error.IsError);
        Assert.Equal(BuildDiagnosticCodes.LocalKernelInPublicEntryPoint, error.Code);
        Assert.StartsWith("source0.cs(15,21): error ILGPU1012: ", error.ToString());
        Assert.Contains(
            "The kernel launched in 'TestLib.Library.Launch<T>(" +
            "ILGPU.Runtime.AcceleratorStream)', which 'TestLib.Library.Run<T>(" +
            "ILGPU.Runtime.AcceleratorStream)' passes its type arguments to, is a " +
            "lambda expression or local function",
            error.Message);
    }

    /// <summary>
    /// Methods that other assemblies cannot call keep inline lambda kernels:
    /// an internal generic method that nothing calls only produces warning
    /// ILGPU1001, and a private one called with closed type arguments produces
    /// nothing.
    /// </summary>
    [Fact]
    public void Library_InlineKernelInInternalGenericMethod_Builds()
    {
        var analysis = AnalyzeLibrary("""
            using ILGPU;
            using ILGPU.Runtime;

            namespace TestLib;

            public static class Library
            {
                internal static void Fill<T>(AcceleratorStream stream, T value)
                    where T : unmanaged
                {
                    using var buffer = stream.Allocate1D<T>(4);
                    var view = buffer.View;
                    stream.Launch((Index1D)4, i => view[i] = value);
                }
            }

            public static class Runner
            {
                public static void Run(AcceleratorStream stream) =>
                    Clear<float>(stream);

                static void Clear<T>(AcceleratorStream stream) where T : unmanaged
                {
                    using var buffer = stream.Allocate1D<T>(4);
                    var view = buffer.View;
                    stream.Launch((Index1D)4, i => view[i] = default);
                }
            }
            """);

        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));
        Assert.Empty(analysis.Summaries!);
        var warning = Assert.Single(analysis.Diagnostics);
        Assert.Equal(BuildDiagnosticCodes.OpenLaunchSite, warning.Code);
        Assert.Contains("TestLib.Library.Fill<T>", warning.Message);
    }

    /// <summary>
    /// Delegates passed by other assemblies cannot be traced, so summaries
    /// never cover delegate parameters: a public generic method forwarding a
    /// delegate to a launching method is a build error (ILGPU1111) in library
    /// builds as well, instead of a launch that throws in the application.
    /// </summary>
    [Fact]
    public void Library_PublicMethodForwardingDelegate_IsError()
    {
        var compilation = RoslynCompiler.CreateCompilation(
            ["""
            using System;
            using ILGPU;
            using ILGPU.Runtime;

            namespace TestLib;

            static class Host
            {
                internal static void UnaryOp(
                    AcceleratorStream stream, ArrayView<int> view, Func<int, int> op)
                {
                    stream.Launch(view.IntExtent, i => view[i] = op(view[i]));
                }
            }

            public static class Library
            {
                public static void Apply<T>(
                    AcceleratorStream stream, ArrayView<int> view, Func<int, int> op)
                    where T : unmanaged =>
                    Host.UnaryOp(stream, view, op);
            }
            """],
            "TestLib",
            OutputKind.DynamicallyLinkedLibrary);
        var analysis = CompilationRewriter.Analyze(
            compilation,
            new AnalysisOptions(AssemblyName: "TestLib"));

        Assert.True(analysis.HasErrors);
        var error = Assert.Single(
            analysis.Diagnostics,
            d => d.Code == KernelDiagnostic.VisibleLaunchingMethodId);
        Assert.True(error.IsError);
        Assert.Contains("'TestLib.Library.Apply' forwards", error.Message);
        Assert.Null(analysis.Summaries);
    }

    /// <summary>
    /// The keys of delegates passed to launching methods are prefixed with the
    /// name of the assembly being built, like the dispatch keys, so equally
    /// named launching methods of different assemblies cannot share keys.
    /// </summary>
    [Fact]
    public void DelegateKeys_UseAssemblyName()
    {
        var compilation = RoslynCompiler.CreateCompilation(
            ["""
            using System;
            using ILGPU;
            using ILGPU.Runtime;

            static class Host
            {
                internal static void UnaryOp(
                    AcceleratorStream stream, ArrayView<int> view, Func<int, int> op)
                {
                    stream.Launch(view.IntExtent, i => view[i] = op(view[i]));
                }

                static void Run(AcceleratorStream stream, ArrayView<int> view) =>
                    UnaryOp(stream, view, v => -v);
            }
            """],
            "ILGPUKernelCompilation",
            OutputKind.DynamicallyLinkedLibrary);
        var analysis = CompilationRewriter.Analyze(
            compilation,
            new AnalysisOptions(AssemblyName: "MyApp"));

        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));
        var registration = Assert.Single(analysis.DelegateRegistrations).Value;
        Assert.Equal(["MyApp:Host.UnaryOp.op#0"], registration.Keys);
    }

    /// <summary>
    /// Public generic methods that share a launching helper, or call each other,
    /// are summarized independently of each other even though their type
    /// parameters have the same name.
    /// </summary>
    [Fact]
    public void Library_SharedHelperAndPublicChain_SummarizesEveryEntry()
    {
        var analysis = AnalyzeLibrary("""
            using ILGPU;
            using ILGPU.Runtime;

            namespace TestLib;

            public static class Kernels
            {
                public static void Fill<T>(
                    Index1D index,
                    ArrayView1D<T, Stride1D.Dense> data)
                    where T : unmanaged
                {
                    data[index] = default;
                }
            }

            public static class Library
            {
                public static void Run1<T>(AcceleratorStream stream)
                    where T : unmanaged => Launch<T>(stream);

                public static void Run2<T>(AcceleratorStream stream)
                    where T : unmanaged => Launch<T>(stream);

                public static void Outer<T>(AcceleratorStream stream)
                    where T : unmanaged => Inner<T>(stream);

                public static void Inner<T>(AcceleratorStream stream)
                    where T : unmanaged => Launch<T>(stream);

                static void Launch<T>(AcceleratorStream stream) where T : unmanaged
                {
                    using var buffer = stream.Allocate1D<T>(4);
                    var view = buffer.View;
                    stream.Launch((Index1D)4, i => Kernels.Fill(i, view));
                }
            }
            """);

        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));
        Assert.Empty(analysis.Diagnostics);
        var summaries = analysis.Summaries!;
        Assert.Equal(
            ["Inner", "Outer", "Run1", "Run2"],
            summaries
                .Select(e => e.Method.Split('`')[0].Split('.')[^1])
                .Order(StringComparer.Ordinal));
        Assert.All(
            summaries,
            e => Assert.Equal(["!0"], e.Launches.Select(l => l.TypeArguments.Single())));
    }

    private const string ManyEntriesLibrary = """
        using ILGPU;
        using ILGPU.Runtime;

        namespace TestLib;

        public static class Kernels
        {
            public static void Fill<T>(
                Index1D index,
                ArrayView1D<T, Stride1D.Dense> data)
                where T : unmanaged
            {
                data[index] = default;
            }
        }

        public static class Library
        {
            public static void Run1<T>(AcceleratorStream stream)
                where T : unmanaged => Launch<T>(stream);

            public static void Run2<T>(AcceleratorStream stream)
                where T : unmanaged => Launch<T>(stream);

            public static void Run3<T>(AcceleratorStream stream)
                where T : unmanaged => Launch<T>(stream);

            public static void Run4<T>(AcceleratorStream stream)
                where T : unmanaged => Launch<T>(stream);

            static void Launch<T>(AcceleratorStream stream) where T : unmanaged
            {
                using var buffer = stream.Allocate1D<T>(4);
                var view = buffer.View;
                stream.Launch((Index1D)4, i => Kernels.Fill(i, view));
            }
        }
        """;

    /// <summary>
    /// The instantiation limits are charged over all summarized entries, even
    /// though every entry is walked from the state of the closed instantiations:
    /// many public entries cannot walk a multiple of the documented limits
    /// without a warning.
    /// </summary>
    [Fact]
    public void Library_SummaryPassesShareTheTotalInstantiationLimit()
    {
        // Every entry walks at least two instantiations (itself and Launch), so a
        // limit per entry would not be reached by any of the four entries
        var analysis = AnalyzeLibrary(
            ManyEntriesLibrary,
            limits: new GenericInstantiationLimits(MaxInstantiations: 5));

        var warning = Assert.Single(analysis.Diagnostics);
        Assert.False(warning.IsError);
        Assert.Equal(BuildDiagnosticCodes.TotalInstantiationsExceeded, warning.Code);

        // The default limits are not reached
        var unlimited = AnalyzeLibrary(ManyEntriesLibrary);
        Assert.Empty(unlimited.Diagnostics);
        Assert.Equal(4, unlimited.Summaries!.Count);
    }

    /// <summary>
    /// The limit per definition is charged over all summarized entries as well.
    /// </summary>
    [Fact]
    public void Library_SummaryPassesShareTheInstantiationLimitPerDefinition()
    {
        // Launch<T> is instantiated once per entry
        var analysis = AnalyzeLibrary(
            ManyEntriesLibrary,
            limits: new GenericInstantiationLimits(MaxInstantiationsPerDefinition: 2));

        var warning = Assert.Single(analysis.Diagnostics);
        Assert.False(warning.IsError);
        Assert.Equal(
            BuildDiagnosticCodes.DefinitionInstantiationsExceeded,
            warning.Code);
    }

    /// <summary>
    /// Kernels whose type arguments do not occur in their parameters, such as
    /// operation types, are registered per type arguments, so instantiations that
    /// share a launcher type do not replace each other.
    /// </summary>
    [Fact]
    public void Application_RegistersKernelsPerTypeArguments()
    {
        var library = RoslynCompiler.CreateCompilation(
            ["""
            using ILGPU;
            using ILGPU.Runtime;

            namespace TestLib;

            public interface IOp { static abstract float Apply(float value); }

            public static class Kernels
            {
                public static void Map<TOp>(Index1D index, ArrayView<float> data)
                    where TOp : struct, IOp
                {
                    data[index] = TOp.Apply(data[index]);
                }
            }

            public static class Library
            {
                public static void Run<TOp>(
                    AcceleratorStream stream,
                    ArrayView<float> view)
                    where TOp : struct, IOp
                {
                    stream.Launch(view.IntExtent, i => Kernels.Map<TOp>(i, view));
                }
            }
            """],
            "TestLib",
            OutputKind.DynamicallyLinkedLibrary);
        var libraryAnalysis = CompilationRewriter.Analyze(
            library,
            new AnalysisOptions(AssemblyName: "TestLib"));
        Assert.False(
            libraryAnalysis.HasErrors,
            string.Join("\n", libraryAnalysis.Diagnostics));
        var libraryRewritten = new CompilationRewriter().Rewrite(
            library,
            libraryAnalysis);
        using var stream = new MemoryStream();
        Assert.True(libraryRewritten.Compilation.Emit(stream).Success);
        var reference = MetadataReference.CreateFromImage(stream.ToArray());

        var compilation = RoslynCompiler.CreateCompilation(
            ["""
            using ILGPU;
            using ILGPU.Runtime;

            public struct Add : TestLib.IOp
            {
                public static float Apply(float value) => value + 1;
            }

            public struct Mul : TestLib.IOp
            {
                public static float Apply(float value) => value * 2;
            }

            public static class App
            {
                public static void Main(AcceleratorStream stream, ArrayView<float> view)
                {
                    TestLib.Library.Run<Add>(stream, view);
                    TestLib.Library.Run<Mul>(stream, view);
                }
            }
            """],
            "TestApp",
            OutputKind.DynamicallyLinkedLibrary,
            [reference]);
        var analysis = CompilationRewriter.Analyze(
            compilation,
            new AnalysisOptions(AssemblyName: "TestApp"));
        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));

        // Both instantiations have the same launcher type, which does not mention
        // the operation type
        var registrations = analysis.DispatchRegistrations!;
        Assert.Equal(
            ["Add", "Mul"],
            registrations
                .Select(r => GenericContext.GetKey(r.Kernel.ConcreteTypeArgs!.Value))
                .Order(StringComparer.Ordinal));

        var source = DispatchRegistryGenerator.GenerateRegistrations(registrations);
        Assert.Contains("new global::System.Type[] { typeof(Add) }", source);
        Assert.Contains("new global::System.Type[] { typeof(Mul) }", source);

        var rewritten = new CompilationRewriter().Rewrite(compilation, analysis);
        var errors = rewritten.Compilation.GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        // The library's dispatch code looks launchers up by its type arguments
        var libraryStub = Assert.Single(libraryAnalysis.DispatchStubs);
        var stubSource = DispatchStubGenerator.GenerateDispatchStub(libraryStub);
        Assert.Contains("new global::System.Type[] { typeof(TOp) }", stubSource);
    }

    /// <summary>
    /// Creates the source of a library whose public generic method launches a
    /// kernel with <paramref name="count"/> parameters, not counting the index.
    /// </summary>
    private static string CreateManyParametersLibrary(int count)
    {
        var parameters = string.Concat(
            Enumerable.Range(1, count - 1).Select(i => $", int p{i}"));
        var arguments = string.Concat(
            Enumerable.Range(1, count - 1).Select(i => $", {i}"));
        return $$"""
            using ILGPU;
            using ILGPU.Runtime;

            namespace TestLib;

            public static class Kernels
            {
                public static void Many<T>(
                    Index1D index,
                    ArrayView1D<T, Stride1D.Dense> data{{parameters}})
                    where T : unmanaged
                {
                    data[index] = default;
                }
            }

            public static class Library
            {
                public static void Run<T>(AcceleratorStream stream)
                    where T : unmanaged
                {
                    using var buffer = stream.Allocate1D<T>(4);
                    var view = buffer.View;
                    stream.Launch(
                        (Index1D)4,
                        i => Kernels.Many(i, view{{arguments}}));
                }
            }
            """;
    }

    /// <summary>
    /// A kernel launched from a public generic method needs a launcher that other
    /// assemblies register, which is an Action delegate with at most 16 type
    /// arguments. A kernel with more parameters than fit is error ILGPU1013
    /// instead of a launch that throws in the application.
    /// </summary>
    [Fact]
    public void Library_TooManyKernelParameters_IsError()
    {
        // The stream, the configuration and the extent leave 13 parameters
        var fits = AnalyzeLibrary(CreateManyParametersLibrary(13));
        Assert.False(fits.HasErrors, string.Join("\n", fits.Diagnostics));
        Assert.Single(fits.Summaries!);

        var analysis = AnalyzeLibrary(CreateManyParametersLibrary(14));
        Assert.True(analysis.HasErrors);
        var error = Assert.Single(analysis.Diagnostics);
        Assert.True(error.IsError);
        Assert.Equal(BuildDiagnosticCodes.LauncherArityExceeded, error.Code);
        Assert.StartsWith("source0.cs(", error.ToString(), StringComparison.Ordinal);
        Assert.Contains("'TestLib.Library.Run<T>(", error.Message);
        Assert.Contains("has 14 parameters", error.Message);
    }

    /// <summary>
    /// Compiles a stale library: the public method of <see cref="Library"/> with a
    /// summary attribute that is not the one the ILGPU build writes.
    /// </summary>
    private static MetadataReference BuildLibraryWithSummary(string summary)
    {
        var literal = SymbolDisplay.FormatLiteral(summary, quote: true);
        var compilation = RoslynCompiler.CreateCompilation(
            [Library, $"[assembly: ILGPU.Runtime.KernelDispatchSummary({literal})]"],
            "TestLib",
            OutputKind.DynamicallyLinkedLibrary);
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    /// <summary>
    /// Analyzes an application that calls <c>TestLib.Library.Run&lt;float&gt;</c>.
    /// </summary>
    private static AnalysisResult AnalyzeApplication(MetadataReference reference)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            ["""
            using ILGPU.Runtime;

            public static class App
            {
                public static void Main(AcceleratorStream stream) =>
                    TestLib.Library.Run<float>(stream);
            }
            """],
            "TestApp",
            OutputKind.DynamicallyLinkedLibrary,
            [reference]);
        return CompilationRewriter.Analyze(
            compilation,
            new AnalysisOptions(AssemblyName: "TestApp"));
    }

    /// <summary>
    /// A summary is versioned, and its launch variants are written as names.
    /// </summary>
    [Fact]
    public void Summary_IsVersionedAndWritesVariantsAsNames()
    {
        var (analysis, _) = BuildLibrary();
        var json = KernelDispatchSummary.Serialize(analysis.Summaries!);

        Assert.Contains("\"version\":1", json);
        Assert.Contains("\"variant\":\"Auto1D\"", json);
    }

    /// <summary>
    /// A summary that cannot be read is warning ILGPU1015, not a silently
    /// ignored attribute: malformed text, an unknown format version, or an
    /// unknown launch variant.
    /// </summary>
    [Theory]
    [InlineData("{ not json")]
    [InlineData("{\"version\":99,\"entries\":[]}")]
    [InlineData(
        "{\"version\":1,\"entries\":[{\"method\":\"M:TestLib.Library.Run``1(" +
        "ILGPU.Runtime.AcceleratorStream)\",\"launches\":[{\"dispatchKey\":\"k\"," +
        "\"kernel\":\"M:X\",\"variant\":\"NoSuchVariant\",\"skippedParameters\":1," +
        "\"typeArguments\":[\"!0\"]}]}]}")]
    public void Application_UnreadableSummary_IsWarning(string summary)
    {
        var analysis = AnalyzeApplication(BuildLibraryWithSummary(summary));

        var warning = Assert.Single(analysis.Diagnostics);
        Assert.False(warning.IsError);
        Assert.Equal(BuildDiagnosticCodes.UnreadableDispatchSummary, warning.Code);
        Assert.Contains("'TestLib'", warning.Message);
        Assert.Empty(analysis.DispatchRegistrations ?? []);
    }

    /// <summary>
    /// A summarized launch of a kernel that the application cannot resolve is
    /// warning ILGPU1014 at the call, not a silently dropped launch.
    /// </summary>
    [Fact]
    public void Application_UnresolvableSummarizedKernel_IsWarning()
    {
        var (library, _) = BuildLibrary();
        var entry = Assert.Single(library.Summaries!);
        var stale = entry with
        {
            Launches =
            [
                .. entry.Launches.Select(l => l with { Kernel = "M:TestLib.Gone``1" }),
            ],
        };
        var analysis = AnalyzeApplication(
            BuildLibraryWithSummary(KernelDispatchSummary.Serialize([stale])));

        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));
        var warning = Assert.Single(analysis.Diagnostics);
        Assert.Equal(BuildDiagnosticCodes.ExternalLaunchNotInstantiated, warning.Code);
        Assert.Contains("'M:TestLib.Gone``1' cannot be found", warning.Message);
        Assert.StartsWith(
            "source0.cs(6,",
            warning.ToString(),
            StringComparison.Ordinal);
        Assert.Empty(analysis.DispatchRegistrations ?? []);
    }

    /// <summary>
    /// A summarized launch whose type argument names a type that the application
    /// cannot find is warning ILGPU1014 as well.
    /// </summary>
    [Fact]
    public void Application_UnresolvableSummarizedTypeArgument_IsWarning()
    {
        var (library, _) = BuildLibrary();
        var entry = Assert.Single(library.Summaries!);
        var stale = entry with
        {
            Launches =
            [
                .. entry.Launches.Select(l => l with
                {
                    TypeArguments = ["TestLib|TestLib.Missing"],
                }),
            ],
        };
        var analysis = AnalyzeApplication(
            BuildLibraryWithSummary(KernelDispatchSummary.Serialize([stale])));

        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));
        Assert.All(analysis.Diagnostics, warning =>
        {
            Assert.Equal(
                BuildDiagnosticCodes.ExternalLaunchNotInstantiated,
                warning.Code);
            Assert.Contains(
                "a type of its type arguments cannot be found",
                warning.Message);
        });
        Assert.NotEmpty(analysis.Diagnostics);
        Assert.Empty(analysis.DispatchRegistrations ?? []);
    }

    /// <summary>
    /// A summarized launch of a kernel with more parameters than the launchers of
    /// other assemblies can have is warning ILGPU1014 too.
    /// </summary>
    [Fact]
    public void Application_SummarizedKernelWithTooManyParameters_IsWarning()
    {
        var (library, _) = BuildLibrary();
        var entry = Assert.Single(library.Summaries!);
        var stale = entry with
        {
            Launches =
            [
                // A negative number of skipped parameters makes the kernel look as
                // if it took more parameters than any launcher can pass
                .. entry.Launches.Select(l => l with { SkippedParameters = -100 }),
            ],
        };
        var analysis = AnalyzeApplication(
            BuildLibraryWithSummary(KernelDispatchSummary.Serialize([stale])));

        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));
        Assert.NotEmpty(analysis.Diagnostics);
        Assert.All(analysis.Diagnostics, warning =>
        {
            Assert.Equal(
                BuildDiagnosticCodes.ExternalLaunchNotInstantiated,
                warning.Code);
            Assert.Contains(
                "has more parameters than launchers of other assemblies can have",
                warning.Message);
        });
        Assert.Empty(analysis.DispatchRegistrations ?? []);
    }

    /// <summary>
    /// A second library calls the public generic method of the first one: its
    /// summary passes the launches on, and the application that calls the second
    /// library gets the kernels of the first compiled and registered.
    /// </summary>
    [Fact]
    public void Application_InstantiatesKernelsThroughAChainOfLibraries()
    {
        var (first, firstReference) = BuildLibrary();
        var stub = Assert.Single(first.DispatchStubs);

        var secondCompilation = RoslynCompiler.CreateCompilation(
            ["""
            using ILGPU.Runtime;

            namespace SecondLib;

            public static class Wrapper
            {
                public static void RunTwice<T>(AcceleratorStream stream)
                    where T : unmanaged
                {
                    TestLib.Library.Run<T>(stream);
                    TestLib.Library.Run<T>(stream);
                }
            }
            """],
            "SecondLib",
            OutputKind.DynamicallyLinkedLibrary,
            [firstReference]);
        var second = CompilationRewriter.Analyze(
            secondCompilation,
            new AnalysisOptions(AssemblyName: "SecondLib", IsLibrary: true));
        Assert.False(second.HasErrors, string.Join("\n", second.Diagnostics));

        // The launches of the first library are passed on to the callers
        var entry = Assert.Single(second.Summaries!);
        Assert.StartsWith(
            "M:SecondLib.Wrapper.RunTwice``1",
            entry.Method,
            StringComparison.Ordinal);
        Assert.All(entry.Launches, l => Assert.Equal(stub.DispatchKey, l.DispatchKey));
        Assert.NotEmpty(entry.Launches);

        var rewrittenSecond = new CompilationRewriter().Rewrite(
            secondCompilation,
            second);
        using var stream = new MemoryStream();
        var emit = rewrittenSecond.Compilation.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var secondReference = MetadataReference.CreateFromImage(stream.ToArray());

        var application = RoslynCompiler.CreateCompilation(
            ["""
            using ILGPU.Runtime;

            public struct Point { public float X; public float Y; }

            public static class App
            {
                public static void Main(AcceleratorStream stream) =>
                    SecondLib.Wrapper.RunTwice<Point>(stream);
            }
            """],
            "TestApp",
            OutputKind.DynamicallyLinkedLibrary,
            [firstReference, secondReference]);
        var analysis = CompilationRewriter.Analyze(
            application,
            new AnalysisOptions(AssemblyName: "TestApp"));
        Assert.False(analysis.HasErrors, string.Join("\n", analysis.Diagnostics));

        Assert.Equal(
            ["Point", "TestLib.Pair<Point>"],
            analysis.DispatchRegistrations!
                .Select(r => GenericContext.GetKey(r.Kernel.ConcreteTypeArgs!.Value))
                .Order(StringComparer.Ordinal));
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StructParameterLauncherTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;
using RoslynLocation = Microsoft.CodeAnalysis.Location;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the launchers of every backend that marshal struct parameters
/// field by field pair every field of the kernel structure with the user field
/// it holds. The runtime orders the fields of tuples by size, such as the long of
/// the tuple (int, long), which comes first, while the user fields are listed in
/// declaration order, and the padding fields of tuples have no user field.
/// </summary>
public sealed class StructParameterLauncherTests
{
    /// <summary>
    /// The structures of the kernels whose launchers cannot pair the fields of
    /// their parameters. Their declarations are compiled with Roslyn, too, to
    /// extract their accessors as the Roslyn frontend does.
    /// </summary>
    private const string UnpairedStructures = """
        using System;
        using System.Collections.Generic;
        using System.Runtime.CompilerServices;
        using ILGPU;

        public struct Int128Holder { public int A; public Int128 V; }

        public struct Int128ViewHolder { public ArrayView<int> W; public Int128 V; }

        [InlineArray(4)]
        public struct IntBuffer4 { private int _element0; }

        public struct InlineArrayViewHolder
        {
            public ArrayView<int> W;
            public IntBuffer4 Values;
        }

        public struct PlainKvp { public int A; public KeyValuePair<int, long> P; }

        public struct KvpViewHolder
        {
            public ArrayView<long> V;
            public KeyValuePair<int, int> P;
            public int C;
        }

        public struct PrivateViewHolder
        {
            public ArrayView<int> V;
            private int hidden;
            public int Shown;
            public readonly int Hidden => hidden;
        }

        public struct PrimaryViewHolder(ArrayView<int> v, int a)
        {
            public readonly void Store(Index1D i) => v[i] = a;
        }
        """;

    // The fields of these structures are only read by kernels.
#pragma warning disable CS0649, CS0169, IDE0051
    private struct Int128Holder { public int A; public Int128 V; }

    private struct Int128ViewHolder { public ArrayView<int> W; public Int128 V; }

    [InlineArray(4)]
    private struct IntBuffer4 { private int _element0; }

    private struct InlineArrayViewHolder
    {
        public ArrayView<int> W;
        public IntBuffer4 Values;
    }

    private struct PlainKvp { public int A; public KeyValuePair<int, long> P; }

    private struct KvpViewHolder
    {
        public ArrayView<long> V;
        public KeyValuePair<int, int> P;
        public int C;
    }

    private struct PrivateViewHolder
    {
        public ArrayView<int> V;
        private int hidden;
        public int Shown;
        public readonly int Hidden => hidden;
    }

    private struct PrimaryViewHolder(ArrayView<int> v, int a)
    {
        public readonly void Store(Index1D i) => v[i] = a;
    }
#pragma warning restore CS0649, CS0169, IDE0051

    /// <summary>
    /// Kernels whose launchers cannot pair the fields of their parameters,
    /// declared outside the <c>ILGPUC.Tests.Kernels</c> namespace so that
    /// <see cref="KernelRegistry"/> does not discover them.
    /// </summary>
    private static class UnpairedKernels
    {
        public static void Int128Kernel(
            Index1D index,
            Int128Holder holder,
            ArrayView<Int128> output) =>
            output[index + holder.A] = holder.V;

        public static void Int128ViewKernel(
            Index1D index,
            Int128ViewHolder holder) =>
            holder.W[index] = index;

        public static void InlineArrayViewKernel(
            Index1D index,
            InlineArrayViewHolder holder) =>
            holder.W[index] = holder.Values[1];

        public static void PlainKvpKernel(
            Index1D index,
            PlainKvp holder,
            ArrayView<long> output) =>
            output[index] = holder.A + holder.P.Key + holder.P.Value;

        public static void KvpViewKernel(Index1D index, KvpViewHolder holder) =>
            holder.V[index] = holder.P.Key + holder.P.Value + holder.C;

        public static void PrivateViewKernel(
            Index1D index,
            PrivateViewHolder holder) =>
            holder.V[index] = holder.Shown + holder.Hidden;

        public static void PrimaryViewKernel(
            Index1D index,
            PrimaryViewHolder holder) =>
            holder.Store(index);
    }

    /// <summary>
    /// The launch site of the kernels whose launchers cannot pair the fields of
    /// their parameters.
    /// </summary>
    private static readonly RoslynLocation LaunchSite = RoslynLocation.Create(
        "/src/Launch.cs",
        default,
        new LinePositionSpan(new LinePosition(4, 8), new LinePosition(4, 20)));

    /// <summary>
    /// The accessors of the user fields of the kernel parameters in declaration
    /// order, as the Roslyn frontend extracts them.
    /// </summary>
    private static readonly string[]?[] FieldAccessors =
    [
        ["Item1", "Item2"],
        [
            "A", "P.Item1", "P.Item2", "V",
            "T.Item1", "T.Item2", "T.Item3", "T.Item4", "B",
        ],
    ];

    /// <summary>
    /// The user fields of the structure parameter in the order of the fields of
    /// its kernel structure.
    /// </summary>
    private static readonly string[] HolderFieldOrder =
    [
        "A", "P.Item1", "P.Item2", "V",
        "T.Item3", "T.Item2", "T.Item1", "T.Item4", "B",
    ];

    /// <summary>
    /// The pattern of the expressions that marshal the long of the tuple of the
    /// structure parameter into a long field or argument (if the backend names
    /// the type).
    /// </summary>
    private static readonly Dictionary<BackendType, string?> LongFieldPatterns = new()
    {
        [BackendType.CPU] =
            @"\.Field4 = unchecked\(\(long\)param_holder\.T\.Item3\)",
        [BackendType.Cuda] =
            @"Unsafe\.As<long, byte>\(ref args\.param_holder\.Field4\), " +
            @"param_holder\.T\.Item3\)",
        [BackendType.ROCm] =
            @"Unsafe\.As<long, byte>\(ref args\.param_holder\.Field4\), " +
            @"param_holder\.T\.Item3\)",
        [BackendType.Metal] =
            @"SetBytes\(encoder, param_holder\.T\.Item3, sizeof\(long\)",
        [BackendType.OpenCL] = null,
    };

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void ReorderedAndPaddedFields_PairWithTheirUserFields(BackendType backend)
    {
        var kernel = typeof(ValueTupleKernels)
            .GetMethod(nameof(ValueTupleKernels.TupleParameterKernel))!;
        using var helper = new CompilationHelper();
        var (_, wrapper) = helper.GenerateLauncher(
            kernel,
            backend,
            launchParamFieldAccessors: FieldAccessors);

        // Padding fields have no user field, and their kernel fields or
        // arguments keep or get default values
        Assert.DoesNotMatch(@"(?<![\w.])param_holder\.Field\d", wrapper);

        var order = new List<string>();
        foreach (Match match in Regex.Matches(
            wrapper,
            @"(?<![\w.])param_holder\.([\w.]+)"))
        {
            var accessor = match.Groups[1].Value;
            if (accessor.StartsWith("V.", StringComparison.Ordinal))
                accessor = "V";
            if (!order.Contains(accessor))
                order.Add(accessor);
        }
        Assert.Equal(HolderFieldOrder, order);
        if (LongFieldPatterns[backend] is string pattern)
            Assert.Matches(pattern, wrapper);

        // The CPU launcher marshals the tuple parameter field by field, too,
        // while the other launchers pass its bytes
        if (backend == BackendType.CPU)
        {
            Assert.Matches(
                @"\.Field0 = unchecked\(\(long\)param_pair\.Item2\)",
                wrapper);
        }
    }

    /// <summary>
    /// The Metal and OpenCL launchers pass the fields of structure parameters
    /// holding views as arguments of their own, but not their padding fields,
    /// which hold no values and occupied argument slots, of which Metal has 31
    /// buffers. The kernel takes the tuple parameter, the nine user fields of the
    /// structure, the further parts of its view and the launch values, which are
    /// exactly the arguments the launcher sets.
    /// </summary>
    [Theory]
    [InlineData(
        BackendType.Metal,
        @"MetalAPI\.Set(?:Bytes|Buffer)\(encoder, .*, (\d+)\);",
        12)]
    [InlineData(
        BackendType.OpenCL,
        @"SetKernelArgument\(clKernel\.KernelPtr, (\d+), ",
        16)]
    public void PaddingFields_AreNoArguments(
        BackendType backend,
        string argumentPattern,
        int numArguments)
    {
        var kernel = typeof(ValueTupleKernels)
            .GetMethod(nameof(ValueTupleKernels.TupleParameterKernel))!;
        using var helper = new CompilationHelper();
        var (compiled, wrapper) = helper.GenerateLauncher(
            kernel,
            backend,
            launchParamFieldAccessors: FieldAccessors);

        int kernelArguments = backend == BackendType.Metal
            ? Regex.Matches(compiled.SourceCode, @"\[\[buffer\(\d+\)\]\]").Count
            : Regex.Match(compiled.SourceCode, @"__kernel void \w+\(([^)]*)\)")
                .Groups[1].Value.Split(',').Length;
        Assert.Equal(numArguments, kernelArguments);

        var indices = Regex.Matches(wrapper, argumentPattern)
            .Select(match => int.Parse(match.Groups[1].Value))
            .Distinct()
            .Order();
        Assert.Equal(Enumerable.Range(0, numArguments), indices);
    }

    /// <summary>
    /// Launchers that pass a structure parameter field by field cannot reach
    /// the halves of Int128 values, the elements of inline arrays, private fields
    /// such as those of KeyValuePair, and the parameters of primary constructors,
    /// which have no accessors, and report ILGPU1200 naming the parameter and its
    /// type instead of pairing the remaining user fields with the wrong kernel
    /// fields or emitting launchers that do not compile. The CPU launcher passes
    /// all structures field by field, the other launchers only the structures
    /// holding views, and pass the bytes of the others.
    /// </summary>
    [Theory]
    [InlineData(nameof(UnpairedKernels.Int128Kernel), "Int128Holder", true)]
    [InlineData(nameof(UnpairedKernels.Int128ViewKernel), "Int128ViewHolder", false)]
    [InlineData(
        nameof(UnpairedKernels.InlineArrayViewKernel),
        "InlineArrayViewHolder",
        false)]
    [InlineData(nameof(UnpairedKernels.PlainKvpKernel), "PlainKvp", true)]
    [InlineData(nameof(UnpairedKernels.KvpViewKernel), "KvpViewHolder", false)]
    [InlineData(nameof(UnpairedKernels.PrivateViewKernel), "PrivateViewHolder", false)]
    [InlineData(nameof(UnpairedKernels.PrimaryViewKernel), "PrimaryViewHolder", false)]
    public void UnpairedFields_AreRejected(
        string kernelName,
        string typeName,
        bool onlyCPU)
    {
        var kernel = typeof(UnpairedKernels).GetMethod(kernelName)!;
        var accessors = new string[]?[kernel.GetParameters().Length - 1];
        accessors[0] = ExtractAccessors(typeName);
        foreach (var backend in new[]
        {
            BackendType.CPU,
            BackendType.Cuda,
            BackendType.ROCm,
            BackendType.OpenCL,
            BackendType.Metal,
        })
        {
            using var helper = new CompilationHelper();
            if (onlyCPU && backend != BackendType.CPU)
            {
                helper.GenerateLauncher(
                    kernel,
                    backend,
                    launchParamFieldAccessors: accessors);
                continue;
            }

            var exception = Assert.ThrowsAny<Exception>(() =>
                helper.GenerateLauncher(
                    kernel,
                    backend,
                    launchParamFieldAccessors: accessors));
            Assert.True(KernelCompilationErrors.TryCreateDiagnostic(
                exception,
                LaunchSite,
                out var diagnostic));
            Assert.Equal("ILGPU1200", diagnostic!.Id);
            Assert.Contains("kernel parameter 'holder'", diagnostic.Message);
            Assert.Contains(typeName, diagnostic.Message);
        }
    }

    /// <summary>
    /// Structure parameters whose fields the launcher cannot pair are rejected
    /// before the kernel is compiled to a binary, which takes seconds with the
    /// compilers of CUDA and ROCm, and not only once the launcher is generated
    /// after this compilation.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public async Task UnpairedFields_AreRejectedBeforeNativeCompilation(
        BackendType backend)
    {
        var kernel = typeof(UnpairedKernels)
            .GetMethod(nameof(UnpairedKernels.KvpViewKernel))!;
        var accessors = new string[]?[kernel.GetParameters().Length - 1];
        accessors[0] = ExtractAccessors("KvpViewHolder");
        var manager = new RecordingCompilerManager();

        var exception = await Assert.ThrowsAsync<KernelCompilationException>(
            () => new KernelCompiler().CompileKernelAsync(
                kernel,
                CompilationHelper.CreateBackend(backend),
                manager,
                launchParamFieldAccessors: accessors));
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("kernel parameter 'holder'", exception.Message);
        Assert.Null(manager.Request);
    }

    /// <summary>
    /// Returns the accessors of the user fields of the given structure of
    /// <see cref="UnpairedStructures"/> as the Roslyn frontend extracts them.
    /// </summary>
    private static string[] ExtractAccessors(string typeName)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [UnpairedStructures],
            "UnpairedStructures",
            Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary);
        var tree = compilation.SyntaxTrees.Single();
        var declaration = tree.GetRoot()
            .DescendantNodes()
            .OfType<StructDeclarationSyntax>()
            .Single(s => s.Identifier.Text == typeName);
        var type = compilation.GetSemanticModel(tree).GetDeclaredSymbol(declaration)!;
        return LauncherStubGenerator.ExtractFieldAccessors(type)!;
    }
}

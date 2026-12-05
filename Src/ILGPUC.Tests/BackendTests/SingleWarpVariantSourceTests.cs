// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SingleWarpVariantSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Backends.ROCm;
using ILGPUC.Compilers;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using Group = ILGPU.Group;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the single-warp variants of explicitly grouped kernels with group
/// collectives on CUDA, ROCm, Metal and the OpenCL targets of one sub-group size:
/// the kernel for groups of at most one warp,
/// whose group collectives are warp collectives, and which leaves the code of the
/// kernel itself unchanged.
/// </summary>
public sealed partial class SingleWarpVariantSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// Kernels launched with an explicit <c>KernelConfig</c>. Declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that <c>KernelRegistry</c> does not
    /// discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedKernels
    {
        public static void ReduceKernel(ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = Group.Reduce(data[Grid.GlobalThreadIndex], 0, (a, b) => a + b);
            if (Group.Index == 0)
                data[Grid.Index] = value;
        }

        public static void AllReduceKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.AllReduce(
                data[Grid.GlobalThreadIndex],
                int.MinValue,
                XMath.Max);

        public static void InclusiveScanKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.InclusiveScan(
                data[Grid.GlobalThreadIndex],
                0,
                (a, b) => a + b);

        public static void ExclusiveScanKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.ExclusiveScan(
                data[Grid.GlobalThreadIndex],
                int.MaxValue,
                XMath.Min);

        public static void RadixSortKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.RadixSort<int, AscendingInt32>(
                data[Grid.GlobalThreadIndex]);

        public static void BarrierPopCountKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.BarrierPopCount(
                data[Grid.GlobalThreadIndex] != 0);

        public static void BroadcastKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.Broadcast(
                data[Grid.GlobalThreadIndex],
                1);

        public static void BroadcastTypesKernel(ArrayView1D<long, Stride1D.Dense> data)
        {
            long value = data[Grid.GlobalThreadIndex];
            long last = Group.Broadcast(value, Group.Dimension - 1);
            byte first = Group.Broadcast((byte)value, 0);
            data[Grid.GlobalThreadIndex] = last + first;
        }

        public static void BarrierKernel(ArrayView1D<int, Stride1D.Dense> data)
        {
            int value = data[Grid.GlobalThreadIndex];
            Group.Barrier();
            data[Grid.GlobalThreadIndex] = value + 1;
        }

        public static void SharedPerThreadKernel(ArrayView1D<int, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemoryPerThread<int>();
            shared[Group.Index] = data[Grid.GlobalThreadIndex];
            Group.Barrier();
            data[Grid.GlobalThreadIndex] = shared[(Group.Index + 1) % Group.Dimension];
        }

        public static void NoCollectiveKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.Dimension;

        public static void KernelIndexAllReduceKernel(
            KernelIndex index,
            ArrayView1D<int, Stride1D.Dense> data,
            int offset)
        {
            int thread = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
            data[thread] = Group.AllReduce(data[thread], 0, (a, b) => a + b) + offset;
        }
    }

    /// <summary>
    /// Implicitly grouped kernels.
    /// </summary>
    private static class ImplicitKernels
    {
        public static void ImplicitAllReduceKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 0, (a, b) => a + b);
    }

    /// <summary>
    /// The backends with single-warp variants and the warp size of the targets
    /// that <see cref="CompilationHelper"/> compiles for: CUDA, ROCm (gfx1100,
    /// wave32), Metal and OpenCL (the Intel target, with sub-groups of 16).
    /// </summary>
    private static readonly (BackendType Backend, int WarpSize)[] VariantBackends =
    [
        (BackendType.Cuda, 32),
        (BackendType.ROCm, 32),
        (BackendType.Metal, 32),
        (BackendType.OpenCL, 16),
    ];

    /// <summary>
    /// The kernels with a single-warp variant on every backend with variants.
    /// </summary>
    private static readonly string[] VariantKernels =
    [
        nameof(GroupedKernels.ReduceKernel),
        nameof(GroupedKernels.AllReduceKernel),
        nameof(GroupedKernels.InclusiveScanKernel),
        nameof(GroupedKernels.ExclusiveScanKernel),
        nameof(GroupedKernels.RadixSortKernel),
        nameof(GroupedKernels.BroadcastKernel),
        nameof(GroupedKernels.BroadcastTypesKernel),
    ];

    public static TheoryData<BackendType, string, int> VariantCases()
    {
        var data = new TheoryData<BackendType, string, int>();
        foreach (var (backend, warpSize) in VariantBackends)
        {
            foreach (var kernel in VariantKernels)
                data.Add(backend, kernel, warpSize);
        }

        // Metal lowers predicate barriers to group all-reductions
        data.Add(BackendType.Metal, nameof(GroupedKernels.BarrierPopCountKernel), 32);
        return data;
    }

    public static TheoryData<BackendType, string> NoVariantCases()
    {
        var data = new TheoryData<BackendType, string>();
        foreach (var (backend, _) in VariantBackends)
        {
            data.Add(backend, nameof(GroupedKernels.BarrierKernel));
            data.Add(backend, nameof(GroupedKernels.SharedPerThreadKernel));
            data.Add(backend, nameof(GroupedKernels.NoCollectiveKernel));
        }

        // CUDA, ROCm and OpenCL have native group votes
        data.Add(BackendType.Cuda, nameof(GroupedKernels.BarrierPopCountKernel));
        data.Add(BackendType.ROCm, nameof(GroupedKernels.BarrierPopCountKernel));
        data.Add(BackendType.OpenCL, nameof(GroupedKernels.BarrierPopCountKernel));

        // Groups that synchronize are one warp on the CPU
        foreach (var kernel in VariantKernels)
            data.Add(BackendType.CPU, kernel);
        return data;
    }

    /// <summary>
    /// Generates the code and the launcher wrapper of a grouped kernel.
    /// </summary>
    private (CodeGenerationResult Compiled, string Wrapper) Generate(
        BackendType backend,
        Type kernels,
        string kernelName,
        EntryPointLaunch? launch = null,
        CompilationProperties? properties = null)
    {
        var kernel = kernels.GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var result = AssertionRecorder.Run(() => helper.GenerateLauncher(
            kernel,
            backend,
            launch ?? EntryPointLaunch.Grouped(false),
            properties));
        output.WriteLine($"// ----- {backend} {kernelName} -----");
        output.WriteLine(result.Compiled.SourceCode);
        if (result.Compiled.SingleWarpVariant is { } variant)
        {
            output.WriteLine($"// ----- {backend} {kernelName} (single warp) -----");
            output.WriteLine(variant.Code.SourceCode);
        }
        return result;
    }

    [GeneratedRegex(@"(?<=_)\d+(?![0-9])")]
    private static partial Regex IdRegex();

    /// <summary>
    /// Numbers the ids in the names of the given generated code in the order of
    /// their first appearance, as every compilation numbers the values of its
    /// modules from a counter of the process.
    /// </summary>
    private static string NormalizeIds(string code)
    {
        var ids = new System.Collections.Generic.Dictionary<string, int>();
        return IdRegex().Replace(code, match =>
        {
            if (!ids.TryGetValue(match.Value, out int id))
                ids.Add(match.Value, id = ids.Count);
            return $"ID{id}";
        });
    }

    /// <summary>
    /// Explicitly grouped kernels with group reductions, scans or radix sorts, and
    /// with predicate barriers on Metal, get a single-warp variant, which is sized
    /// for groups of one warp and reports this group size as its limit.
    /// </summary>
    [Theory]
    [MemberData(nameof(VariantCases))]
    public void GroupCollectiveKernel_HasSingleWarpVariant(
        BackendType backend,
        string kernelName,
        int warpSize)
    {
        var (compiled, _) = Generate(backend, typeof(GroupedKernels), kernelName);
        var variant = Assert.IsType<SingleWarpVariant>(compiled.SingleWarpVariant);
        Assert.Equal(warpSize, variant.GroupSize);
        Assert.Equal(warpSize, variant.Code.MaxNumThreadsPerGroup);
        // The kernel is sized for the largest group, unless it uses no shared
        // memory, as the native work-group functions of OpenCL other than the
        // ones of a radix sort
        int? limit = backend == BackendType.OpenCL &&
            kernelName != nameof(GroupedKernels.RadixSortKernel)
            ? null
            : 1024;
        Assert.Equal(limit, compiled.MaxNumThreadsPerGroup);
        Assert.NotEqual(compiled.SourceCode, variant.Code.SourceCode);
        Assert.Null(variant.Code.SingleWarpVariant);
    }

    /// <summary>
    /// The single-warp variant of a wave64 ROCm target is sized for 64 lanes.
    /// </summary>
    [Fact]
    public void Wave64Kernel_HasSingleWarpVariantOf64Threads()
    {
        var kernel = typeof(GroupedKernels).GetMethod(
            nameof(GroupedKernels.AllReduceKernel))!;
        using var helper = new CompilationHelper(BackendType.ROCm);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(kernel, properties);
        module = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        var compiled = new ROCmBackend("gfx90a").GenerateCode(
            properties,
            helper.TypeManager,
            module,
            EntryPointLaunch.Grouped(false));
        var variant = Assert.IsType<SingleWarpVariant>(compiled.SingleWarpVariant);
        Assert.Equal(64, variant.GroupSize);
        Assert.Equal(64, variant.Code.MaxNumThreadsPerGroup);
    }

    /// <summary>
    /// Kernels that take a <c>KernelIndex</c> get a variant as well.
    /// </summary>
    [Fact]
    public void KernelIndexKernel_HasSingleWarpVariant()
    {
        var (compiled, _) = Generate(
            BackendType.Metal,
            typeof(GroupedKernels),
            nameof(GroupedKernels.KernelIndexAllReduceKernel),
            EntryPointLaunch.Grouped(true));
        Assert.NotNull(compiled.SingleWarpVariant);
    }

    /// <summary>
    /// The code of a kernel with a single-warp variant is the code of the kernel
    /// compiled without variants: launches of groups of more than one warp run the
    /// same code as before.
    /// </summary>
    [Theory]
    [MemberData(nameof(VariantCases))]
    public void GroupCollectiveKernel_KeepsItsCode(
        BackendType backend,
        string kernelName,
        int warpSize)
    {
        _ = warpSize;
        var (withVariant, _) = Generate(backend, typeof(GroupedKernels), kernelName);
        var (withoutVariant, wrapper) = Generate(
            backend,
            typeof(GroupedKernels),
            kernelName,
            properties: new CompilationProperties { EnableSingleWarpVariants = false });
        Assert.Null(withoutVariant.SingleWarpVariant);
        Assert.Equal(
            NormalizeIds(withoutVariant.SourceCode),
            NormalizeIds(withVariant.SourceCode));
        Assert.Equal(
            withoutVariant.MaxNumThreadsPerGroup,
            withVariant.MaxNumThreadsPerGroup);
        Assert.DoesNotContain("SingleWarp", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// Kernels whose code would not change in groups of one warp get no variant:
    /// group barriers, shared memory per thread, CUDA, ROCm and OpenCL predicate
    /// barriers, and every kernel on the CPU.
    /// </summary>
    [Theory]
    [MemberData(nameof(NoVariantCases))]
    public void Kernel_HasNoSingleWarpVariant(BackendType backend, string kernelName)
    {
        var (compiled, wrapper) = Generate(backend, typeof(GroupedKernels), kernelName);
        Assert.Null(compiled.SingleWarpVariant);
        Assert.DoesNotContain("SingleWarp", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// Implicitly grouped kernels get no variant: their groups have at most one warp
    /// only if the whole launch has.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.Metal)]
    public void ImplicitKernel_HasNoSingleWarpVariant(BackendType backend)
    {
        var (compiled, wrapper) = Generate(
            backend,
            typeof(ImplicitKernels),
            nameof(ImplicitKernels.ImplicitAllReduceKernel),
            EntryPointLaunch.Implicit(1));
        Assert.Null(compiled.SingleWarpVariant);
        Assert.DoesNotContain("SingleWarp", wrapper, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"\[\[buffer\(\d+\)\]\]")]
    private static partial Regex MetalBufferRegex();

    /// <summary>
    /// In the Metal variant, a group reduction, scan or broadcast is a SIMD-group
    /// function without a barrier, a predicate barrier keeps its group barrier,
    /// and a radix sort has two barriers per 2-bit digit, while the kernel itself
    /// keeps its barriers for groups of several SIMD-groups.
    /// </summary>
    [Theory]
    [InlineData(nameof(GroupedKernels.ReduceKernel), 0)]
    [InlineData(nameof(GroupedKernels.AllReduceKernel), 0)]
    [InlineData(nameof(GroupedKernels.InclusiveScanKernel), 0)]
    [InlineData(nameof(GroupedKernels.ExclusiveScanKernel), 0)]
    [InlineData(nameof(GroupedKernels.BarrierPopCountKernel), 1)]
    [InlineData(nameof(GroupedKernels.RadixSortKernel), 32)]
    [InlineData(nameof(GroupedKernels.BroadcastKernel), 0)]
    [InlineData(nameof(GroupedKernels.BroadcastTypesKernel), 0)]
    public void MetalSingleWarpVariant_HasBarriersOfOneWarp(
        string kernelName,
        int barriers)
    {
        static int CountBarriers(string source) =>
            source.Split('\n').Count(line =>
                line.Contains("threadgroup_barrier(", StringComparison.Ordinal) &&
                !line.TrimStart().StartsWith('#'));

        var (compiled, _) = Generate(
            BackendType.Metal,
            typeof(GroupedKernels),
            kernelName);
        var variant = compiled.SingleWarpVariant!.Code.SourceCode;
        Assert.Equal(barriers, CountBarriers(variant));
        Assert.True(CountBarriers(compiled.SourceCode) > barriers);
        Assert.Contains("simd_", variant, StringComparison.Ordinal);
        if (kernelName != nameof(GroupedKernels.RadixSortKernel))
            Assert.DoesNotContain("threadgroup int", variant, StringComparison.Ordinal);
    }

    /// <summary>
    /// The variant takes the parameters of the kernel, so that one launcher passes
    /// the arguments to both: on Metal, the same buffers at the same indices. The
    /// built-in parameters, which Metal binds by their attributes, can differ: the
    /// group lowering of the kernel also reads the threads per threadgroup.
    /// </summary>
    [Fact]
    public void SingleWarpVariant_TakesTheParametersOfTheKernel()
    {
        var (compiled, _) = Generate(
            BackendType.Metal,
            typeof(GroupedKernels),
            nameof(GroupedKernels.KernelIndexAllReduceKernel),
            EntryPointLaunch.Grouped(true));
        var variant = compiled.SingleWarpVariant!.Code;

        static string[] GetSignature(string source)
        {
            var line = source.Split('\n').Single(
                line => line.StartsWith("kernel void ", StringComparison.Ordinal));
            return NormalizeIds(line[line.IndexOf('(', StringComparison.Ordinal)..])
                .Split(", ");
        }
        static string[] GetBuffers(string[] signature)
        {
            Assert.All(
                signature,
                parameter => Assert.Contains("[[", parameter, StringComparison.Ordinal));
            return [.. signature.Where(
                parameter => parameter.Contains("[[buffer(", StringComparison.Ordinal))];
        }
        var signature = GetSignature(compiled.SourceCode);
        Assert.Equal(
            GetBuffers(signature),
            GetBuffers(GetSignature(variant.SourceCode)));
        Assert.Equal(
            MetalBufferRegex().Matches(compiled.SourceCode).Select(m => m.Value),
            MetalBufferRegex().Matches(variant.SourceCode).Select(m => m.Value));
        Assert.True(signature.Length > 3);
    }

    /// <summary>
    /// The variants are on by default and turned off with the option
    /// <c>--single-warp-variants false</c>.
    /// </summary>
    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "--single-warp-variants" }, true)]
    [InlineData(new[] { "--single-warp-variants", "false" }, false)]
    [InlineData(new[] { "--single-warp-variants=false" }, false)]
    public void CommandLine_SelectsSingleWarpVariants(string[] args, bool expected)
    {
        Assert.True(new CompilationProperties().EnableSingleWarpVariants);

        var command = new Command("compile");
        var options = new Program.CompilationPropertiesOptions(command);
        var result = command.Parse(args);

        Assert.Empty(result.Errors);
        Assert.Equal(
            expected,
            options.GetProperties(result).EnableSingleWarpVariants);
    }

    /// <summary>
    /// The variants compile with the native compiler of their backend.
    /// </summary>
    private async Task SingleWarpVariant_CompilesNatively(
        BackendType backend,
        string kernelName,
        int warpSize)
    {
        _ = warpSize;
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");

        var kernel = typeof(GroupedKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var result = await helper.CompileSingleWarpVariantToNativeAsync(
            kernel,
            backend,
            EntryPointLaunch.Grouped(false));

        Assert.NotNull(result);
        Assert.True(
            result!.Success,
            $"Native compilation failed: {result.StdErr}");
    }

    [SkippableTheory]
    [MemberData(nameof(VariantCasesOf), BackendType.Cuda)]
    [Trait("Backend", "Cuda")]
    public Task Cuda_SingleWarpVariant_CompilesNatively(
        BackendType backend,
        string kernelName,
        int warpSize) =>
        SingleWarpVariant_CompilesNatively(backend, kernelName, warpSize);

    [SkippableTheory]
    [MemberData(nameof(VariantCasesOf), BackendType.ROCm)]
    [Trait("Backend", "ROCm")]
    public Task ROCm_SingleWarpVariant_CompilesNatively(
        BackendType backend,
        string kernelName,
        int warpSize) =>
        SingleWarpVariant_CompilesNatively(backend, kernelName, warpSize);

    [SkippableTheory]
    [MemberData(nameof(VariantCasesOf), BackendType.Metal)]
    [Trait("Backend", "Metal")]
    public Task Metal_SingleWarpVariant_CompilesNatively(
        BackendType backend,
        string kernelName,
        int warpSize) =>
        SingleWarpVariant_CompilesNatively(backend, kernelName, warpSize);

    [SkippableTheory]
    [MemberData(nameof(VariantCasesOf), BackendType.OpenCL)]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_SingleWarpVariant_CompilesNatively(
        BackendType backend,
        string kernelName,
        int warpSize) =>
        SingleWarpVariant_CompilesNatively(backend, kernelName, warpSize);

    public static IEnumerable<object?[]> VariantCasesOf(BackendType backend) =>
        BackendRows.Select(VariantCases(), backend);

    [GeneratedRegex(
        @"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex GuidRegex();

    /// <summary>
    /// Returns the given wrapper with its ids and kernel GUIDs numbered in the
    /// order of their first appearance.
    /// </summary>
    private static string NormalizeWrapper(string wrapper) =>
        NormalizeIds(GuidRegex().Replace(wrapper, "GUID"));

    /// <summary>
    /// Returns the names of the base classes of the generated compiled kernels.
    /// </summary>
    private static string GetBaseClassName(BackendType backend) =>
        backend switch
        {
            BackendType.Cuda => "CudaCompiledKernel",
            BackendType.ROCm => "ROCmCompiledKernel",
            BackendType.OpenCL => "CLCompiledKernel",
            _ => "MetalCompiledKernel",
        };

    /// <summary>
    /// The generated compiled kernel holds its variant as a nested class with its
    /// own id, code and group size limit, and the launcher runs the variant for
    /// groups of 1 to one warp of threads.
    /// </summary>
    [Theory]
    [MemberData(nameof(VariantCases))]
    public void GroupCollectiveKernel_LauncherSelectsSingleWarpVariant(
        BackendType backend,
        string kernelName,
        int warpSize)
    {
        var (compiled, wrapper) = Generate(backend, typeof(GroupedKernels), kernelName);
        var variant = compiled.SingleWarpVariant!;
        Assert.Contains(
            $"internal sealed class SingleWarp : {GetBaseClassName(backend)}",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "public override CompiledKernel? SingleWarpVariant => SingleWarp.Instance;",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            $"public override int? SingleWarpGroupSize => {warpSize};",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            $"public override int? MaxNumThreadsPerGroup => {warpSize};",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            $"public override string DisplayName => \"{compiled.EntryPointName} " +
            "(single warp)\";",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            $"\"{variant.Code.EntryPointName}\",",
            wrapper,
            StringComparison.Ordinal);
        // OpenCL kernels with work-group functions (reductions, scans, radix sorts
        // and broadcasts) also have a fallback variant
        bool fallback = backend == BackendType.OpenCL;
        Assert.Equal(fallback, compiled.FallbackVariant is not null);
        Assert.Equal(fallback ? 3 : 2, GuidRegex().Matches(wrapper).Count);
        Assert.Contains(
            $"unchecked((uint)(config.GroupSize - 1)) < {warpSize}u",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "? stream.GetCompiledKernelVariant<",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "_CompiledKernel.SingleWarp.Instance, ",
            wrapper,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The launcher is compiled into the project of the user. Its selector of the
    /// variant takes automatic (0) and negative group sizes as sizes above one warp
    /// even if the project checks for arithmetic overflows, instead of throwing an
    /// <see cref="OverflowException"/> before the launch is prepared.
    /// </summary>
    [Theory]
    [MemberData(nameof(VariantCases))]
    public void GroupCollectiveKernel_SelectorDoesNotOverflowInCheckedProjects(
        BackendType backend,
        string kernelName,
        int warpSize)
    {
        var (_, wrapper) = Generate(backend, typeof(GroupedKernels), kernelName);

        // Extract the condition of the selector from the generated launcher
        var condition = CSharpSyntaxTree.ParseText(wrapper)
            .GetRoot()
            .DescendantNodes()
            .OfType<ConditionalExpressionSyntax>()
            .Single(expr => expr.Condition.ToString().Contains(
                "config.GroupSize",
                StringComparison.Ordinal))
            .Condition;

        // Compile it in a project with arithmetic checks
        const string Template =
            "public static class Selector { public static bool Select(" +
            "ILGPU.KernelConfig config) => CONDITION; }";
        var tree = CSharpSyntaxTree.ParseText(
            Template.Replace(
                "CONDITION",
                condition.ToString(),
                StringComparison.Ordinal));
        var compilation = CSharpCompilation.Create(
            "CheckedSelector",
            [tree],
            [
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                MetadataReference.CreateFromFile(
                    Path.Combine(
                        Path.GetDirectoryName(typeof(object).Assembly.Location)!,
                        "System.Runtime.dll")),
                MetadataReference.CreateFromFile(typeof(KernelConfig).Assembly.Location),
            ],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
                .WithOverflowChecks(true));
        using var stream = new MemoryStream();
        var emitted = compilation.Emit(stream);
        Assert.True(
            emitted.Success,
            string.Join('\n', emitted.Diagnostics.Select(d => d.ToString())));
        var select = Assembly.Load(stream.ToArray())
            .GetType("Selector")!
            .GetMethod("Select")!;

        bool Select(int groupSize) =>
            (bool)select.Invoke(
                null,
                [new KernelConfig(new KernelSize(1, groupSize))])!;

        // Automatic and invalid group sizes take the kernel
        Assert.False(Select(0));
        Assert.False(Select(-1));
        Assert.False(Select(int.MinValue));
        Assert.False(Select(warpSize + 1));
        Assert.False(Select(int.MaxValue));

        // Groups of one warp at most take the variant
        Assert.True(Select(1));
        Assert.True(Select(warpSize));
    }

    /// <summary>
    /// Kernels without a variant have the launcher of a build without variants.
    /// </summary>
    [Theory]
    [MemberData(nameof(NoVariantCases))]
    public void Kernel_WithoutSingleWarpVariant_KeepsItsLauncher(
        BackendType backend,
        string kernelName)
    {
        var (_, wrapper) = Generate(backend, typeof(GroupedKernels), kernelName);
        var (_, wrapperWithoutVariants) = Generate(
            backend,
            typeof(GroupedKernels),
            kernelName,
            properties: new CompilationProperties { EnableSingleWarpVariants = false });
        Assert.Equal(
            NormalizeWrapper(wrapperWithoutVariants),
            NormalizeWrapper(wrapper));
    }

    /// <summary>
    /// Generates the code and the launcher wrapper of a grouped kernel for an
    /// OpenCL target: the Intel or AMD target, or the generic one.
    /// </summary>
    private (CodeGenerationResult Compiled, string Wrapper) GenerateOpenCL(
        string target,
        string kernelName)
    {
        var kernel = typeof(GroupedKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var result = AssertionRecorder.Run(() =>
        {
            var properties = new CompilationProperties();
            var module = helper.CompileToModule(kernel, properties);
            module = properties.OptimizationLevel.CreateTransformer().Apply(
                properties,
                helper.TypeManager,
                module);
            var backend = CreateOpenCLBackend(target);
            var launch = EntryPointLaunch.Grouped(false);
            var compiled = backend.GenerateCode(
                properties,
                helper.TypeManager,
                module,
                launch);
            using var generator = new CompiledKernelGenerator(
                backend.CreateCompiledKernelEmitter(),
                backend.CreateLauncherEmitter(),
                module,
                compiled,
                Guid.NewGuid(),
                launch: launch);
            return (Compiled: compiled, Wrapper: generator.Generate().SourceCode);
        });
        output.WriteLine($"// ----- OpenCL {target} {kernelName} -----");
        output.WriteLine(result.Compiled.SourceCode);
        if (result.Compiled.SingleWarpVariant is { } variant)
        {
            output.WriteLine(
                $"// ----- OpenCL {target} {kernelName} (single warp) -----");
            output.WriteLine(variant.Code.SourceCode);
        }
        return result;
    }

    private static OpenCLBackend CreateOpenCLBackend(string target) =>
        target switch
        {
            "intel" => new OpenCLIntelBackend(2, 0),
            "amd" => new OpenCLAmdBackend(2, 0, OpenCLTargets.AmdWavefrontSize),
            _ => new OpenCLBackend(2, 0),
        };

    /// <summary>
    /// The OpenCL targets of one sub-group size get variants of this size, whose
    /// collectives are sub-group functions in place of the work-group functions
    /// of the kernel, and which require sub-groups of their own: the kernel
    /// requires the work-group functions only.
    /// </summary>
    [Theory]
    [InlineData("intel", 16)]
    [InlineData("amd", 64)]
    public void OpenCLTarget_HasSingleWarpVariantOfItsSubGroupSize(
        string target,
        int subGroupSize)
    {
        var (compiled, wrapper) = GenerateOpenCL(
            target,
            nameof(GroupedKernels.AllReduceKernel));
        var variant = Assert.IsType<SingleWarpVariant>(compiled.SingleWarpVariant);
        Assert.Equal(subGroupSize, variant.GroupSize);
        Assert.Equal(subGroupSize, variant.Code.MaxNumThreadsPerGroup);
        Assert.Contains(
            "work_group_reduce_max(",
            compiled.SourceCode,
            StringComparison.Ordinal);
        Assert.Contains(
            "sub_group_reduce_max(",
            variant.Code.SourceCode,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "work_group_",
            variant.Code.SourceCode,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "barrier(",
            variant.Code.SourceCode,
            StringComparison.Ordinal);
        Assert.Contains(
            $"unchecked((uint)(config.GroupSize - 1)) < {subGroupSize}u",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "? stream.GetCompiledKernelVariant<CLKernel>(",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "new CLAcceleratorCapabilities { CVersion = new CLCVersion(2, 0), " +
                "WorkGroupCollectives = true };",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "new CLAcceleratorCapabilities { CVersion = new CLCVersion(2, 0), " +
                "SubGroups = true };",
            wrapper,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Kernels of the generic OpenCL target get no variant: the driver picks its
    /// sub-group size.
    /// </summary>
    [Theory]
    [MemberData(nameof(VariantKernelCases))]
    public void GenericOpenCLKernel_HasNoSingleWarpVariant(string kernelName)
    {
        var (compiled, wrapper) = GenerateOpenCL("source", kernelName);
        Assert.Null(compiled.SingleWarpVariant);
        Assert.DoesNotContain("SingleWarp", wrapper, StringComparison.Ordinal);
    }

    public static TheoryData<string> VariantKernelCases()
    {
        var data = new TheoryData<string>();
        foreach (var kernel in VariantKernels)
            data.Add(kernel);
        return data;
    }

    /// <summary>
    /// Returns the number of lines of the given source with the given barrier
    /// function, not counting preprocessor lines.
    /// </summary>
    private static int CountLines(string source, string function) =>
        source.Split('\n').Count(line =>
            line.Contains(function, StringComparison.Ordinal) &&
            !line.TrimStart().StartsWith('#'));

    /// <summary>
    /// In the variant, a group broadcast is the warp broadcast of the backend,
    /// without a barrier, while the kernel itself keeps its broadcast through
    /// shared memory with two barriers, or the work-group broadcast on OpenCL.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, "__shfl_sync(", "__syncthreads()")]
    [InlineData(BackendType.ROCm, "__shfl(", "__syncthreads()")]
    [InlineData(BackendType.Metal, "simd_broadcast(", "threadgroup_barrier(")]
    [InlineData(BackendType.OpenCL, "sub_group_broadcast(", "barrier(")]
    public void BroadcastSingleWarpVariant_IsWarpBroadcast(
        BackendType backend,
        string warpBroadcast,
        string barrier)
    {
        var (compiled, _) = Generate(
            backend,
            typeof(GroupedKernels),
            nameof(GroupedKernels.BroadcastKernel));
        var variant = compiled.SingleWarpVariant!.Code.SourceCode;
        Assert.Equal(1, CountLines(variant, warpBroadcast));
        Assert.Equal(0, CountLines(variant, barrier));
        Assert.Equal(0, CountLines(compiled.SourceCode, warpBroadcast));
        if (backend == BackendType.OpenCL)
        {
            Assert.Equal(1, CountLines(compiled.SourceCode, "work_group_broadcast("));
            Assert.Equal(0, CountLines(variant, "work_group_"));
        }
        else
        {
            Assert.Equal(2, CountLines(compiled.SourceCode, barrier));
        }
    }

    /// <summary>
    /// The variants of the AMD OpenCL target, whose sub-groups have 64 work-items,
    /// compile with its native compiler.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(VariantKernelCases))]
    [Trait("Backend", "OpenCL")]
    public async Task AmdSingleWarpVariant_CompilesNatively(string kernelName)
    {
        var (compiled, _) = GenerateOpenCL("amd", kernelName);
        Assert.Equal(64, compiled.SingleWarpVariant?.GroupSize);

        var manager = await CompilerManagerFactory.ResolveAsync(
            CompilationTarget.OpenCLAmd);
        var capabilities = await manager.GetCapabilitiesAsync(CancellationToken.None);
        Skip.IfNot(
            capabilities.Compilers.Any(compiler =>
                compiler.Target == CompilationTarget.OpenCLAmd && compiler.Available),
            "Native compiler for the AMD OpenCL target is not available");

        var result = await CreateOpenCLBackend("amd").CompileSourceAsync(
            compiled.SingleWarpVariant!.Code,
            manager,
            new CompilationProperties());

        Assert.NotNull(result);
        Assert.True(
            result!.Success,
            $"Native compilation failed: {result.StdErr}");
    }
}

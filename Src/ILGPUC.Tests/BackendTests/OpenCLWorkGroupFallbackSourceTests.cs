// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLWorkGroupFallbackSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Frontend;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using System;
using System.CommandLine;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using Group = ILGPU.Group;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the fallback variants of OpenCL kernels whose group reductions, scans
/// and radix sorts use the work-group functions, which OpenCL C 3.0 makes
/// optional: the variant uses the generic lowering (sub-group functions and
/// local memory), requires no <c>WorkGroupCollectives</c>, takes the parameters
/// of the kernel, and leaves the code of the kernel unchanged. Accelerators
/// load it on devices without the work-group functions (see
/// <c>KernelLoadingTests</c> for the selection).
/// </summary>
public sealed partial class OpenCLWorkGroupFallbackSourceTests(
    ITestOutputHelper output)
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>, outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/>
    /// does not enroll them in the backend test matrix.
    /// </summary>
    public static class FallbackKernels
    {
        private static int Add(int a, int b) => a + b;

        private static int Mul(int a, int b) => a * b;

        private static int GetIndex(KernelIndex index) =>
            (int)index.GridIndex * Group.Dimension + index.GroupIndex;

        public static void AllReduceAddInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(data[i], 0, Add);
        }

        public static void ReduceMinUInt(
            KernelIndex index, ArrayView1D<uint, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.Reduce(data[i], uint.MaxValue, XMath.Min);
        }

        public static void InclusiveScanMaxLong(
            KernelIndex index, ArrayView1D<long, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.InclusiveScan(data[i], long.MinValue, XMath.Max);
        }

        public static void ExclusiveScanAddFloat(
            KernelIndex index, ArrayView1D<float, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.ExclusiveScan(data[i], 0.0f, (a, b) => a + b);
        }

        public static void RadixSortInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.RadixSort<int, AscendingInt32>(data[i]);
        }

        // A group reduction next to a warp radix sort, which ranks its lanes
        // with sub-group counts
        public static void AllReduceAddWarpRadixSortInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Warp.RadixSort<int, AscendingInt32>(
                Group.AllReduce(data[i], 0, Add));
        }

        // A kernel without views, whose compiled kernel class builds alone
        public static void AllReduceAddScalar(KernelIndex index, int value)
        {
            if (Group.AllReduce(GetIndex(index), 0, Add) < value)
                Warp.Barrier();
        }

        // No fallback: no work-group reduction in an implicitly grouped
        // kernel, no native product, and a group broadcast, which the
        // fallback would still call
        public static void ImplicitAllReduceAddInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 0, Add);

        public static void AllReduceMulInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(data[i], 1, Mul);
        }

        public static void GroupedBroadcastInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.Broadcast(data[i], 3);
        }

        public static void GroupedBroadcastAllReduceInt(
            KernelIndex index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int i = GetIndex(index);
            data[i] = Group.AllReduce(Group.Broadcast(data[i], 3), 0, Add);
        }
    }

    /// <summary>
    /// The explicitly grouped kernels whose collectives use work-group functions,
    /// including group broadcasts, which the fallback lowers as well.
    /// </summary>
    public static TheoryData<string, string> FallbackCases()
    {
        var data = new TheoryData<string, string>();
        foreach (var target in new[] { "source", "intel", "amd" })
        {
            data.Add(nameof(FallbackKernels.AllReduceAddInt), target);
            data.Add(nameof(FallbackKernels.ReduceMinUInt), target);
            data.Add(nameof(FallbackKernels.InclusiveScanMaxLong), target);
            data.Add(nameof(FallbackKernels.ExclusiveScanAddFloat), target);
            data.Add(nameof(FallbackKernels.RadixSortInt), target);
            data.Add(nameof(FallbackKernels.AllReduceAddScalar), target);

            // Group broadcasts are lowered in the fallback as well
            data.Add(nameof(FallbackKernels.GroupedBroadcastInt), target);
            data.Add(nameof(FallbackKernels.GroupedBroadcastAllReduceInt), target);
        }
        return data;
    }

    private static OpenCLBackend CreateBackend(string target) =>
        target switch
        {
            "intel" => new OpenCLIntelBackend(2, 0),
            "amd" => new OpenCLAmdBackend(2, 0, OpenCLTargets.AmdWavefrontSize),
            "cl12" => new OpenCLBackend(1, 2),
            _ => new OpenCLBackend(2, 0),
        };

    private static MethodInfo GetKernel(string kernelName) =>
        typeof(FallbackKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

    /// <summary>
    /// Generates the code of the given kernel for the given target.
    /// </summary>
    private CodeGenerationResult Generate(
        string kernelName,
        string target,
        CompilationProperties? properties = null)
    {
        properties ??= new CompilationProperties();
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var module = helper.CompileToModule(GetKernel(kernelName), properties);
        module = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        var compiled = CreateBackend(target)
            .GenerateCode(properties, helper.TypeManager, module);
        output.WriteLine($"// ----- {target} {kernelName} -----");
        output.WriteLine(compiled.SourceCode);
        if (compiled.FallbackVariant is { } fallback)
        {
            output.WriteLine($"// ----- {target} {kernelName} (fallback) -----");
            output.WriteLine(fallback.Code.SourceCode);
        }
        return compiled;
    }

    /// <summary>
    /// The work-group functions, which OpenCL C 3.0 makes optional.
    /// </summary>
    [GeneratedRegex(@"\bwork_group_(broadcast|all|any|reduce_\w+|scan_\w+)\s*\(")]
    private static partial Regex WorkGroupFunctionRegex();

    [GeneratedRegex(@"(?<=_)\d+(?![0-9])")]
    private static partial Regex IdRegex();

    [GeneratedRegex(
        @"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}")]
    private static partial Regex GuidRegex();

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
    /// An explicitly grouped kernel with native work-group reductions, scans or
    /// radix sorts gets a fallback variant whose generated code calls no
    /// work-group function but sub-group functions and barriers, and that takes
    /// the parameters of the kernel.
    /// </summary>
    [Theory]
    [MemberData(nameof(FallbackCases))]
    public void NativeGroupCollectives_GetAFallbackWithTheGenericLowering(
        string kernelName,
        string target)
    {
        var compiled = Generate(kernelName, target);
        Assert.True(compiled.UsesNativeGroupCollectives);
        Assert.Matches(WorkGroupFunctionRegex(), compiled.SourceCode);

        var fallback = Assert.IsType<FallbackVariant>(compiled.FallbackVariant).Code;
        Assert.False(fallback.UsesNativeGroupCollectives);
        Assert.DoesNotMatch(WorkGroupFunctionRegex(), fallback.SourceCode);
        Assert.Contains(
            "barrier(CLK_LOCAL_MEM_FENCE",
            fallback.SourceCode,
            StringComparison.Ordinal);

        // A lone broadcast exchanges its value through local memory and uses no
        // sub-group function
        if (kernelName != nameof(FallbackKernels.GroupedBroadcastInt))
        {
            Assert.Contains(
                "sub_group_",
                fallback.SourceCode,
                StringComparison.Ordinal);
            Assert.NotEqual(WarpUsage.None, fallback.WarpUsage);
        }
        Assert.Equal(
            compiled.EntryPointParamTypeNames,
            fallback.EntryPointParamTypeNames);

        // The targets of a known sub-group size also give the kernel a
        // single-warp variant, which needs no work-group function either; the
        // fallback has none
        Assert.Equal(target != "source", compiled.SingleWarpVariant is not null);
        Assert.Null(fallback.SingleWarpVariant);
    }

    /// <summary>
    /// The fallback variant drops the work-group functions only: a warp radix sort
    /// next to the group reduction still ranks its lanes with the sub-group counts
    /// instead of the shuffles of the running lane count, like the kernel does.
    /// Warp radix sorts need a known sub-group size, which the generic target lacks.
    /// </summary>
    [Theory]
    [InlineData("intel")]
    [InlineData("amd")]
    public void FallbackVariant_KeepsTheBallotRanks(string target)
    {
        var compiled = Generate(
            nameof(FallbackKernels.AllReduceAddWarpRadixSortInt),
            target);
        var fallback = Assert.IsType<FallbackVariant>(compiled.FallbackVariant).Code;

        Assert.Matches(WorkGroupFunctionRegex(), compiled.SourceCode);
        Assert.DoesNotMatch(WorkGroupFunctionRegex(), fallback.SourceCode);
        foreach (var code in new[] { compiled.SourceCode, fallback.SourceCode })
        {
            Assert.Contains("ILGPU_SUB_GROUP_EXCLUSIVE_POPCOUNT(", code);
            Assert.DoesNotContain("shuffle_up(", code);
            Assert.DoesNotContain("sub_group_reduce_add(1)", code);
        }
    }

    /// <summary>
    /// The fallback variant leaves the code of the kernel unchanged: the kernel
    /// is the same with fallback variants turned off, which compiles none.
    /// </summary>
    [Theory]
    [MemberData(nameof(FallbackCases))]
    public void FallbackVariant_KeepsTheCodeOfTheKernel(string kernelName, string target)
    {
        var withVariant = Generate(kernelName, target);
        var withoutVariant = Generate(
            kernelName,
            target,
            new CompilationProperties { EnableFallbackVariants = false });
        Assert.NotNull(withVariant.FallbackVariant);
        Assert.Null(withoutVariant.FallbackVariant);
        Assert.Equal(
            NormalizeIds(withoutVariant.SourceCode),
            NormalizeIds(withVariant.SourceCode));
        Assert.Equal(
            withoutVariant.MaxNumThreadsPerGroup,
            withVariant.MaxNumThreadsPerGroup);
    }

    /// <summary>
    /// Kernels without native work-group functions get no fallback variant:
    /// implicitly grouped kernels (generic lowering), a reduction without a native
    /// operation, and kernels for OpenCL C 1.2, which has no work-group functions.
    /// </summary>
    [Theory]
    [InlineData(nameof(FallbackKernels.ImplicitAllReduceAddInt), "source")]
    [InlineData(nameof(FallbackKernels.ImplicitAllReduceAddInt), "intel")]
    [InlineData(nameof(FallbackKernels.AllReduceMulInt), "intel")]
    [InlineData(nameof(FallbackKernels.AllReduceMulInt), "amd")]
    [InlineData(nameof(FallbackKernels.AllReduceAddInt), "cl12")]
    [InlineData(nameof(FallbackKernels.RadixSortInt), "cl12")]
    public void KernelsWithoutNativeGroupCollectives_GetNoFallback(
        string kernelName,
        string target)
    {
        var compiled = Generate(kernelName, target);
        Assert.Null(compiled.FallbackVariant);
    }

    /// <summary>
    /// A backend that counts how often it generates code.
    /// </summary>
    private sealed class CountingBackend() : OpenCLBackend(2, 0)
    {
        public int NumGeneratedModules { get; private set; }

        protected override CodeGenerationResult GenerateCode(
            ILGPUC.IR.ModuleValues.Module module,
            EntryPointLaunch launch)
        {
            ++NumGeneratedModules;
            return base.GenerateCode(module, launch);
        }
    }

    /// <summary>
    /// A kernel with a native group broadcast or a native group reduction gets a
    /// fallback variant, as the fallback lowers the broadcasts as well, so its
    /// code is generated twice, once with the native work-group functions and once
    /// for the variant.
    /// </summary>
    [Theory]
    [InlineData(nameof(FallbackKernels.GroupedBroadcastInt), 2)]
    [InlineData(nameof(FallbackKernels.GroupedBroadcastAllReduceInt), 2)]
    [InlineData(nameof(FallbackKernels.AllReduceAddInt), 2)]
    public void FallbackVariant_IsGeneratedForEveryNativeCollective(
        string kernelName,
        int expectedNumGeneratedModules)
    {
        var properties = new CompilationProperties
        {
            EnableSingleWarpVariants = false,
        };
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var module = helper.CompileToModule(GetKernel(kernelName), properties);
        module = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);
        var backend = new CountingBackend();
        var compiled = backend.GenerateCode(properties, helper.TypeManager, module);
        Assert.Equal(expectedNumGeneratedModules, backend.NumGeneratedModules);
        Assert.Equal(
            expectedNumGeneratedModules == 2,
            compiled.FallbackVariant is not null);
    }

    /// <summary>
    /// Fallback variants are on by default, and the switch turns them off.
    /// </summary>
    [Theory]
    [InlineData(new string[0], true)]
    [InlineData(new[] { "--fallback-variants", "false" }, false)]
    [InlineData(new[] { "--fallback-variants", "true" }, true)]
    public void FallbackVariantsSwitch_TurnsThemOff(string[] args, bool expected)
    {
        Assert.True(new CompilationProperties().EnableFallbackVariants);

        var command = new Command("compile");
        var options = new Program.CompilationPropertiesOptions(command);
        var result = command.Parse(args);

        Assert.Empty(result.Errors);
        Assert.Equal(expected, options.GetProperties(result).EnableFallbackVariants);
    }

    /// <summary>
    /// The compiled kernel class returns the fallback variant, a nested class with
    /// its own id, name and code, which requires the sub-groups of the generic
    /// lowering but not the work-group collective functions; the kernel class
    /// requires them.
    /// </summary>
    [Fact]
    public void CompiledKernelClass_HasTheFallbackVariant()
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var (compiled, wrapper) = helper.GenerateLauncher(
            GetKernel(nameof(FallbackKernels.AllReduceAddInt)),
            BackendType.OpenCL);
        output.WriteLine(wrapper);
        Assert.NotNull(compiled.FallbackVariant);
        Assert.Contains(
            "public override CompiledKernel? FallbackVariant => Fallback.Instance;",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "internal sealed class Fallback : CLCompiledKernel",
            wrapper,
            StringComparison.Ordinal);
        Assert.Matches(
            @"DisplayName => ""\w*AllReduceAddInt\w* \(fallback\)"";",
            wrapper);
        // The kernel, its single-warp variant of the Intel sub-group size and its
        // fallback variant
        Assert.Equal(3, GuidRegex().Matches(wrapper).Count);

        // The capabilities of the kernel precede the nested classes
        var parts = wrapper.Split("internal sealed class Fallback");
        Assert.Equal(2, parts.Length);
        var kernelPart = parts[0].Split("internal sealed class SingleWarp");
        Assert.Equal(2, kernelPart.Length);
        Assert.Contains(
            "WorkGroupCollectives = true",
            kernelPart[0],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "SubGroups = true",
            kernelPart[0],
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "WorkGroupCollectives = true",
            parts[1],
            StringComparison.Ordinal);
        Assert.Contains("SubGroups = true", parts[1], StringComparison.Ordinal);

        // The launcher launches the kernel, whose slot holds the variant on
        // devices without the work-group functions
        Assert.DoesNotContain("Fallback.Instance,", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// Devices of OpenCL 3.0 without the work-group collective functions, but with
    /// sub-groups, cannot run the kernel but its fallback variant; devices with
    /// them run both, and devices without sub-groups neither. The compiled
    /// classes are built with Roslyn and checked against fake device
    /// capabilities.
    /// </summary>
    [Fact]
    public void FallbackVariant_RunsOnDevicesWithoutWorkGroupCollectives()
    {
        var kernel = CreateCompiledKernel(nameof(FallbackKernels.AllReduceAddScalar));
        var fallback = Assert.IsAssignableFrom<CLCompiledKernel>(kernel.FallbackVariant);
        Assert.Same(fallback, kernel.FallbackVariant);
        Assert.Equal($"{kernel.DisplayName} (fallback)", fallback.DisplayName);
        Assert.NotEqual(kernel.Guid, fallback.Guid);
        Assert.Equal(kernel.CVersion, fallback.CVersion);
        Assert.Matches(WorkGroupFunctionRegex(), kernel.GetSourceAsString());
        Assert.DoesNotMatch(WorkGroupFunctionRegex(), fallback.GetSourceAsString());
        Assert.Null(fallback.FallbackVariant);
        Assert.True(fallback.DependsOnSubGroupSize);

        var withoutWorkGroupCollectives = new CLAcceleratorCapabilities
        {
            CVersion = kernel.CVersion,
            Float16 = true,
            Float64 = true,
            GenericAddressSpace = true,
            Int64Atomics = true,
            SubGroups = true,
            SubGroupShuffles = true,
            WorkGroupCollectives = false,
        };
        var withWorkGroupCollectives = withoutWorkGroupCollectives with
        {
            WorkGroupCollectives = true,
        };
        var withoutSubGroups = withoutWorkGroupCollectives with
        {
            SubGroups = false,
        };

        var device = withoutWorkGroupCollectives;
        Assert.False(device.IsCompatible(kernel.RequiredCapabilities));
        Assert.Contains(
            nameof(CLAcceleratorCapabilities.WorkGroupCollectives),
            Assert.Throws<CapabilityNotSupportedException>(
                () => withoutWorkGroupCollectives.CheckCompatibility(
                    kernel.RequiredCapabilities)).Message,
            StringComparison.Ordinal);
        Assert.True(device.IsCompatible(fallback.RequiredCapabilities));
        Assert.True(withWorkGroupCollectives.IsCompatible(kernel.RequiredCapabilities));
        Assert.True(withWorkGroupCollectives.IsCompatible(fallback.RequiredCapabilities));
        Assert.False(withoutSubGroups.IsCompatible(fallback.RequiredCapabilities));
    }

    /// <summary>
    /// Builds the compiled kernel class of the given kernel without views for the
    /// Intel target with Roslyn and creates an instance.
    /// </summary>
    private CLCompiledKernel CreateCompiledKernel(string kernelName)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var (_, wrapper) = helper.GenerateLauncher(
            GetKernel(kernelName),
            BackendType.OpenCL);
        output.WriteLine(wrapper);
        var compilation = RoslynCompiler.CreateCompilation(
            [wrapper],
            $"FallbackKernel{kernelName}",
            OutputKind.DynamicallyLinkedLibrary);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var kernelType = Assert.Single(
            assembly.GetTypes(),
            type => typeof(CLCompiledKernel).IsAssignableFrom(type) && !type.IsNested);
        return (CLCompiledKernel)Activator.CreateInstance(kernelType)!;
    }

    /// <summary>
    /// The fallback variants compile with the OpenCL compiler.
    /// </summary>
    [SkippableTheory]
    [InlineData(nameof(FallbackKernels.AllReduceAddInt))]
    [InlineData(nameof(FallbackKernels.ReduceMinUInt))]
    [InlineData(nameof(FallbackKernels.InclusiveScanMaxLong))]
    [InlineData(nameof(FallbackKernels.ExclusiveScanAddFloat))]
    [InlineData(nameof(FallbackKernels.RadixSortInt))]
    [InlineData(nameof(FallbackKernels.AllReduceAddScalar))]
    [Trait("Backend", "OpenCL")]
    public async Task FallbackVariant_CompilesNatively(string kernelName)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(BackendType.OpenCL),
            "Native compiler for OpenCL is not available");

        using var helper = new CompilationHelper(BackendType.OpenCL);
        var result = await helper.CompileFallbackVariantToNativeAsync(
            GetKernel(kernelName),
            BackendType.OpenCL,
            EntryPointLaunch.Grouped(false));

        Assert.NotNull(result);
        Assert.True(
            result!.Success,
            $"Native compilation failed: {result.StdErr}");
    }
}

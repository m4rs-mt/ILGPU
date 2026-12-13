// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLSubGroupSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Compilers;
using ILGPUC.Frontend;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using System;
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
/// Checks of the sub-group handling of the OpenCL targets in the generated OpenCL C
/// source and compiled kernel classes. The Intel and AMD targets fold the warp
/// dimension to 16, 64 and 32 at compile time, the generic target leaves the
/// sub-group size to the driver.
/// </summary>
public sealed partial class OpenCLSubGroupSourceTests(ITestOutputHelper output)
{
    #region Kernels

    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry
    private static class Kernels
    {
        public static void ShuffleKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.ShuffleDown(index.X, 1) + Warp.ShuffleUp(index.X, 2);
        }

        public static void ReduceKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.Reduce(data[index], (a, b) => a + b);
        }

        public static void RotateKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.Shuffle(index.X, (Warp.LaneIndex + 1) % Warp.Dimension);
        }

        public static void WarpBarrierKernel(Index1D index, int value)
        {
            if (index.X < value)
                Warp.Barrier();
        }

        public static void LaneIndexKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.LaneIndex;
        }

        public static void WarpVoteKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.BarrierAnd(data[index] > 0) ? 1 : 0;
        }

        public static void GroupReduceKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.Reduce(data[index], 0, (a, b) => a + b);
        }

        public static void GroupScanKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.ExclusiveScan(data[index], 0, (a, b) => a + b);
        }

        public static void WarpShuffleBarrierKernel(Index1D index, int value)
        {
            if (Warp.ShuffleDown(value, 1) == index.X)
                Warp.Barrier();
        }

        public static void GroupVoteKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Group.Barrier();
            data[index] = Group.BarrierAnd(data[index] > 0) ? 1 : 0;
        }

        public static void WarpDimensionKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.Dimension;
        }

        public static void AddKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = data[index] + 1;
        }
    }

    /// <summary>
    /// Kernels with the four shuffles of one value type each: by lane, by xor, up
    /// and down.
    /// </summary>
    private static class ShuffleKernels
    {
        private static void ShuffleAll<T>(
            Index1D index,
            ArrayView1D<T, Stride1D.Dense> data,
            int offset)
            where T : unmanaged
        {
            var value = data[index];
            data[index * 4] = Warp.Shuffle(value, offset);
            data[index * 4 + 1] = Warp.ShuffleXor(value, offset);
            data[index * 4 + 2] = Warp.ShuffleUp(value, offset);
            data[index * 4 + 3] = Warp.ShuffleDown(value, offset);
        }

        public static void ShuffleSByte(
            Index1D index,
            ArrayView1D<sbyte, Stride1D.Dense> data,
            int offset) => ShuffleAll(index, data, offset);

        public static void ShuffleUInt16(
            Index1D index,
            ArrayView1D<ushort, Stride1D.Dense> data,
            int offset) => ShuffleAll(index, data, offset);

        public static void ShuffleInt32(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int offset) => ShuffleAll(index, data, offset);

        public static void ShuffleUInt32(
            Index1D index,
            ArrayView1D<uint, Stride1D.Dense> data,
            int offset) => ShuffleAll(index, data, offset);

        public static void ShuffleInt64(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            int offset) => ShuffleAll(index, data, offset);

        public static void ShuffleUInt64(
            Index1D index,
            ArrayView1D<ulong, Stride1D.Dense> data,
            int offset) => ShuffleAll(index, data, offset);

        public static void ShuffleHalf(
            Index1D index,
            ArrayView1D<Half, Stride1D.Dense> data,
            int offset) => ShuffleAll(index, data, offset);

        public static void ShuffleFloat(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data,
            int offset) => ShuffleAll(index, data, offset);

        public static void ShuffleDouble(
            Index1D index,
            ArrayView1D<double, Stride1D.Dense> data,
            int offset) => ShuffleAll(index, data, offset);
    }

    /// <summary>
    /// The names of the <see cref="ShuffleKernels"/>.
    /// </summary>
    public static TheoryData<string> ShuffleKernelNames()
    {
        var data = new TheoryData<string>();
        foreach (var method in typeof(ShuffleKernels).GetMethods(
            BindingFlags.Public | BindingFlags.Static))
        {
            data.Add(method.Name);
        }
        return data;
    }

    /// <summary>
    /// The OpenCL targets: the Intel target (16 lanes), the AMD targets (64 and 32
    /// lanes) and the generic target (the driver picks).
    /// </summary>
    public enum Target
    {
        Intel,
        Amd,
        Amd32,
        Generic,
    }

    private static Backend CreateBackend(Target target, bool workGroupFunctions = true)
    {
        // OpenCL C 1.2 has no work-group reductions and scans: group collectives
        // are lowered to sub-group functions
        var (major, minor) = workGroupFunctions ? (2, 0) : (1, 2);
        return target switch
        {
            Target.Intel => OpenCLTargets.CreateBackend(
                OpenCLTargets.Intel, major, minor),
            Target.Amd => OpenCLTargets.CreateBackend(
                OpenCLTargets.Amd, major, minor),
            Target.Amd32 => OpenCLTargets.CreateBackend(
                OpenCLTargets.Amd32, major, minor),
            _ => OpenCLTargets.CreateBackend(
                OpenCLTargets.Source, major, minor),
        };
    }

    /// <summary>
    /// Generates the OpenCL C source, the warp operations and the compiled kernel
    /// class of the given kernel for the given target.
    /// </summary>
    private (string Source, WarpUsage Usage, string Wrapper) Generate(
        string kernelName,
        Target target,
        bool workGroupFunctions = true)
    {
        var (compiled, wrapper) = GenerateKernel(
            kernelName,
            target,
            workGroupFunctions);
        return (compiled.SourceCode, compiled.WarpUsage, wrapper);
    }

    /// <summary>
    /// Generates the code and the compiled kernel class of the given kernel of
    /// <see cref="Kernels"/> or <see cref="ShuffleKernels"/> for the given target.
    /// </summary>
    private (CodeGenerationResult Compiled, string Wrapper) GenerateKernel(
        string kernelName,
        Target target,
        bool workGroupFunctions = true)
    {
        const BindingFlags Flags = BindingFlags.Public | BindingFlags.Static;
        var kernel = typeof(Kernels).GetMethod(kernelName, Flags) ??
            typeof(ShuffleKernels).GetMethod(kernelName, Flags)!;
        var properties = new CompilationProperties();
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var module = helper.CompileToModule(kernel, properties, BackendType.OpenCL);
        var optimized = properties.OptimizationLevel.CreateTransformer().Apply(
            properties,
            helper.TypeManager,
            module);

        var backend = CreateBackend(target, workGroupFunctions);
        var compiled = backend.GenerateCode(properties, helper.TypeManager, optimized);
        using var generator = new CompiledKernelGenerator(
            backend.CreateCompiledKernelEmitter(),
            backend.CreateLauncherEmitter(),
            optimized,
            compiled,
            Guid.NewGuid());
        var wrapper = generator.Generate().SourceCode;
        output.WriteLine($"// {target} {kernelName}: {compiled.WarpUsage}");
        output.WriteLine(compiled.SourceCode);
        return (compiled, wrapper);
    }

    /// <summary>
    /// Every sub-group function of the OpenCL C built-ins and of
    /// cl_intel_subgroups, which the generated code calls for warp operations,
    /// and the SPIR-V control barrier that the AMD targets call as the warp
    /// barrier.
    /// </summary>
    [GeneratedRegex(
        @"\b(intel_)?sub_group_\w+\s*\(|\bget_(max_)?sub_group_\w+\s*\(|" +
        @"\b__spirv_ControlBarrier\s*\(")]
    private static partial Regex SubGroupFunctionRegex();

    /// <summary>
    /// The built-in that returns the largest sub-group of the kernel, which the
    /// OpenCL code generator emits for the warp dimension.
    /// </summary>
    [GeneratedRegex(@"\bget_max_sub_group_size\s*\(\s*\)")]
    private static partial Regex SubGroupSizeRegex();

    /// <summary>
    /// The shuffle functions of cl_khr_subgroup_shuffle,
    /// cl_khr_subgroup_shuffle_relative and cl_intel_subgroups.
    /// </summary>
    [GeneratedRegex(@"\b(intel_)?sub_group_shuffle\w*\s*\(")]
    private static partial Regex ShuffleFunctionRegex();

    #endregion

    private const string RequiredSubGroupSizeAttribute =
        "__attribute__((intel_reqd_sub_group_size(16)))";

    /// <summary>
    /// The backend reads the warp operations of a kernel from the values that the
    /// code generator emits as sub-group functions. The Intel and AMD targets fold
    /// the warp dimension to a constant, the generic target asks the device.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Intel, 3)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd, 3)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd32, 3)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Generic, 3)]
    [InlineData(nameof(Kernels.RotateKernel), Target.Intel, 3)]
    [InlineData(nameof(Kernels.ReduceKernel), Target.Intel, 1)]
    [InlineData(nameof(Kernels.ReduceKernel), Target.Amd, 1)]
    [InlineData(nameof(Kernels.WarpBarrierKernel), Target.Intel, 1)]
    [InlineData(nameof(Kernels.LaneIndexKernel), Target.Amd, 1)]
    [InlineData(nameof(Kernels.WarpVoteKernel), Target.Intel, 1)]
    [InlineData(nameof(Kernels.GroupReduceKernel), Target.Intel, 1)]
    [InlineData(nameof(Kernels.GroupReduceKernel), Target.Generic, 1)]
    [InlineData(nameof(Kernels.GroupScanKernel), Target.Intel, 1)]
    [InlineData(nameof(Kernels.WarpDimensionKernel), Target.Generic, 1)]
    [InlineData(nameof(Kernels.WarpDimensionKernel), Target.Intel, 0)]
    [InlineData(nameof(Kernels.WarpDimensionKernel), Target.Amd, 0)]
    [InlineData(nameof(Kernels.WarpDimensionKernel), Target.Amd32, 0)]
    [InlineData(nameof(Kernels.GroupVoteKernel), Target.Intel, 1)]
    [InlineData(nameof(Kernels.AddKernel), Target.Intel, 0)]
    [InlineData(nameof(Kernels.AddKernel), Target.Generic, 0)]
    public void WarpUsage_NamesTheEmittedSubGroupFunctions(
        string kernelName,
        Target target,
        int expected)
    {
        var (source, usage, _) = Generate(kernelName, target);
        Assert.Equal((WarpUsage)expected, usage);
        Assert.Equal(usage != WarpUsage.None, SubGroupFunctionRegex().IsMatch(source));
    }

    /// <summary>
    /// The AMD targets, which clang compiles to SPIR-V, call the SPIR-V control
    /// barrier for the warp barrier (execution and memory scope Subgroup,
    /// semantics AcquireRelease | WorkgroupMemory | CrossWorkgroupMemory = 0x308),
    /// declare it overloadable so that clang mangles it, and do not call
    /// <c>sub_group_barrier</c>, which the SPIR-V backend of clang 20 and newer
    /// leaves unresolved.
    /// </summary>
    [Theory]
    [InlineData(Target.Amd)]
    [InlineData(Target.Amd32)]
    public void WarpBarrier_AmdCallsTheSpirVControlBarrier(Target target)
    {
        var (source, _, _) = Generate(nameof(Kernels.WarpBarrierKernel), target);
        Assert.Contains("__spirv_ControlBarrier(3, 3, 0x308);", source);
        Assert.Single(
            Regex.Matches(source, Regex.Escape(
                "void __attribute__((overloadable)) " +
                "__spirv_ControlBarrier(int, int, int);")));
        Assert.DoesNotContain("sub_group_barrier", source);
    }

    /// <summary>
    /// The AMD targets declare the SPIR-V control barrier only in kernels that
    /// call it.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.AddKernel), Target.Amd)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd)]
    public void SpirVControlBarrier_IsDeclaredOnlyWhenUsed(
        string kernelName,
        Target target)
    {
        var (source, _, _) = Generate(kernelName, target);
        Assert.DoesNotContain("__spirv_ControlBarrier", source);
    }

    /// <summary>
    /// The Intel target (ocloc) and the generic target (the driver) keep
    /// <c>sub_group_barrier</c> and declare no SPIR-V built-in.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel)]
    [InlineData(Target.Generic)]
    public void WarpBarrier_OtherTargetsCallSubGroupBarrier(Target target)
    {
        var (source, _, _) = Generate(nameof(Kernels.WarpBarrierKernel), target);
        Assert.Contains(
            "sub_group_barrier(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE);",
            source);
        Assert.DoesNotContain("__spirv", source);
    }

    /// <summary>
    /// Generates the code of a registered kernel for the given target.
    /// </summary>
    private static CodeGenerationResult Generate(
        CompilationHelper helper,
        MethodInfo kernel,
        CompilationProperties properties,
        Target target) =>
        AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(
                kernel,
                properties,
                BackendType.OpenCL,
                null,
                out var failedMethods);
            var optimized = properties.OptimizationLevel.CreateTransformer()
                .Apply(properties, helper.TypeManager, module);
            FailedMethodVerifier.Verify(optimized, failedMethods);
            return CreateBackend(target).GenerateCode(
                properties,
                helper.TypeManager,
                optimized);
        });

    /// <summary>
    /// The Intel compilers pick the sub-group size of each kernel (8, 16 or 32
    /// lanes) unless the kernel requires one, but the Intel target compiles the
    /// kernels for sub-groups of 16 lanes: kernels using sub-groups require them.
    /// OpenCL C front ends parse the attribute without the
    /// cl_intel_required_subgroup_size macro, which some do not define, so the
    /// attribute is not conditional.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.ShuffleKernel))]
    [InlineData(nameof(Kernels.ReduceKernel))]
    [InlineData(nameof(Kernels.RotateKernel))]
    [InlineData(nameof(Kernels.LaneIndexKernel))]
    public void IntelSubGroupKernels_RequireTheirSubGroupSize(string kernelName) =>
        AssertRequiresSubGroupSize(kernelName, workGroupFunctions: true);

    /// <summary>
    /// Without the work-group functions of OpenCL C 2.0, group reductions and scans
    /// are lowered to sub-group functions, whose kernels require the sub-group size
    /// as well.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.GroupReduceKernel))]
    [InlineData(nameof(Kernels.GroupScanKernel))]
    public void IntelGroupCollectivesWithoutWorkGroupFunctions_RequireTheirSubGroupSize(
        string kernelName) =>
        AssertRequiresSubGroupSize(kernelName, workGroupFunctions: false);

    private void AssertRequiresSubGroupSize(string kernelName, bool workGroupFunctions)
    {
        var (source, _, _) = Generate(kernelName, Target.Intel, workGroupFunctions);
        Assert.Matches(SubGroupFunctionRegex(), source);
        Assert.Matches(
            $"(?m)^{Regex.Escape(RequiredSubGroupSizeAttribute)} " +
            "__kernel void \\w+\\(",
            source);
        Assert.Single(Regex.Matches(source, Regex.Escape(RequiredSubGroupSizeAttribute)));
        Assert.DoesNotContain(
            "cl_intel_required_subgroup_size",
            source,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The entry-point qualifier is owned by the language configuration, which
    /// adds the sub-group size request to it only if it is asked to.
    /// </summary>
    [Fact]
    public void LanguageConfiguration_OwnsTheSubGroupSizeRequestOfTheEntryPoint()
    {
        var plain = new CLLanguageConfiguration(CLVendor.Intel, CLCVersion.CL20);
        Assert.Equal("__kernel", plain.KernelAttribute);
        Assert.Null(plain.RequiredSubGroupSize);

        var requiring = plain.WithRequiredSubGroupSize(16);
        Assert.Equal(16, requiring.RequiredSubGroupSize);
        Assert.Equal(
            RequiredSubGroupSizeAttribute + " __kernel",
            requiring.KernelAttribute);
        Assert.Equal("__kernel", plain.KernelAttribute);
    }

    /// <summary>
    /// The Intel target folds the warp dimension to 16, which the generic target
    /// leaves to the sub-group size of the device.
    /// </summary>
    [Fact]
    public void IntelTarget_FoldsTheWarpDimension()
    {
        var (intel, _, _) = Generate(nameof(Kernels.RotateKernel), Target.Intel);
        var (generic, _, _) = Generate(nameof(Kernels.RotateKernel), Target.Generic);
        Assert.DoesNotMatch(SubGroupSizeRegex(), intel);
        Assert.Matches(SubGroupSizeRegex(), generic);
    }

    /// <summary>
    /// The AMD targets fold the warp dimension to their wavefront size.
    /// </summary>
    [Theory]
    [InlineData(Target.Amd, 64)]
    [InlineData(Target.Amd32, 32)]
    public void AmdTargets_FoldTheWarpDimensionToTheirWavefrontSize(
        Target target,
        int wavefrontSize)
    {
        var (source, _, _) = Generate(nameof(Kernels.WarpDimensionKernel), target);
        Assert.DoesNotMatch(SubGroupSizeRegex(), source);
        // The kernel stores the folded constant to its output element
        Assert.Matches($@"\*\(\w+ \+ \w+\) = {wavefrontSize};", source);
        Assert.Equal(wavefrontSize, CreateBackend(target).CurrentWarpSize);
    }

    /// <summary>
    /// Kernels without sub-group functions do not depend on the sub-group size and
    /// keep the choice of the compiler, including kernels that read the folded warp
    /// dimension, and the AMD and generic targets do not use the Intel attribute.
    /// Implicitly grouped kernels lower their group reductions and votes to
    /// sub-group functions instead.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.AddKernel), Target.Intel)]
    [InlineData(nameof(Kernels.WarpDimensionKernel), Target.Intel)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd32)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Generic)]
    public void OtherKernels_DoNotRequireASubGroupSize(string kernelName, Target target)
    {
        var (source, _, _) = Generate(kernelName, target);
        Assert.DoesNotContain("intel_reqd_sub_group_size", source);
        Assert.DoesNotContain("cl_intel_required_subgroup_size", source);
    }

    /// <summary>
    /// The compiled kernel classes of kernels using sub-groups tell the accelerator
    /// the sub-group size the kernel was compiled for (Intel and AMD targets) or the
    /// smallest one it supports (generic target), which it checks when it loads them,
    /// and whether the kernel requests it from the compiler (Intel target).
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Intel,
        "public override int RequiredSubGroupSize => 16;", true)]
    [InlineData(nameof(Kernels.ReduceKernel), Target.Intel,
        "public override int RequiredSubGroupSize => 16;", true)]
    [InlineData(nameof(Kernels.LaneIndexKernel), Target.Intel,
        "public override int RequiredSubGroupSize => 16;", true)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd,
        "public override int RequiredSubGroupSize => 64;", false)]
    [InlineData(nameof(Kernels.LaneIndexKernel), Target.Amd,
        "public override int RequiredSubGroupSize => 64;", false)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd32,
        "public override int RequiredSubGroupSize => 32;", false)]
    [InlineData(nameof(Kernels.GroupReduceKernel), Target.Amd32,
        "public override int RequiredSubGroupSize => 32;", false)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Generic,
        "public override int MinSubGroupSize => 8;", false)]
    [InlineData(nameof(Kernels.WarpDimensionKernel), Target.Generic,
        "public override int MinSubGroupSize => 8;", false)]
    public void SubGroupKernelClasses_DeclareTheirSubGroupSize(
        string kernelName,
        Target target,
        string declaration,
        bool pins)
    {
        var (_, _, wrapper) = Generate(kernelName, target);
        Assert.Contains("SubGroups = true", wrapper, StringComparison.Ordinal);
        Assert.Contains(declaration, wrapper, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(wrapper, @"\bint (Required|Min)SubGroupSize\b"));
        Assert.Equal(
            pins,
            wrapper.Contains(
                "public override bool PinsSubGroupSize => true;",
                StringComparison.Ordinal));
    }

    /// <summary>
    /// The AMD and generic targets use the Khronos shuffles, which need
    /// cl_khr_subgroup_shuffle and cl_khr_subgroup_shuffle_relative beyond
    /// cl_khr_subgroups: their shuffle kernels, including group scans lowered to
    /// shuffles, require both. Their other sub-group functions and the Intel
    /// shuffles of the Intel target do not.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd, true)]
    [InlineData(nameof(Kernels.RotateKernel), Target.Amd, true)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd32, true)]
    [InlineData(nameof(Kernels.ReduceKernel), Target.Amd32, false)]
    [InlineData(nameof(Kernels.ReduceKernel), Target.Amd, false)]
    [InlineData(nameof(Kernels.LaneIndexKernel), Target.Amd, false)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Generic, true)]
    [InlineData(nameof(Kernels.RotateKernel), Target.Generic, true)]
    [InlineData(nameof(Kernels.GroupScanKernel), Target.Generic, false)]
    [InlineData(nameof(Kernels.ReduceKernel), Target.Generic, false)]
    [InlineData(nameof(Kernels.WarpDimensionKernel), Target.Generic, false)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Intel, false)]
    [InlineData(nameof(Kernels.GroupScanKernel), Target.Intel, false)]
    public void ShuffleKernelClasses_RequireTheShufflesOfTheirTarget(
        string kernelName,
        Target target,
        bool requiresShuffles)
    {
        var (source, _, wrapper) = Generate(kernelName, target);
        Assert.Equal(
            requiresShuffles,
            Regex.IsMatch(source, @"\bsub_group_shuffle(_up|_down|_xor)?\("));
        Assert.Equal(
            requiresShuffles,
            Regex.IsMatch(wrapper, @"\bSubGroupShuffles = true"));
    }

    /// <summary>
    /// The Intel target uses the Intel shuffles, which need cl_intel_subgroups
    /// beyond cl_khr_subgroups and which devices of other vendors do not provide:
    /// its shuffle kernels require it. Its other sub-group functions, including the
    /// sub-group scans and reductions that group scans are lowered to, and the
    /// Khronos shuffles of the AMD and generic targets do not.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Intel, true)]
    [InlineData(nameof(Kernels.RotateKernel), Target.Intel, true)]
    [InlineData(nameof(Kernels.GroupScanKernel), Target.Intel, false)]
    [InlineData(nameof(Kernels.ReduceKernel), Target.Intel, false)]
    [InlineData(nameof(Kernels.LaneIndexKernel), Target.Intel, false)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Generic, false)]
    [InlineData(nameof(Kernels.RotateKernel), Target.Generic, false)]
    [InlineData(nameof(Kernels.GroupScanKernel), Target.Generic, false)]
    [InlineData(nameof(Kernels.ShuffleKernel), Target.Amd, false)]
    [InlineData(nameof(Kernels.GroupScanKernel), Target.Amd, false)]
    public void IntelShuffleKernelClasses_RequireTheIntelSubGroupExtension(
        string kernelName,
        Target target,
        bool requiresIntelShuffles)
    {
        var (source, _, wrapper) = Generate(kernelName, target);
        Assert.Equal(
            requiresIntelShuffles,
            Regex.IsMatch(source, @"\bintel_sub_group_shuffle(_up|_down|_xor)?\("));
        Assert.Equal(
            requiresIntelShuffles,
            wrapper.Contains("IntelSubGroupShuffles = true", StringComparison.Ordinal));
    }

    /// <summary>
    /// The generic target emits every shuffle as the Khronos function of its kind,
    /// with the value and the lane, mask or delta, for every value type: the Khronos
    /// extensions have int, long, half, float and double overloads, and values of
    /// smaller integer types are widened to int before they are shuffled, unsigned
    /// ones with zeros. The lane of a generic shuffle is the lane of the work-item
    /// itself if it is not below the maximum sub-group size. The Intel target keeps
    /// the Intel shuffles, whose relative forms take the value twice.
    /// </summary>
    [Theory]
    [MemberData(nameof(ShuffleKernelNames))]
    public void GenericTarget_EmitsTheKhronosShuffles(string kernelName)
    {
        var (generic, usage, wrapper) = Generate(kernelName, Target.Generic);
        Assert.Equal(WarpUsage.Operations | WarpUsage.Shuffles, usage);
        Assert.DoesNotContain("intel_", generic, StringComparison.Ordinal);
        Assert.Contains(
            "#pragma OPENCL EXTENSION cl_khr_subgroup_shuffle : enable",
            generic,
            StringComparison.Ordinal);
        Assert.DoesNotContain("cl_intel_subgroups", generic, StringComparison.Ordinal);

        // The relative shuffles are an extension of their own, which the AMD target
        // enables as well, and the Intel target neither
        var (amd, _, _) = Generate(kernelName, Target.Amd);
        foreach (var source in new[] { generic, amd })
        {
            Assert.Contains(
                "#pragma OPENCL EXTENSION cl_khr_subgroup_shuffle_relative : enable",
                source,
                StringComparison.Ordinal);
        }
        Assert.Matches(
            @"\bsub_group_shuffle\((\(int\)(\(u(short|char)\))?)?[^(),]+, " +
                @"\(uint\)(\w+) < " +
                @"\(uint\)\(int\)get_max_sub_group_size\(\) \? \4 : " +
                @"\(int\)get_sub_group_local_id\(\)\)",
            generic);
        foreach (var suffix in new[] { "_xor", "_up", "_down" })
        {
            Assert.Matches(
                $@"\bsub_group_shuffle{suffix}\((\(int\))?[^(),]+, [^(),]+\)",
                generic);
        }
        Assert.Contains("SubGroupShuffles = true", wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("IntelSubGroupShuffles", wrapper, StringComparison.Ordinal);

        var (intel, _, _) = Generate(kernelName, Target.Intel);
        Assert.DoesNotMatch(@"\bsub_group_shuffle", intel);
        Assert.Matches(
            @"\bintel_sub_group_shuffle_down\(((\(int\))?[^(),]+), \1, ",
            intel);
        Assert.Matches(@"\bintel_sub_group_shuffle_xor\(", intel);
        Assert.DoesNotContain("cl_khr_subgroup_shuffle", intel, StringComparison.Ordinal);
    }

    /// <summary>
    /// The Khronos shuffles of the generic target compile with clang for SPIR-V,
    /// which is the compiler of the AMD targets and not that of Intel: the claim that
    /// the shuffles are vendor-neutral does not rest on ocloc alone. Skipped where
    /// the clang compiler is not available.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(ShuffleKernelNames))]
    [Trait("Backend", "OpenCL")]
    public async Task GenericTarget_KhronosShufflesCompileWithClang(string kernelName)
    {
        var manager = await CompilerManagerFactory.ResolveAsync(
            CompilationTarget.OpenCLAmd);
        var capabilities = await manager.GetCapabilitiesAsync(
            System.Threading.CancellationToken.None);
        Skip.IfNot(
            capabilities.Compilers.Any(
                compiler => compiler.Target == CompilationTarget.OpenCLAmd &&
                    compiler.Available),
            "The clang compiler for SPIR-V is not available");
        var (compiled, _) = GenerateKernel(kernelName, Target.Generic);
        var result = await new OpenCLAmdBackend(2, 0, OpenCLTargets.AmdWavefrontSize)
            .CompileSourceAsync(compiled, manager, new CompilationProperties());
        Assert.NotNull(result);
        Assert.True(result.Success, result.StdErr);
    }

    /// <summary>
    /// The Khronos shuffles of the generic target compile with ocloc for every value
    /// type. Skipped where the OpenCL compiler is not available.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(ShuffleKernelNames))]
    [Trait("Backend", "OpenCL")]
    public async Task GenericTarget_KhronosShufflesCompileWithOcloc(string kernelName)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(BackendType.OpenCL),
            "The OpenCL compiler is not available yet");
        var (compiled, _) = GenerateKernel(kernelName, Target.Generic);
        Assert.Matches(@"\bsub_group_shuffle_down\(", compiled.SourceCode);
        var manager = await CompilerManagerFactory.ResolveAsync(
            CompilationTarget.OpenCLIntel);
        // The generic backend embeds the source; ocloc compiles it as it compiles
        // the sources of the Intel target
        var result = await new OpenCLIntelBackend(2, 0)
            .CompileSourceAsync(compiled, manager, new CompilationProperties());
        Assert.NotNull(result);
        Assert.True(result.Success, result.StdErr);
    }

    /// <summary>
    /// The accelerator loads the shuffle kernels of the generic target on devices
    /// with the Khronos shuffle extensions, such as AMD devices, and skips them by
    /// their capabilities on devices with only cl_intel_subgroups instead of failing
    /// to build them.
    /// </summary>
    [Fact]
    public void GenericShuffleKernelClass_RequiresTheKhronosShuffleExtensions()
    {
        var kernel = CreateCompiledKernel(
            Target.Generic,
            nameof(Kernels.WarpShuffleBarrierKernel));
        var intelDevice = new CLAcceleratorCapabilities
        {
            CVersion = kernel.CVersion,
            GenericAddressSpace = true,
            SubGroups = true,
            IntelSubGroupShuffles = true,
        };
        var khronosDevice = intelDevice with
        {
            IntelSubGroupShuffles = false,
            SubGroupShuffles = true,
        };
        Assert.True(khronosDevice.IsCompatible(kernel.RequiredCapabilities));
        khronosDevice.CheckCompatibility(kernel.RequiredCapabilities);
        Assert.False(intelDevice.IsCompatible(kernel.RequiredCapabilities));
        Assert.Throws<CapabilityNotSupportedException>(
            () => intelDevice.CheckCompatibility(kernel.RequiredCapabilities));
    }

    /// <summary>
    /// The compiled kernel classes build against the runtime, and the accelerator
    /// checks of their sub-group size accept the size they were compiled for and
    /// reject the sizes a device may run them in otherwise.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel, 16, 8)]
    [InlineData(Target.Intel, 16, 32)]
    [InlineData(Target.Amd, 64, 32)]
    [InlineData(Target.Amd32, 32, 64)]
    [InlineData(Target.Generic, 8, 4)]
    [InlineData(Target.Generic, 32, 4)]
    public void SubGroupKernelClasses_CheckTheSubGroupSize(
        Target target,
        int supported,
        int rejected)
    {
        var kernel = CreateCompiledKernel(target);
        Assert.True(kernel.DependsOnSubGroupSize);
        Assert.Equal(target == Target.Intel, kernel.PinsSubGroupSize);
        kernel.VerifySubGroupSize(supported, target == Target.Intel ? 16 : null);
        var exception = Assert.Throws<CLSubGroupSizeException>(
            () => kernel.VerifySubGroupSize(rejected));
        Assert.Equal(kernel.KernelName, exception.KernelName);
        Assert.Equal(rejected, exception.DeviceSubGroupSize);
    }

    /// <summary>
    /// The Intel kernel class is rejected on a device without sub-groups of 16
    /// lanes, and if the driver did not keep the size the kernel requests.
    /// </summary>
    [Fact]
    public void IntelKernelClass_ChecksTheDeviceAndTheRequestedSize()
    {
        var kernel = CreateCompiledKernel(Target.Intel);
        kernel.VerifyDeviceSubGroupSizes([16, 32]);
        Assert.Equal(
            CLSubGroupSizeError.SizeNotSupportedByDevice,
            Assert.Throws<CLSubGroupSizeException>(
                () => kernel.VerifyDeviceSubGroupSizes([8, 32])).Error);
        Assert.Equal(
            CLSubGroupSizeError.RequestNotKept,
            Assert.Throws<CLSubGroupSizeException>(
                () => kernel.VerifySubGroupSize(16, 0)).Error);
    }

    /// <summary>
    /// Builds the compiled kernel class of a kernel using sub-groups for the given
    /// target with Roslyn and creates an instance.
    /// </summary>
    private CLCompiledKernel CreateCompiledKernel(
        Target target,
        string kernelName = nameof(Kernels.WarpBarrierKernel))
    {
        // A kernel without views: the classes of view arguments are emitted
        // separately from the compiled kernel class
        var (_, _, wrapper) = Generate(kernelName, target);
        var compilation = RoslynCompiler.CreateCompilation(
            [wrapper],
            $"SubGroupKernel{target}{kernelName}",
            OutputKind.DynamicallyLinkedLibrary);
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics));

        var assembly = Assembly.Load(stream.ToArray());
        var kernelType = Assert.Single(
            assembly.GetTypes(),
            type => typeof(CLCompiledKernel).IsAssignableFrom(type));
        return (CLCompiledKernel)Activator.CreateInstance(kernelType)!;
    }

    /// <summary>
    /// Kernels without sub-group functions load with every sub-group size.
    /// </summary>
    [Theory]
    [InlineData(Target.Intel)]
    [InlineData(Target.Amd)]
    [InlineData(Target.Amd32)]
    [InlineData(Target.Generic)]
    public void OtherKernelClasses_DoNotDeclareASubGroupSize(Target target)
    {
        var (_, _, wrapper) = Generate(nameof(Kernels.AddKernel), target);
        Assert.DoesNotContain("SubGroups = true", wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("SubGroupSize", wrapper, StringComparison.Ordinal);
        Assert.DoesNotContain("SubGroupShuffles", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// The check of every registered kernel. xUnit runs the cases of a class one
    /// after another, so the cases are split among shards that run in parallel.
    /// </summary>
    public abstract class EveryKernelTests(ITestOutputHelper output)
    {
        /// <summary>
        /// The warp operations agree with the sub-group functions of the generated
        /// source for every registered kernel and every OpenCL target.
        /// </summary>
        [SkippableTheory]
        [ShardedMemberData(
            nameof(KernelRegistry.AllKernelNames),
            MemberType = typeof(KernelRegistry))]
        public void WarpUsage_MatchesTheSubGroupFunctionsOfEveryKernel(string kernelName)
        {
            var unsupported = BackendCapabilities.GetUnsupported(
                BackendType.OpenCL,
                KernelRegistry.GetRequiredCapabilities(kernelName));
            Skip.If(
                unsupported != BackendCapability.None,
                $"OpenCL does not support: {unsupported}");

            var kernel = KernelRegistry.Resolve(kernelName);
            var properties = new CompilationProperties();
            using var helper = new CompilationHelper(BackendType.OpenCL);
            foreach (var target in Enum.GetValues<Target>())
            {
                CodeGenerationResult compiled;
                try
                {
                    compiled = Generate(helper, kernel, properties, target);
                }
                catch (NotSupportedException exception) when (target == Target.Generic)
                {
                    // Without a warp size, warp radix sorts and warp reductions of
                    // other operations than addition, minimum and maximum are not
                    // lowered yet
                    output.WriteLine($"{target}: {exception.Message}");
                    continue;
                }
                var source = compiled.SourceCode;
                var usage = compiled.WarpUsage;
                Assert.True(
                    (usage != WarpUsage.None) == SubGroupFunctionRegex().IsMatch(source),
                    $"{target}: warp usage {usage}, source:" +
                    $"{Environment.NewLine}{source}");
                Assert.True(
                    ((usage & WarpUsage.Shuffles) != 0) ==
                        ShuffleFunctionRegex().IsMatch(source),
                    $"{target}: warp usage {usage}, source:" +
                    $"{Environment.NewLine}{source}");
            }
        }
    }

    private const int NumShards = 8;

    /// <summary>Shard 0 of the cases of every registered kernel.</summary>
    [TestShard(0, NumShards)]
    public sealed class Shard00(ITestOutputHelper output)
        : EveryKernelTests(output) { }

    /// <summary>Shard 1 of the cases of every registered kernel.</summary>
    [TestShard(1, NumShards)]
    public sealed class Shard01(ITestOutputHelper output)
        : EveryKernelTests(output) { }

    /// <summary>Shard 2 of the cases of every registered kernel.</summary>
    [TestShard(2, NumShards)]
    public sealed class Shard02(ITestOutputHelper output)
        : EveryKernelTests(output) { }

    /// <summary>Shard 3 of the cases of every registered kernel.</summary>
    [TestShard(3, NumShards)]
    public sealed class Shard03(ITestOutputHelper output)
        : EveryKernelTests(output) { }

    /// <summary>Shard 4 of the cases of every registered kernel.</summary>
    [TestShard(4, NumShards)]
    public sealed class Shard04(ITestOutputHelper output)
        : EveryKernelTests(output) { }

    /// <summary>Shard 5 of the cases of every registered kernel.</summary>
    [TestShard(5, NumShards)]
    public sealed class Shard05(ITestOutputHelper output)
        : EveryKernelTests(output) { }

    /// <summary>Shard 6 of the cases of every registered kernel.</summary>
    [TestShard(6, NumShards)]
    public sealed class Shard06(ITestOutputHelper output)
        : EveryKernelTests(output) { }

    /// <summary>Shard 7 of the cases of every registered kernel.</summary>
    [TestShard(7, NumShards)]
    public sealed class Shard07(ITestOutputHelper output)
        : EveryKernelTests(output) { }
}

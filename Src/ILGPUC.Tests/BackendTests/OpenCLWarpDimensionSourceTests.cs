// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLWarpDimensionSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Compilers;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that <see cref="Warp.Dimension"/> is the maximum sub-group size on the
/// generic OpenCL target, whose sub-group size the driver picks: it is the same
/// in every warp of a group, as the warp size of CUDA is, and as the warp size
/// that the other OpenCL targets know at compile time is.
/// </summary>
public sealed class OpenCLWarpDimensionSourceTests
{
    /// <summary>
    /// Kernels that use the warp dimension. This class is outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace, so <see cref="KernelRegistry"/>
    /// does not enroll it in the backend test matrix.
    /// </summary>
    private static class WarpDimensionKernels
    {
        public static void WarpDimensionKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.Dimension;

        public static void WarpThreadIndexKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.Index * Warp.Dimension + Warp.LaneIndex;

        public static void WarpLastLaneKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.IsLastLane ? Warp.Mask : -1;

        public static void WarpGlobalIndexKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.GlobalIndex;

        public static void SharedMemoryPerWarpKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            var perWarp = Group.GetSharedMemoryPerWarp<int>();
            if (Warp.IsFirstLane)
                perWarp[Warp.Index] = Warp.Index;
            Group.Barrier();
            data[index] = perWarp.IntLength + perWarp[Warp.Index];
        }
    }

    public static TheoryData<string> Kernels => new()
    {
        nameof(WarpDimensionKernels.WarpDimensionKernel),
        nameof(WarpDimensionKernels.WarpThreadIndexKernel),
        nameof(WarpDimensionKernels.WarpLastLaneKernel),
        nameof(WarpDimensionKernels.WarpGlobalIndexKernel),
        nameof(WarpDimensionKernels.SharedMemoryPerWarpKernel),
    };

    private static MethodInfo GetKernel(string kernelName) =>
        typeof(WarpDimensionKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;

    /// <summary>
    /// Generates the code of the given kernel for the generic OpenCL target.
    /// </summary>
    private static CodeGenerationResult GenerateGeneric(string kernelName)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var properties = new CompilationProperties();
        return AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(GetKernel(kernelName), properties);
            module = properties.OptimizationLevel.CreateTransformer().Apply(
                properties,
                helper.TypeManager,
                module);
            return new OpenCLBackend(2, 0).GenerateCode(
                properties,
                helper.TypeManager,
                module);
        });
    }

    /// <summary>
    /// The size of the current sub-group is smaller in the last sub-group of a
    /// group whose size is not a multiple of the sub-group size, so the warp
    /// dimension is the maximum sub-group size of the kernel, which is the same
    /// in every sub-group of the group.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kernels))]
    public void GenericTarget_UsesMaxSubGroupSize(string kernelName)
    {
        var source = GenerateGeneric(kernelName).SourceCode;
        Assert.Contains("get_max_sub_group_size()", source);
        Assert.DoesNotContain("get_sub_group_size()", source);
    }

    /// <summary>
    /// The OpenCL target with a warp size known at compile time keeps the warp
    /// dimension a constant.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kernels))]
    public void IntelTarget_FoldsTheWarpDimension(string kernelName)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var source = AssertionRecorder.Run(() => helper.GenerateBackendCode(
            GetKernel(kernelName),
            BackendType.OpenCL).SourceCode);
        Assert.DoesNotContain("get_max_sub_group_size()", source);
        Assert.DoesNotContain("get_sub_group_size()", source);
    }

    /// <summary>
    /// The source of the generic target compiles with ocloc. Skipped where the
    /// OpenCL compiler is not available.
    /// </summary>
    [SkippableTheory]
    [MemberData(nameof(Kernels))]
    [Trait("Backend", "OpenCL")]
    public async Task GenericTarget_CompilesWithOcloc(string kernelName)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(BackendType.OpenCL),
            "The OpenCL compiler is not available yet");
        var source = GenerateGeneric(kernelName);
        var manager = await CompilerManagerFactory.ResolveAsync(
            CompilationTarget.OpenCLIntel);
        var result = await CompilationHelper.CreateBackend(BackendType.OpenCL)
            .CompileSourceAsync(source, manager, new CompilationProperties());
        Assert.NotNull(result);
        Assert.True(result.Success, result.StdErr);
    }
}

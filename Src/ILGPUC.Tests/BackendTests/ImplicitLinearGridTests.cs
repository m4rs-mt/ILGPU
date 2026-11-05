// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ImplicitLinearGridTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Hardware-free tests of the launch geometry of the GPU backends: implicitly
/// grouped 2D and 3D launches run as a 1D grid over all threads of the extent,
/// and the kernel rebuilds its index from the linear thread id. Explicitly
/// grouped launches keep their grid.
/// </summary>
public sealed class ImplicitLinearGridTests(ITestOutputHelper output)
{
    /// <summary>
    /// Kernels launched with an explicit <c>KernelConfig</c>. Declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/>
    /// does not discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedKernels
    {
        public static void GroupedKernelIndexKernel(
            KernelIndex index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index.GridIndex * Group.Dimension + index.GroupIndex] =
                Group.Index;
        }

        public static void GroupedStoreKernel(ArrayView1D<int, Stride1D.Dense> data)
        {
            long idx = Grid.GlobalThreadIndex;
            if (idx < data.Length)
                data[idx] = Group.Index;
        }
    }

    /// <summary>
    /// The GPU backends.
    /// </summary>
    public static TheoryData<BackendType> Backends() =>
        new(BackendType.Cuda, BackendType.ROCm, BackendType.OpenCL, BackendType.Metal);

    /// <summary>
    /// Explicitly grouped launches with a <c>KernelIndex</c> keep their 1D grid of
    /// <c>KernelConfig.GridSize</c> groups of <c>KernelConfig.GroupSize</c> threads,
    /// and the kernel takes the index from the group and thread built-ins without
    /// an extent.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void GroupedKernelIndexLaunch_KeepsConfigGrid(BackendType backend)
    {
        var (source, wrapper) = Generate(
            backend,
            nameof(GroupedKernels.GroupedKernelIndexKernel),
            EntryPointLaunch.Grouped(hasKernelIndex: true));
        AssertGroupedLaunch(backend, source, wrapper);

        var (gridIndex, groupIndex) = backend switch
        {
            BackendType.Cuda => (
                "Field0 = (long long)blockIdx.x;",
                "Field1 = (int)threadIdx.x;"),
            BackendType.ROCm => (
                "Field0 = (long long)hipBlockIdx_x;",
                "Field1 = (int)hipThreadIdx_x;"),
            BackendType.OpenCL => (
                "Field0 = (long)get_group_id(0);",
                "Field1 = (int)get_local_id(0);"),
            _ => (
                "Field0 = (long)threadgroup_position_in_grid.x;",
                "Field1 = (int)thread_position_in_threadgroup.x;"),
        };
        Assert.Contains(gridIndex, source, StringComparison.Ordinal);
        Assert.Contains(groupIndex, source, StringComparison.Ordinal);
    }

    /// <summary>
    /// Explicitly grouped launches without an index keep their 1D grid.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void GroupedLaunch_KeepsConfigGrid(BackendType backend)
    {
        var (source, wrapper) = Generate(
            backend,
            nameof(GroupedKernels.GroupedStoreKernel),
            EntryPointLaunch.Grouped(hasKernelIndex: false));
        AssertGroupedLaunch(backend, source, wrapper);
    }

    /// <summary>
    /// Asserts the launch shape of explicitly grouped launches: the configured grid
    /// and group sizes on X, no thread count of the extent and no index rebuild.
    /// </summary>
    private static void AssertGroupedLaunch(
        BackendType backend,
        string source,
        string wrapper)
    {
        Assert.DoesNotContain("_ilgpuc_extent", source, StringComparison.Ordinal);
        Assert.DoesNotContain("_ilgpuc_q0", source, StringComparison.Ordinal);
        Assert.DoesNotContain("GetLaunchThreadCount", wrapper, StringComparison.Ordinal);
        if (backend == BackendType.Metal)
        {
            Assert.Contains(
                "new Index3D((int)userExtent, 1, 1), " +
                "new Index3D(launchConfig.GroupSize, 1, 1));",
                wrapper,
                StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(
                "_ilgpuc_bX = _ilgpuc_groupSize;",
                wrapper,
                StringComparison.Ordinal);
            Assert.Contains(
                "_ilgpuc_gX = (int)launchConfig.GridSize;",
                wrapper,
                StringComparison.Ordinal);
            Assert.Contains(
                "_ilgpuc_bY = _ilgpuc_bZ = _ilgpuc_gY = _ilgpuc_gZ = 1;",
                wrapper,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Generates the kernel source and the launcher of a kernel of this class.
    /// </summary>
    private (string Source, string Wrapper) Generate(
        BackendType backend,
        string kernelName,
        EntryPointLaunch launch) =>
        Generate(backend, GetKernel(typeof(GroupedKernels), kernelName), launch);

    /// <summary>
    /// Generates the kernel source and the launcher of a kernel.
    /// </summary>
    private (string Source, string Wrapper) Generate(
        BackendType backend,
        MethodInfo kernel,
        EntryPointLaunch launch)
    {
        using var helper = new CompilationHelper();
        var (compiled, wrapper) = AssertionRecorder.Run(
            () => helper.GenerateLauncher(kernel, backend, launch));
        output.WriteLine("// ----- Kernel source -----");
        output.WriteLine(compiled.SourceCode);
        output.WriteLine("// ----- Launcher wrapper -----");
        output.WriteLine(wrapper);
        return (compiled.SourceCode, wrapper);
    }

    /// <summary>
    /// Resolves a static kernel method by name.
    /// </summary>
    private static MethodInfo GetKernel(Type kernelClass, string name) =>
        kernelClass.GetMethod(
            name,
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new ArgumentException($"Method '{name}' not found");
}

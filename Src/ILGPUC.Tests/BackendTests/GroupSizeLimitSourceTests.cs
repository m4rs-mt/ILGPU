// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupSizeLimitSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the generated kernels report the group size their shared memory is
/// sized for, and that the generated launchers bound their groups by the maximum
/// group size of the loaded kernel instead of the maximum of the device.
/// </summary>
public sealed class GroupSizeLimitSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// Kernels launched with an explicit <c>KernelConfig</c>. Declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that <c>KernelRegistry</c> does not
    /// discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedKernels
    {
        public static void SharedPerThreadKernel(ArrayView1D<int, Stride1D.Dense> data)
        {
            var shared = Group.GetSharedMemoryPerThread<int>();
            shared[Group.Index] = (int)Grid.GlobalThreadIndex;
            Group.Barrier();
            data[Grid.GlobalThreadIndex] = shared[(Group.Index + 1) % Group.Dimension];
        }

        public static void GroupRadixSortKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.RadixSort<int, AscendingInt32>(
                data[Grid.GlobalThreadIndex]);

        public static void NoSharedMemoryKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Grid.GlobalThreadIndex] = Group.Dimension;
    }

    /// <summary>
    /// Implicitly grouped kernels.
    /// </summary>
    private static class ImplicitKernels
    {
        public static void Implicit1DKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = index;
    }

    /// <summary>
    /// Each backend with the maximum number of threads per group it compiles for.
    /// </summary>
    public static TheoryData<BackendType, int> CompiledLimits => new()
    {
        { BackendType.CPU, 8 },
        { BackendType.Cuda, 1024 },
        { BackendType.ROCm, 1024 },
        { BackendType.OpenCL, 1024 },
        { BackendType.Metal, 1024 },
    };

    /// <summary>
    /// Every backend.
    /// </summary>
    public static TheoryData<BackendType> Backends => new()
    {
        BackendType.CPU,
        BackendType.Cuda,
        BackendType.ROCm,
        BackendType.OpenCL,
        BackendType.Metal,
    };

    /// <summary>
    /// Each backend with the variable of the loaded kernel in its launchers.
    /// </summary>
    public static TheoryData<BackendType, string> LaunchedKernels => new()
    {
        { BackendType.Cuda, "typedKernel" },
        { BackendType.ROCm, "typedKernel" },
        { BackendType.OpenCL, "clKernel" },
        { BackendType.Metal, "metalKernel" },
    };

    /// <summary>
    /// Kernels whose shared memory holds values for every thread of a group, such
    /// as the elements of a group radix sort, report the group size of the target
    /// that the compiler sized the memory for. (Group reductions use no shared
    /// memory on the CPU, whose groups are one warp, and on OpenCL, which reduces
    /// with native work-group functions.)
    /// </summary>
    [Theory]
    [MemberData(nameof(CompiledLimits))]
    public void SharedMemoryKernel_ReportsCompiledGroupLimit(
        BackendType backend,
        int maxNumThreadsPerGroup)
    {
        foreach (var kernel in new[]
        {
            nameof(GroupedKernels.SharedPerThreadKernel),
            nameof(GroupedKernels.GroupRadixSortKernel),
        })
        {
            var wrapper = GenerateWrapper(
                backend,
                typeof(GroupedKernels),
                kernel,
                EntryPointLaunch.Grouped(false));
            Assert.Contains(
                $"public override int? MaxNumThreadsPerGroup => {maxNumThreadsPerGroup};",
                wrapper,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Kernels without shared memory can run groups of any size the device allows.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void KernelWithoutSharedMemory_ReportsNoGroupLimit(BackendType backend)
    {
        var wrapper = GenerateWrapper(
            backend,
            typeof(GroupedKernels),
            nameof(GroupedKernels.NoSharedMemoryKernel),
            EntryPointLaunch.Grouped(false));
        Assert.DoesNotContain(
            "MaxNumThreadsPerGroup =>",
            wrapper,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Implicitly and explicitly grouped launches resolve their launch configuration
    /// for the loaded kernel: a group size of 0 becomes the automatic group size of
    /// the kernel, and other group sizes are checked against its maximum.
    /// </summary>
    [Theory]
    [MemberData(nameof(LaunchedKernels))]
    public void Launchers_PrepareLaunchForKernel(BackendType backend, string kernel)
    {
        var implicitWrapper = GenerateWrapper(
            backend,
            typeof(ImplicitKernels),
            nameof(ImplicitKernels.Implicit1DKernel),
            EntryPointLaunch.Implicit(1));
        Assert.Contains(
            $"var launchConfig = stream.PrepareKernelLaunch({kernel}, config);",
            implicitWrapper,
            StringComparison.Ordinal);

        var groupedWrapper = GenerateWrapper(
            backend,
            typeof(GroupedKernels),
            nameof(GroupedKernels.NoSharedMemoryKernel),
            EntryPointLaunch.Grouped(false));
        Assert.Contains(
            $"var launchConfig = stream.PrepareKernelLaunch({kernel}, config);",
            groupedWrapper,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Implicitly grouped launchers do not choose a group size themselves: no
    /// launcher has an implicit launch preparation or a single-group shortcut that
    /// reads the group limit of the kernel.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void ImplicitLaunchers_ResolveGroupSizeInRuntime(BackendType backend)
    {
        var implicitWrapper = GenerateWrapper(
            backend,
            typeof(ImplicitKernels),
            nameof(ImplicitKernels.Implicit1DKernel),
            EntryPointLaunch.Implicit(1));
        var groupedWrapper = GenerateWrapper(
            backend,
            typeof(GroupedKernels),
            nameof(GroupedKernels.NoSharedMemoryKernel),
            EntryPointLaunch.Grouped(false));
        foreach (var wrapper in new[] { implicitWrapper, groupedWrapper })
        {
            Assert.DoesNotContain("PrepareImplicit", wrapper, StringComparison.Ordinal);
            Assert.DoesNotContain("_ilgpuc_maxBlock", wrapper, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Generates the launcher wrapper of a kernel.
    /// </summary>
    private string GenerateWrapper(
        BackendType backend,
        Type kernels,
        string kernelName,
        EntryPointLaunch launch)
    {
        var kernel = kernels.GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var (_, wrapper) = AssertionRecorder.Run(() => helper.GenerateLauncher(
            kernel,
            backend,
            launch));
        output.WriteLine($"// ----- {backend} {kernelName} -----");
        output.WriteLine(wrapper);
        return wrapper;
    }
}

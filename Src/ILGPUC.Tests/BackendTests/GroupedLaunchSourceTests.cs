// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupedLaunchSourceTests.cs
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
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the generated launchers of explicitly grouped launches take their
/// launch geometry from the launch configuration after its automatic group size is
/// resolved, and never from the user extent that the call site derives from the
/// configuration as it was given.
/// </summary>
public sealed partial class GroupedLaunchSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// Kernels launched with an explicit <c>KernelConfig</c>. Declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that <c>KernelRegistry</c> does not
    /// discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedKernels
    {
        public static void NoIndexKernel(ArrayView1D<int, Stride1D.Dense> data)
        {
            long idx = Grid.GlobalThreadIndex;
            if (idx < data.Length)
                data[idx] = 1;
        }

        public static void KernelIndexKernel(
            KernelIndex index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            long idx = index.GridIndex * ILGPU.Group.Dimension + index.GroupIndex;
            if (idx < data.Length)
                data[idx] = 1;
        }
    }

    /// <summary>
    /// Each backend with the generated code that resolves the automatic group size
    /// of the launch configuration.
    /// </summary>
    public static TheoryData<BackendType, string> ResolvedConfigs => new()
    {
        {
            BackendType.CPU,
            "config = stream.PrepareCPUKernelLaunch(config, maxGroupSize, "
        },
        { BackendType.Cuda, "stream.PrepareKernelLaunch(typedKernel, config)" },
        { BackendType.ROCm, "stream.PrepareKernelLaunch(typedKernel, config)" },
        { BackendType.OpenCL, "stream.PrepareKernelLaunch(clKernel, config)" },
        { BackendType.Metal, "stream.PrepareKernelLaunch(metalKernel, config)" },
    };

    /// <summary>
    /// The call site of a grouped launch passes 0 as the user extent, so that it
    /// evaluates the KernelConfig expression only once. The launcher resolves the
    /// grid and group sizes from the configuration, which lets the accelerator
    /// choose the group size if the configuration has none, and never reads the
    /// user extent, which only stays in the signature of the launcher.
    /// </summary>
    [Theory]
    [MemberData(nameof(ResolvedConfigs))]
    public void GroupedLaunch_UsesResolvedConfig(BackendType backend, string resolve)
    {
        foreach (var (kernel, hasKernelIndex) in new[]
        {
            (nameof(GroupedKernels.NoIndexKernel), false),
            (nameof(GroupedKernels.KernelIndexKernel), true),
        })
        {
            var wrapper = GenerateWrapper(backend, kernel, hasKernelIndex);
            Assert.Contains(resolve, wrapper, StringComparison.Ordinal);
            Assert.Single(UserExtent().Matches(wrapper));
        }
    }

    /// <summary>
    /// Metal dispatches all groups of the resolved grid and group sizes, in chunks
    /// of whole groups, so that every group of a grouped launch is complete.
    /// </summary>
    [Fact]
    public void MetalGroupedLaunch_DispatchesWholeGroups()
    {
        var wrapper = GenerateWrapper(
            BackendType.Metal,
            nameof(GroupedKernels.NoIndexKernel),
            hasKernelIndex: false);
        foreach (var line in new[]
        {
            "int _ilgpuc_blockSize = _ilgpuc_groupSize;",
            "long _ilgpuc_total = launchConfig.GridSize;",
            "_ilgpuc_gX = (int)_ilgpuc_count;",
            "MetalAPI.DispatchThreadgroups(encoder, " +
                "new Index3D(_ilgpuc_gX, _ilgpuc_gY, _ilgpuc_gZ), " +
                "new Index3D(_ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ));",
        })
        {
            Assert.Contains(line, wrapper, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The CPU launcher resolves and validates its configuration with the stream,
    /// which uses the routine of <c>Accelerator.PrepareKernelLaunch</c>: it throws the
    /// exceptions of the runtime, from its resources, and fits group-size requests
    /// like the other launchers. The launcher has no checks of its own.
    /// </summary>
    [Fact]
    public void CPUGroupedLaunch_ResolvesWithTheStream()
    {
        foreach (var (kernel, hasKernelIndex) in new[]
        {
            (nameof(GroupedKernels.NoIndexKernel), false),
            (nameof(GroupedKernels.KernelIndexKernel), true),
        })
        {
            var wrapper = GenerateWrapper(BackendType.CPU, kernel, hasKernelIndex);
            var compact = Regex.Replace(wrapper, @"\s+", " ");
            Assert.Matches(
                @"config = stream\.PrepareCPUKernelLaunch\(config, maxGroupSize, " +
                @"""[^""]+""\); gridSize = config\.GridSize; " +
                @"groupSize = config\.GroupSize;",
                compact);
            Assert.DoesNotContain(
                "NeedsAutomaticGrouping",
                wrapper,
                StringComparison.Ordinal);
            Assert.DoesNotContain("WithAutoGroupSize", wrapper, StringComparison.Ordinal);
            Assert.DoesNotContain("throw new", wrapper, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Grouped CPU launches of kernels with 32-bit launch indices verify their
    /// thread count after the stream resolved the configuration, so automatic
    /// configurations are checked with their real size.
    /// </summary>
    [Fact]
    public void CPUGroupedLaunch_VerifiesThreadsAfterResolving()
    {
        var wrapper = GenerateWrapper(
            BackendType.CPU,
            nameof(GroupedKernels.NoIndexKernel),
            hasKernelIndex: false);
        int resolve = wrapper.IndexOf(
            "stream.PrepareCPUKernelLaunch(", StringComparison.Ordinal);
        int verify = wrapper.IndexOf(
            "stream.VerifyThreadsPerLaunch(", StringComparison.Ordinal);
        Assert.True(resolve >= 0, "missing resolution");
        if (verify >= 0)
        {
            Assert.True(verify > resolve, "thread count verified before resolution");
            Assert.Contains(
                "stream.VerifyThreadsPerLaunch(gridSize * groupSize, ",
                wrapper,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Generates the launcher wrapper of a grouped kernel.
    /// </summary>
    private string GenerateWrapper(
        BackendType backend,
        string kernelName,
        bool hasKernelIndex)
    {
        var kernel = typeof(GroupedKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var (_, wrapper) = AssertionRecorder.Run(() => helper.GenerateLauncher(
            kernel,
            backend,
            EntryPointLaunch.Grouped(hasKernelIndex)));
        output.WriteLine($"// ----- {backend} {kernelName} -----");
        output.WriteLine(wrapper);
        return wrapper;
    }

    [GeneratedRegex(@"\buserExtent\b")]
    private static partial Regex UserExtent();
}

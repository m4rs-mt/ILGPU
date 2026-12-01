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
using ILGPU.Resources;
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
        { BackendType.CPU, "config = config.WithAutoGroupSize(maxGroupSize);" },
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
    /// The CPU launcher rejects negative group sizes before it resolves group
    /// size 0 to an automatic group size. The other launchers reject them in
    /// <c>PrepareKernelLaunch</c>.
    /// </summary>
    [Fact]
    public void CPUGroupedLaunch_RejectsNegativeGroupSizes()
    {
        var wrapper = GenerateWrapper(
            BackendType.CPU,
            nameof(GroupedKernels.KernelIndexKernel),
            hasKernelIndex: true);
        int check = wrapper.IndexOf(
            "if (groupSize < 0)", StringComparison.Ordinal);
        int resolve = wrapper.IndexOf(
            "if (config.NeedsAutomaticGrouping)", StringComparison.Ordinal);
        Assert.True(check >= 0, "missing negative group size check");
        Assert.True(check < resolve, "negative check after automatic grouping");
        Assert.Contains(
            "throw new System.ArgumentOutOfRangeException(" +
            "\"kernelConfig\", groupSize, ",
            wrapper,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The CPU launcher throws the exceptions of <c>PrepareKernelLaunch</c> for
    /// negative group and grid sizes: the parameter is named kernelConfig, the
    /// actual value is the offending size, and the message is the text of the
    /// resource string, with the size interpolated.
    /// </summary>
    [Theory]
    [InlineData("groupSize", "InvalidKernelLaunchNegativeGroupSize")]
    [InlineData("gridSize", "InvalidKernelLaunchNegativeGridSize")]
    public void CPUGroupedLaunch_ThrowsTheExceptionOfPrepareKernelLaunch(
        string size,
        string resourceName)
    {
        var wrapper = GenerateWrapper(
            BackendType.CPU,
            nameof(GroupedKernels.NoIndexKernel),
            hasKernelIndex: false);
        var resource = (string)typeof(RuntimeErrorMessages)
            .GetProperty(
                resourceName,
                BindingFlags.NonPublic | BindingFlags.Static)!
            .GetValue(null)!;
        var message = resource.Replace("{0}", $"{{{size}}}", StringComparison.Ordinal);

        // The indentation and line breaks of the launcher are not compared
        var compact = Regex.Replace(wrapper, @"\s+", " ");
        Assert.Contains(
            $"if ({size} < 0) throw new System.ArgumentOutOfRangeException(" +
            $"\"kernelConfig\", {size}, $\"{message}\");",
            compact,
            StringComparison.Ordinal);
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

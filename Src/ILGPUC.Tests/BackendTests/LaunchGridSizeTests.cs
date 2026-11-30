// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchGridSizeTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.IO;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Hardware-free tests of the grid dimension that the CUDA, ROCm and OpenCL launchers
/// pass to the driver for 1D launches. The tests compile the launch dimension block
/// of the generated launcher on the host and run it: grids of more than
/// <see cref="int.MaxValue"/> groups must throw instead of launching fewer groups.
/// </summary>
public sealed class LaunchGridSizeTests(ITestOutputHelper output)
{
    /// <summary>
    /// Kernels launched with an explicit <c>KernelConfig</c>. Declared outside the
    /// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/>
    /// does not discover them as implicitly grouped kernels.
    /// </summary>
    private static class GroupedLaunchKernels
    {
        /// <summary>
        /// Stores a value at the global thread index.
        /// </summary>
        public static void GroupedStoreKernel(
            ArrayView1D<int, Stride1D.Dense> data,
            int value)
        {
            long idx = Grid.GlobalThreadIndex;
            if (idx < data.Length)
                data[idx] = value;
        }
    }

    /// <summary>
    /// The group size of all launch configurations of these tests.
    /// </summary>
    private const int GroupSize = 256;

    /// <summary>
    /// The backends whose launchers pass explicit grid dimensions to the driver.
    /// </summary>
    private static readonly BackendType[] GridBackends =
    [
        BackendType.Cuda,
        BackendType.ROCm,
        BackendType.OpenCL,
    ];

    /// <summary>
    /// Grid sizes up to <see cref="int.MaxValue"/> groups.
    /// </summary>
    private static readonly long[] ValidGridSizes = [1, 1000, int.MaxValue];

    /// <summary>
    /// Grid sizes beyond <see cref="int.MaxValue"/> groups. On the base, the
    /// launchers truncated them to <see cref="int.MinValue"/>, 0 and 5 groups.
    /// </summary>
    private static readonly long[] OversizedGridSizes =
    [
        int.MaxValue + 1L,
        1L << 32,
        (1L << 32) + 5,
    ];

    /// <summary>
    /// All grid backends combined with the given grid sizes.
    /// </summary>
    private static TheoryData<BackendType, long> Combine(long[] gridSizes)
    {
        var data = new TheoryData<BackendType, long>();
        foreach (var backend in GridBackends)
        {
            foreach (var gridSize in gridSizes)
                data.Add(backend, gridSize);
        }
        return data;
    }

    /// <summary>
    /// All grid backends combined with the valid grid sizes.
    /// </summary>
    public static TheoryData<BackendType, long> ValidGrids() =>
        Combine(ValidGridSizes);

    /// <summary>
    /// All grid backends combined with the oversized grid sizes.
    /// </summary>
    public static TheoryData<BackendType, long> OversizedGrids() =>
        Combine(OversizedGridSizes);

    /// <summary>
    /// Grouped launches pass the grid size of the configuration as the X grid
    /// dimension.
    /// </summary>
    [Theory]
    [MemberData(nameof(ValidGrids))]
    public void GroupedLaunch_PassesGridSize(BackendType backend, long gridSize)
    {
        var dimensions = CreateGroupedDimensions(backend);
        var (gX, gY, gZ, bX, bY, bZ) = dimensions(
            new KernelConfig(new LongIndex1D(gridSize), GroupSize),
            0);
        Assert.Equal((gridSize, 1, 1), (gX, gY, gZ));
        Assert.Equal((GroupSize, 1, 1), (bX, bY, bZ));
    }

    /// <summary>
    /// Grouped launches with more than <see cref="int.MaxValue"/> groups throw
    /// instead of launching a truncated grid.
    /// </summary>
    [Theory]
    [MemberData(nameof(OversizedGrids))]
    public void GroupedLaunch_RejectsOversizedGrid(BackendType backend, long gridSize)
    {
        var dimensions = CreateGroupedDimensions(backend);
        var config = new KernelConfig(new LongIndex1D(gridSize), GroupSize);
        AssertGridSizeOutOfRange(gridSize, () => dimensions(config, 0));
    }

    /// <summary>
    /// Implicitly grouped 1D launches round the extent up to whole groups.
    /// </summary>
    [Theory]
    [MemberData(nameof(ValidGrids))]
    public void ImplicitLaunch_PassesGridSize(BackendType backend, long gridSize)
    {
        var dimensions = CreateImplicitDimensions(backend);
        long extent = gridSize * GroupSize;
        var (gX, gY, gZ, bX, bY, bZ) = dimensions(
            new KernelConfig(new LongIndex1D(gridSize), GroupSize),
            extent);
        Assert.Equal((gridSize, 1, 1), (gX, gY, gZ));
        Assert.Equal((GroupSize, 1, 1), (bX, bY, bZ));
    }

    /// <summary>
    /// Implicitly grouped 1D launches whose extent needs more than
    /// <see cref="int.MaxValue"/> groups throw instead of launching a truncated
    /// grid (on the base, <c>int.MaxValue + 1</c> groups became a single group).
    /// </summary>
    [Theory]
    [MemberData(nameof(OversizedGrids))]
    public void ImplicitLaunch_RejectsOversizedGrid(BackendType backend, long gridSize)
    {
        var dimensions = CreateImplicitDimensions(backend);
        var config = new KernelConfig(new LongIndex1D(gridSize), GroupSize);
        AssertGridSizeOutOfRange(
            gridSize,
            () => dimensions(config, gridSize * GroupSize));
    }

    /// <summary>
    /// An extent one thread beyond <see cref="int.MaxValue"/> whole groups needs
    /// one group too many.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void ImplicitLaunch_RejectsPartialGroupBeyondMaximum(BackendType backend)
    {
        var dimensions = CreateImplicitDimensions(backend);
        long extent = (long)int.MaxValue * GroupSize + 1;
        var config = new KernelConfig(new LongIndex1D(int.MaxValue), GroupSize);
        AssertGridSizeOutOfRange(int.MaxValue + 1L, () => dimensions(config, extent));
    }

    /// <summary>
    /// All grid backends.
    /// </summary>
    public static TheoryData<BackendType> Backends()
    {
        var data = new TheoryData<BackendType>();
        foreach (var backend in GridBackends)
            data.Add(backend);
        return data;
    }

    #region Launch Dimensions

    /// <summary>
    /// The launch dimensions <c>(gX, gY, gZ, bX, bY, bZ)</c> that a launcher
    /// computes from its launch configuration and its user extent.
    /// </summary>
    private delegate (int, int, int, int, int, int) LaunchDimensions(
        KernelConfig launchConfig,
        long userExtent);

    /// <summary>
    /// The first line of the launch dimension block of a generated launcher.
    /// </summary>
    private const string BlockStart = "int _ilgpuc_groupSize =";

    /// <summary>
    /// The last line of the launch dimension block of a 1D launcher.
    /// </summary>
    private const string BlockEnd =
        "_ilgpuc_bY = _ilgpuc_bZ = _ilgpuc_gY = _ilgpuc_gZ = 1;";

    private LaunchDimensions CreateGroupedDimensions(BackendType backend) =>
        CreateDimensions(
            backend,
            typeof(GroupedLaunchKernels).GetMethod(
                nameof(GroupedLaunchKernels.GroupedStoreKernel))!,
            EntryPointLaunch.Grouped(hasKernelIndex: false));

    private LaunchDimensions CreateImplicitDimensions(BackendType backend) =>
        CreateDimensions(
            backend,
            typeof(KernelEntryPointKernels).GetMethod(
                nameof(KernelEntryPointKernels.Index1DKernel))!,
            EntryPointLaunch.Implicit(1));

    /// <summary>
    /// Generates the launcher of the given kernel and compiles its launch
    /// dimension block into a host method. The launcher reads the maximum group
    /// size from the loaded kernel; without a maximum it uses the group size of
    /// the configuration.
    /// </summary>
    private LaunchDimensions CreateDimensions(
        BackendType backend,
        MethodInfo kernel,
        EntryPointLaunch launch)
    {
        using var helper = new CompilationHelper();
        var (_, wrapper) = helper.GenerateLauncher(kernel, backend, launch);

        int start = wrapper.IndexOf(BlockStart, StringComparison.Ordinal);
        Assert.True(start >= 0, "Launch dimension block not found in the launcher.");
        int end = wrapper.IndexOf(BlockEnd, start, StringComparison.Ordinal);
        Assert.True(end >= 0, "End of the launch dimension block not found.");
        var block = wrapper[start..(end + BlockEnd.Length)];
        output.WriteLine($"// ----- {backend} {launch} launch dimensions -----");
        output.WriteLine(block);

        var source =
            "using ILGPU;\n" +
            "using ILGPU.Runtime;\n" +
            "public static class LaunchDimensionBlock\n" +
            "{\n" +
            "    public static (int, int, int, int, int, int) Compute(\n" +
            "        KernelConfig launchConfig,\n" +
            "        long userExtent)\n" +
            "    {\n" +
            "        var stream = new { Accelerator = (Accelerator?)null };\n" +
            "        var typedKernel = new { MaxNumThreadsPerGroup = (int?)null };\n" +
            "        var clKernel = typedKernel;\n" +
            block + "\n" +
            "        return (_ilgpuc_gX, _ilgpuc_gY, _ilgpuc_gZ,\n" +
            "            _ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ);\n" +
            "    }\n" +
            "}\n";
        var compilation = RoslynCompiler.CreateCompilation(
            [source],
            $"LaunchDimensionBlock_{Guid.NewGuid():N}",
            Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary);
        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics));

        var compute = Assembly.Load(image.ToArray())
            .GetType("LaunchDimensionBlock")!
            .GetMethod("Compute")!;
        return compute.CreateDelegate<LaunchDimensions>();
    }

    /// <summary>
    /// A negative number of groups is rejected by the helper of the launchers, which
    /// would otherwise reach the drivers as a huge unsigned dimension.
    /// </summary>
    [Theory]
    [InlineData(-1L)]
    [InlineData(int.MinValue)]
    [InlineData(long.MinValue)]
    public void GetLaunchGridSize_NegativeGridSize_Throws(long gridSize)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => AcceleratorStream.GetLaunchGridSize(gridSize));
        Assert.Equal("gridSize", exception.ParamName);
        Assert.Equal(gridSize, exception.ActualValue);
        Assert.Contains("negative", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Zero and the largest number of groups are returned as they are.
    /// </summary>
    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(int.MaxValue)]
    public void GetLaunchGridSize_ValidGridSize_ReturnsIt(long gridSize) =>
        Assert.Equal((int)gridSize, AcceleratorStream.GetLaunchGridSize(gridSize));

    /// <summary>
    /// Asserts that the launch throws an <see cref="ArgumentOutOfRangeException"/>
    /// for the given number of groups.
    /// </summary>
    private void AssertGridSizeOutOfRange(
        long gridSize,
        Func<(int, int, int, int, int, int)> launch)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var dimensions = launch();
            output.WriteLine($"Launched with dimensions {dimensions}");
        });
        output.WriteLine(exception.Message);
        Assert.Equal("gridSize", exception.ParamName);
        Assert.Equal(gridSize, exception.ActualValue);
        Assert.Contains(
            gridSize.ToString(System.Globalization.CultureInfo.CurrentCulture),
            exception.Message,
            StringComparison.Ordinal);
    }

    #endregion
}

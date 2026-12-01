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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Hardware-free tests of the grid dimensions that the CUDA, ROCm and OpenCL
/// launchers pass to the driver for grouped and implicitly grouped 1D launches.
/// The tests compile the launch loop of the generated launcher on the host and run
/// it: launches of more than <see cref="int.MaxValue"/> groups or threads run in
/// chunks whose grids fit the int dimensions of the drivers and that together
/// cover every group of the launch.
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
    /// Grid sizes up to and beyond <see cref="int.MaxValue"/> groups. On the base,
    /// the launchers truncated the ones beyond to <see cref="int.MinValue"/>, 0
    /// and 5 groups.
    /// </summary>
    private static readonly long[] GridSizes =
    [
        1,
        1000,
        int.MaxValue,
        int.MaxValue + 1L,
        1L << 32,
        (1L << 32) + 5,
    ];

    /// <summary>
    /// All grid backends combined with the grid sizes.
    /// </summary>
    public static TheoryData<BackendType, long> Grids()
    {
        var data = new TheoryData<BackendType, long>();
        foreach (var backend in GridBackends)
        {
            foreach (var gridSize in GridSizes)
                data.Add(backend, gridSize);
        }
        return data;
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

    /// <summary>
    /// Grouped launches run all groups of the configuration in chunks of whole
    /// groups, each within <see cref="int.MaxValue"/> threads.
    /// </summary>
    [Theory]
    [MemberData(nameof(Grids))]
    public void GroupedLaunch_ChunksGrid(BackendType backend, long gridSize)
    {
        var launches = CreateGroupedLaunches(backend);
        var chunks = launches(
            new KernelConfig(new LongIndex1D(gridSize), GroupSize),
            0,
            int.MaxValue);
        AssertChunks(chunks, gridSize, GroupSize, int.MaxValue, grouped: true);
    }

    /// <summary>
    /// Implicitly grouped 1D launches round the extent up to whole groups and run
    /// them in chunks, also beyond <see cref="int.MaxValue"/> groups.
    /// </summary>
    [Theory]
    [MemberData(nameof(Grids))]
    public void ImplicitLaunch_ChunksExtent(BackendType backend, long gridSize)
    {
        var launches = CreateImplicitLaunches(backend);
        long extent = gridSize * GroupSize;
        var chunks = launches(
            new KernelConfig(new LongIndex1D(gridSize), GroupSize),
            extent,
            int.MaxValue);
        AssertChunks(chunks, extent, GroupSize, int.MaxValue, grouped: false);
    }

    /// <summary>
    /// An extent one thread beyond <see cref="int.MaxValue"/> whole groups runs
    /// one more group, whose index is <see cref="int.MaxValue"/>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void ImplicitLaunch_RunsPartialGroupBeyondMaximum(BackendType backend)
    {
        var launches = CreateImplicitLaunches(backend);
        long extent = (long)int.MaxValue * GroupSize + 1;
        var chunks = launches(
            new KernelConfig(new LongIndex1D(int.MaxValue), GroupSize),
            extent,
            int.MaxValue);
        AssertChunks(chunks, extent, GroupSize, int.MaxValue, grouped: false);
        Assert.Equal(int.MaxValue + 1L, chunks[^1].GridDim);
        Assert.Equal(int.MaxValue, chunks[^1].GroupOffset + chunks[^1].GX - 1);
    }

    /// <summary>
    /// A lower <c>MaxThreadsPerLaunch</c> splits small launches into several
    /// chunks, and lowers the group size of implicitly grouped launches below it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Backends))]
    public void SmallMaxThreadsPerLaunch_SplitsLaunches(BackendType backend)
    {
        var grouped = CreateGroupedLaunches(backend)(
            new KernelConfig(new LongIndex1D(10), GroupSize),
            0,
            1000);
        AssertChunks(grouped, 10, GroupSize, 1000, grouped: true);
        Assert.Equal(4, grouped.Count);

        var implicitChunks = CreateImplicitLaunches(backend)(
            new KernelConfig(new LongIndex1D(10), GroupSize),
            2500,
            100);
        AssertChunks(implicitChunks, 2500, 100, 100, grouped: false);
        Assert.Equal(25, implicitChunks.Count);
    }

    #region Launches

    /// <summary>
    /// One launch of a chunk: the grid and group size on X, the first thread
    /// (group of grouped launches), the number of threads (groups), the first
    /// group and the number of groups of the whole launch.
    /// </summary>
    private readonly record struct Chunk(
        int GX,
        int BX,
        long Base,
        long Count,
        long GroupOffset,
        long GridDim);

    /// <summary>
    /// The chunks that a launcher launches for its launch configuration, its user
    /// extent and the maximum number of threads per launch of the stream.
    /// </summary>
    private delegate List<Chunk> Launches(
        KernelConfig launchConfig,
        long userExtent,
        long maxThreadsPerLaunch);

    /// <summary>
    /// The first line of the launch block of a generated launcher.
    /// </summary>
    private const string BlockStart = "int _ilgpuc_groupSize =";

    /// <summary>
    /// The last line of the launch dimensions of a chunk.
    /// </summary>
    private const string BlockEnd =
        "_ilgpuc_bY = _ilgpuc_bZ = _ilgpuc_gY = _ilgpuc_gZ = 1;";

    private Launches CreateGroupedLaunches(BackendType backend) =>
        CreateLaunches(
            backend,
            typeof(GroupedLaunchKernels).GetMethod(
                nameof(GroupedLaunchKernels.GroupedStoreKernel))!,
            EntryPointLaunch.Grouped(hasKernelIndex: false));

    private Launches CreateImplicitLaunches(BackendType backend) =>
        CreateLaunches(
            backend,
            typeof(KernelEntryPointKernels).GetMethod(
                nameof(KernelEntryPointKernels.Index1DKernel))!,
            EntryPointLaunch.Implicit(1));

    /// <summary>
    /// Generates the launcher of the given kernel and compiles its launch loop
    /// into a host method that records the chunks instead of launching them. The
    /// launcher reads the maximum group size from the loaded kernel; without a
    /// maximum it uses the group size of the configuration.
    /// </summary>
    private Launches CreateLaunches(
        BackendType backend,
        MethodInfo kernel,
        EntryPointLaunch launch)
    {
        using var helper = new CompilationHelper();
        var (_, wrapper) = helper.GenerateLauncher(kernel, backend, launch);

        int start = wrapper.IndexOf(BlockStart, StringComparison.Ordinal);
        Assert.True(start >= 0, "Launch block not found in the launcher.");
        int end = wrapper.IndexOf(BlockEnd, start, StringComparison.Ordinal);
        Assert.True(end >= 0, "End of the launch dimensions not found.");
        var block = wrapper[start..(end + BlockEnd.Length)];
        Assert.Contains("for (long _ilgpuc_base = 0;", block, StringComparison.Ordinal);
        output.WriteLine($"// ----- {backend} {launch} launch loop -----");
        output.WriteLine(block);

        var source =
            "using ILGPU;\n" +
            "using ILGPU.Runtime;\n" +
            "using System.Collections.Generic;\n" +
            "public static class LaunchBlock\n" +
            "{\n" +
            "    public static List<(int, int, long, long, long, long)> Compute(\n" +
            "        KernelConfig launchConfig,\n" +
            "        long userExtent,\n" +
            "        long maxThreadsPerLaunch)\n" +
            "    {\n" +
            "        var chunks = new List<(int, int, long, long, long, long)>();\n" +
            "        var stream = new { MaxThreadsPerLaunch = maxThreadsPerLaunch };\n" +
            "        var typedKernel = new { MaxNumThreadsPerGroup = (int?)null };\n" +
            "        var clKernel = typedKernel;\n" +
            block + "\n" +
            "        chunks.Add((_ilgpuc_gX, _ilgpuc_bX, _ilgpuc_base, _ilgpuc_count,\n" +
            "            _ilgpuc_groupOffset, _ilgpuc_gridDim));\n" +
            "        }\n" +
            "        return chunks;\n" +
            "    }\n" +
            "}\n";
        var compilation = RoslynCompiler.CreateCompilation(
            [source],
            $"LaunchBlock_{Guid.NewGuid():N}",
            Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary);
        using var image = new MemoryStream();
        var result = compilation.Emit(image);
        Assert.True(
            result.Success,
            string.Join(Environment.NewLine, result.Diagnostics));

        var compute = Assembly.Load(image.ToArray())
            .GetType("LaunchBlock")!
            .GetMethod("Compute")!;
        return (config, userExtent, maxThreads) =>
        {
            var chunks = (List<(int, int, long, long, long, long)>)compute.Invoke(
                null,
                [config, userExtent, maxThreads])!;
            return [.. chunks.Select(c =>
                new Chunk(c.Item1, c.Item2, c.Item3, c.Item4, c.Item5, c.Item6))];
        };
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
    /// Asserts that the chunks of a launch of the given number of groups (grouped
    /// launches) or threads (implicitly grouped launches) are contiguous, cover the
    /// whole launch, and that each fits into the given number of threads.
    /// </summary>
    private void AssertChunks(
        List<Chunk> chunks,
        long total,
        int groupSize,
        long maxThreads,
        bool grouped)
    {
        output.WriteLine($"{chunks.Count} chunks of {total}");
        Assert.NotEmpty(chunks);
        long gridDim = grouped ? total : (total + groupSize - 1) / groupSize;
        long next = 0;
        foreach (var chunk in chunks)
        {
            Assert.Equal(groupSize, chunk.BX);
            Assert.Equal(next, chunk.Base);
            Assert.True(chunk.Count > 0);
            Assert.True(chunk.GX > 0);
            Assert.True((long)chunk.GX * chunk.BX <= Math.Max(maxThreads, groupSize));
            Assert.Equal(gridDim, chunk.GridDim);
            if (grouped)
            {
                Assert.Equal(chunk.Count, chunk.GX);
                Assert.Equal(chunk.Base, chunk.GroupOffset);
            }
            else
            {
                Assert.Equal((chunk.Count + groupSize - 1) / groupSize, chunk.GX);
                Assert.Equal(0, chunk.Base % groupSize);
                Assert.Equal(chunk.Base / groupSize, chunk.GroupOffset);
            }
            next += chunk.Count;
        }
        Assert.Equal(total, next);
    }

    #endregion
}

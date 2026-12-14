// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanPlanningTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.CodeGeneration.Algorithms;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.ScanReduce;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// The planners of the scans (AddScanBuffer) plan the temporary buffers of every scan
/// of at most the planned length, for the multi-pass and the single-pass scan, from
/// the length and the constants of the device alone.
/// </summary>
public sealed class ScanPlanningTests : IDisposable
{
    private readonly Context _context;
    private readonly Accelerator _accelerator;

    public ScanPlanningTests()
    {
        _context = Context.Create(builder => builder.CPU());
        _accelerator = _context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(_context);
    }

    public void Dispose()
    {
        _accelerator.Dispose();
        _context.Dispose();
    }

    /// <summary>
    /// The lengths of the planning rows.
    /// </summary>
    public static TheoryData<long> Lengths => new() { 1, 2, 31, 1000, 1_048_579 };

    /// <summary>
    /// Returns the number of tiles of the multi-pass scan of the given length.
    /// </summary>
    private static int GetNumTiles(AcceleratorStream stream, long length) =>
        ScanKernels.GetNumTiles(
            length,
            ScanKernels.GetTileSize(
                length,
                AlgorithmSupport.GetDefaultNumGroups(stream, length)));

    /// <summary>
    /// Returns the number of elements that the planner reserves for the multi-pass
    /// scan of at most the given length: the number of groups of that length.
    /// </summary>
    private static int GetPlannedNumTiles(AcceleratorStream stream, long length) =>
        AlgorithmSupport.GetDefaultNumGroups(stream, length);

    /// <summary>
    /// The plan is the larger of the buffers of both scans, each buffer with the
    /// element of slack that every allocation takes.
    /// </summary>
    [Theory]
    [MemberData(nameof(Lengths))]
    public void Plan_IsTheLargerOfBothScans(long length)
    {
        using var stream = _accelerator.CreateStream();
        foreach (int elementSize in new[] { 1, 4, 8, 24 })
        {
            var builder = new AllocationBuilder(stream);
            builder.AddScanBuffer(elementSize, length);
            long multiPass = (GetPlannedNumTiles(stream, length) + 1L) * elementSize;
            long singlePass = 2L * elementSize + 3L * sizeof(int);
            Assert.Equal(Math.Max(multiPass, singlePass), builder.LengthInBytes);
        }
    }

    /// <summary>
    /// The plan depends on the length (it used to plan the same buffer for every
    /// length): a longer scan plans at least as much, and the typed planner plans as
    /// the untyped one with the size of the type.
    /// </summary>
    [Fact]
    public void Plan_DependsOnTheLength()
    {
        using var stream = _accelerator.CreateStream();
        var small = new AllocationBuilder(stream);
        small.AddScanBuffer<long>(1);
        var large = new AllocationBuilder(stream);
        large.AddScanBuffer<long>(1_048_579);
        var untyped = new AllocationBuilder(stream);
        untyped.AddScanBuffer(sizeof(long), 1_048_579);
        Assert.True(small.LengthInBytes <= large.LengthInBytes);
        Assert.Equal(untyped.LengthInBytes, large.LengthInBytes);
        Assert.Equal(
            Math.Max((GetPlannedNumTiles(stream, 1_048_579) + 1L) * sizeof(long), 28L),
            large.LengthInBytes);
    }

    /// <summary>
    /// Configured with the plan, the stream serves the allocation of the multi-pass
    /// scan (one element per tile) and those of the single-pass scan (one element
    /// and two counters) from the configured buffers.
    /// </summary>
    [Theory]
    [MemberData(nameof(Lengths))]
    public void Plan_ServesBothScans(long length)
    {
        using var stream = _accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
            builder.AddScanBuffer<double>(length);

        using (var sums = stream.AllocateTemporary<double>(GetNumTiles(stream, length)))
            Assert.False(sums.OwnsMemory);

        using var carry = stream.AllocateTemporary<double>(1);
        using var counters = stream.AllocateTemporary<int>(2);
        Assert.False(carry.OwnsMemory);
        Assert.False(counters.OwnsMemory);
    }

    /// <summary>
    /// The number of tiles of a scan is not monotone in its length (a scan one
    /// element longer than a multiple of the group count can have fewer tiles than a
    /// shorter one), so a plan for one length serves every shorter scan only if it
    /// reserves the group count. Plans each length once and then allocates the tiles
    /// of every scan of at most that length from the configured buffers.
    /// </summary>
    [Fact]
    public void Plan_ServesEveryShorterScan()
    {
        using var stream = _accelerator.CreateStream();
        int warpSize = Math.Max(_accelerator.WarpSize, 1);
        long maxGroups = AlgorithmSupport.GetDefaultNumGroups(stream, int.MaxValue);

        // One element more than the shortest scan with the maximum group count: on
        // devices with more than WarpSize + 1 groups, it has fewer tiles than that
        // shorter scan
        long critical = maxGroups * warpSize + 1;
        var lengths = new long[] { 1, 2, 31, 100, critical, critical + 7 };
        foreach (long length in lengths)
        {
            using (var builder = stream.ConfigureTemporaryBuffers())
                builder.AddScanBuffer<long>(length);
            for (long n = 1; n <= length; ++n)
            {
                using var sums = stream.AllocateTemporary<long>(GetNumTiles(stream, n));
                Assert.False(sums.OwnsMemory, $"length {length}, n {n}");
            }
        }
    }

    /// <summary>
    /// The planners reject element sizes below 1 and lengths below 1 or above
    /// int.MaxValue, the lengths the scans reject.
    /// </summary>
    [Fact]
    public void Plan_RejectsInvalidArguments()
    {
        using var stream = _accelerator.CreateStream();
        var builder = new AllocationBuilder(stream);
        Assert.Equal(
            "elementSize",
            Assert.Throws<ArgumentOutOfRangeException>(
                () => builder.AddScanBuffer(0, 10)).ParamName);
        Assert.Equal(
            "length",
            Assert.Throws<ArgumentOutOfRangeException>(
                () => builder.AddScanBuffer<int>(0)).ParamName);
        Assert.Equal(
            "length",
            Assert.Throws<ArgumentOutOfRangeException>(
                () => builder.AddScanBuffer<int>(int.MaxValue + 1L)).ParamName);
        Assert.Equal(0, builder.LengthInBytes);
    }

    /// <summary>
    /// Only Cuda supports the single-pass scan.
    /// </summary>
    [Fact]
    public void SinglePass_IsCudaOnly()
    {
        Assert.False(_accelerator.SupportsSinglePassScan());
        Assert.False(_accelerator.DefaultStream.SupportsSinglePassScan());
    }
}

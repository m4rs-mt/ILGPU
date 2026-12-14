// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortPlanningTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.CodeGeneration.Algorithms;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using System;
using System.Collections.Generic;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// The planners of RadixSort and RadixSortPairs reserve exactly the temporary memory
/// that a sort requests: an arena configured with a plan serves the requests of the
/// sort in the order of the sort and has no byte left. The counters of the buckets
/// and the sums of the counter scan are uint, whatever the element type, and no
/// size depends on a group size. (The execution tests run the sorts with arenas of
/// exactly the plan and of one byte less.)
/// </summary>
public sealed class RadixSortPlanningTests : IDisposable
{
    private readonly Context _context;
    private readonly Accelerator _accelerator;

    public RadixSortPlanningTests()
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

    private static long Bytes<T>(long length) where T : unmanaged =>
        (length + 1) * Interop.SizeOf<T>();

    /// <summary>
    /// Allocates the temporary memory of a radix sort of the given number of
    /// elements of type T in the order of the sort and returns the scopes.
    /// </summary>
    private static void AllocateSort<T>(
        AcceleratorStream stream,
        long length,
        List<IDisposable> scopes)
        where T : unmanaged
    {
        int numCounters = RadixSortKernels.GetNumCounters<
            RadixSortSpecializations.Specialization4>(
            RadixSortKernels.GetNumTiles(length));
        scopes.Add(stream.AllocateTemporary<T>(length));
        scopes.Add(stream.AllocateTemporary<uint>(numCounters * 2L));
        scopes.Add(stream.AllocateTemporary<uint>(
            AlgorithmSupport.GetDefaultNumGroups(stream, numCounters)));
    }

    /// <summary>
    /// Asserts that the configured arena of the stream is used up.
    /// </summary>
    private static void AssertArenaUsedUp(AcceleratorStream stream) =>
        Assert.Null(stream.TryAllocateTemporary<byte>(1));

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(1_000_003)]
    public void ByteKeys_ReserveUIntCounters(long length)
    {
        using var stream = _accelerator.CreateStream();
        var builder = stream.CreateAllocationBuilder();
        builder.AddRadixSortBuffer<byte, RadixSortSpecializations.Specialization4>(
            length);
        int numTiles = (int)((length + 1023) / 1024);
        int numCounters = numTiles * 4;
        int numGroups = AlgorithmSupport.GetDefaultNumGroups(stream, numCounters);
        Assert.Equal(
            Bytes<byte>(length) +
                Bytes<uint>(numCounters * 2L) +
                Bytes<uint>(numGroups),
            builder.LengthInBytes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(1_000_003)]
    public void RadixSortPlan_EqualsTheRequestsOfTheSort(long length)
    {
        using var stream = _accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
        {
            builder.AddRadixSortBuffer<long, RadixSortSpecializations.Specialization4>(
                length);
        }
        var scopes = new List<IDisposable>();
        AllocateSort<long>(stream, length, scopes);
        AssertArenaUsedUp(stream);
        scopes.ForEach(s => s.Dispose());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(1_000_003)]
    public void ElementSizePlan_EqualsTheTypedPlan(long length)
    {
        using var stream = _accelerator.CreateStream();
        var typed = stream.CreateAllocationBuilder();
        typed.AddRadixSortBuffer<short, RadixSortSpecializations.Specialization4>(length);
        var sized = stream.CreateAllocationBuilder();
        sized.AddRadixSortBuffer<RadixSortSpecializations.Specialization4>(2, length);
        Assert.Equal(typed.LengthInBytes, sized.LengthInBytes);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(1_000_003)]
    public void RadixSortPairsPlan_EqualsTheRequestsOfTheSort(long length)
    {
        using var stream = _accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
        {
            builder.AddRadixSortPairsBuffer<
                int,
                (byte, double),
                RadixSortSpecializations.Specialization4>(length);
        }

        // The gathered pairs, then the sort of the pairs
        var scopes = new List<IDisposable>
        {
            stream.AllocateTemporary<(int, (byte, double))>(length),
        };
        AllocateSort<(int, (byte, double))>(stream, length, scopes);
        AssertArenaUsedUp(stream);
        scopes.ForEach(s => s.Dispose());
    }

    /// <summary>
    /// On a device with groups of two threads the plan is still exact: it depends on
    /// the device constants and the length only.
    /// </summary>
    [Fact]
    public void Plan_IsExactOnAnEmulatedDevice()
    {
        using var context = Context.Create(builder => builder.CPU(2));
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var stream = accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
        {
            builder.AddRadixSortBuffer<int, RadixSortSpecializations.Specialization4>(
                5003);
        }
        var scopes = new List<IDisposable>();
        AllocateSort<int>(stream, 5003, scopes);
        AssertArenaUsedUp(stream);
        scopes.ForEach(s => s.Dispose());
    }

    [Fact]
    public void Planners_RejectInvalidLengths()
    {
        using var stream = _accelerator.CreateStream();
        var builder = stream.CreateAllocationBuilder();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            builder.AddRadixSortBuffer<int, RadixSortSpecializations.Specialization4>(0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            builder.AddRadixSortBuffer<RadixSortSpecializations.Specialization4>(
                4,
                uint.MaxValue + 1L));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            builder.AddRadixSortBuffer<RadixSortSpecializations.Specialization4>(0, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            builder.AddRadixSortPairsBuffer<
                int,
                int,
                RadixSortSpecializations.Specialization4>(0));
        Assert.Equal(0, builder.LengthInBytes);
    }

    [Fact]
    public void Tiles_HaveTheFixedSize()
    {
        Assert.Equal(1024, RadixSortKernels.TileSize);
        Assert.Equal(1, RadixSortKernels.GetNumTiles(1));
        Assert.Equal(1, RadixSortKernels.GetNumTiles(1024));
        Assert.Equal(2, RadixSortKernels.GetNumTiles(1025));
        Assert.Equal(4_194_304, RadixSortKernels.GetNumTiles(uint.MaxValue));
        Assert.Equal(
            8,
            RadixSortKernels.GetNumCounters<RadixSortSpecializations.Specialization4>(2));
    }
}

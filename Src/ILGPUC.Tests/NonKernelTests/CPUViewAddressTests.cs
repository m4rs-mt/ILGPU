// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CPUViewAddressTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime.CPU;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the byte offsets that the CPU runtime computes for the per-lane addresses of
/// atomics on view elements. The views are not backed by memory: the helpers only
/// compute addresses and never access them, so offsets beyond 2 GiB can be checked
/// without allocating a buffer of that size.
/// </summary>
public sealed unsafe class CPUViewAddressTests
{
    /// <summary>
    /// The fake base address of the views (never dereferenced).
    /// </summary>
    private const long BaseAddress = 0x1_0000_0000;

    /// <summary>
    /// Element indices whose byte offsets need more than 32 bits for 4- and 8-byte
    /// elements, plus a small control index.
    /// </summary>
    private static readonly int[] LargeIndices =
    [
        3,
        1 << 29,
        (1 << 29) + 7,
        int.MaxValue,
    ];

    private static CPURuntimeView<T> CreateView<T>() where T : unmanaged =>
        new((T*)BaseAddress, long.MaxValue / sizeof(T));

    private static long[] ExpectedAddresses(int elementSize) =>
        Array.ConvertAll(LargeIndices, index => BaseAddress + (long)index * elementSize);

    private static void AssertAddresses(long[] expected, Span<nint> addresses)
    {
        Assert.Equal(expected.Length, addresses.Length);
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], (long)addresses[i]);
    }

    [Fact]
    public void ComputeViewAddresses_IntIndices_UseByteOffsetsBeyond2GiB()
    {
        Span<bool> mask = [true, true, true, true];
        Span<nint> intAddresses = new nint[LargeIndices.Length];
        CPUVectorIntrinsics.ComputeViewAddresses(
            intAddresses, CreateView<int>(), LargeIndices, sizeof(int), mask);
        AssertAddresses(ExpectedAddresses(sizeof(int)), intAddresses);

        Span<nint> doubleAddresses = new nint[LargeIndices.Length];
        CPUVectorIntrinsics.ComputeViewAddresses(
            doubleAddresses, CreateView<double>(), LargeIndices, sizeof(double), mask);
        AssertAddresses(ExpectedAddresses(sizeof(double)), doubleAddresses);
    }

    [Fact]
    public void ComputeViewAddresses_LongIndices_UseByteOffsetsBeyond2GiB()
    {
        Span<bool> mask = [true, true, true, true];
        long[] longIndices = Array.ConvertAll(LargeIndices, index => (long)index);
        Span<nint> addresses = new nint[LargeIndices.Length];
        CPUVectorIntrinsics.ComputeViewAddresses(
            addresses, CreateView<double>(), longIndices, sizeof(double), mask);
        AssertAddresses(ExpectedAddresses(sizeof(double)), addresses);
    }

    [Fact]
    public void ComputeViewAddresses_InactiveLanes_KeepTheirAddresses()
    {
        Span<bool> mask = [true, false, true, false];
        Span<nint> addresses = [-1, -1, -1, -1];
        CPUVectorIntrinsics.ComputeViewAddresses(
            addresses, CreateView<int>(), LargeIndices, sizeof(int), mask);

        long[] expected = ExpectedAddresses(sizeof(int));
        expected[1] = -1;
        expected[3] = -1;
        AssertAddresses(expected, addresses);
    }

    /// <summary>
    /// The lane stride of the lane-view tests: the product with the lane index and
    /// the element size exceeds 32 bits.
    /// </summary>
    private const int LaneStride = 1 << 28;

    private static long[] ExpectedLaneAddresses(int elementSize)
    {
        var expected = new long[LargeIndices.Length];
        for (int i = 0; i < expected.Length; i++)
        {
            expected[i] = BaseAddress +
                ((long)i * LaneStride + LargeIndices[i]) * elementSize;
        }
        return expected;
    }

    [Fact]
    public void ComputeLaneViewAddresses_IntIndices_UseByteOffsetsBeyond2GiB()
    {
        Span<bool> mask = [true, true, true, true];
        Span<nint> intAddresses = new nint[LargeIndices.Length];
        CPUVectorIntrinsics.ComputeLaneViewAddresses(
            intAddresses,
            CreateView<int>(),
            LargeIndices,
            sizeof(int),
            mask,
            LaneStride);
        AssertAddresses(ExpectedLaneAddresses(sizeof(int)), intAddresses);

        Span<nint> doubleAddresses = new nint[LargeIndices.Length];
        CPUVectorIntrinsics.ComputeLaneViewAddresses(
            doubleAddresses,
            CreateView<double>(),
            LargeIndices,
            sizeof(double),
            mask,
            LaneStride);
        AssertAddresses(ExpectedLaneAddresses(sizeof(double)), doubleAddresses);
    }

    [Fact]
    public void ComputeLaneViewAddresses_LongIndices_UseByteOffsetsBeyond2GiB()
    {
        Span<bool> mask = [true, true, true, true];
        long[] longIndices = Array.ConvertAll(LargeIndices, index => (long)index);
        Span<nint> addresses = new nint[LargeIndices.Length];
        CPUVectorIntrinsics.ComputeLaneViewAddresses(
            addresses,
            CreateView<double>(),
            longIndices,
            sizeof(double),
            mask,
            LaneStride);
        AssertAddresses(ExpectedLaneAddresses(sizeof(double)), addresses);
    }

    [Fact]
    public void ComputeLaneViewAddresses_InactiveLanes_KeepTheirAddresses()
    {
        Span<bool> mask = [true, false, true, false];
        Span<nint> addresses = [-1, -1, -1, -1];
        CPUVectorIntrinsics.ComputeLaneViewAddresses(
            addresses,
            CreateView<int>(),
            LargeIndices,
            sizeof(int),
            mask,
            LaneStride);

        long[] expected = ExpectedLaneAddresses(sizeof(int));
        expected[1] = -1;
        expected[3] = -1;
        AssertAddresses(expected, addresses);
    }
}

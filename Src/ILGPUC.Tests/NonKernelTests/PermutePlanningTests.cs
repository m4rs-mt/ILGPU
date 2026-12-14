// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PermutePlanningTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Permutation;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using System;
using System.Runtime.Intrinsics;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// The planners of Permute: the typed planner plans exactly the keys and the pairs
/// sort of the keys and the elements, and the untyped planner, which knows only the
/// element size, plans at least as much for every element type.
/// </summary>
public sealed class PermutePlanningTests : IDisposable
{
    /// <summary>
    /// A 12-byte element aligned to 4 bytes.
    /// </summary>
    private readonly record struct Triple(int A, int B, int C);

    /// <summary>
    /// A 16-byte element aligned to 8 bytes.
    /// </summary>
    private readonly record struct LongPair(long A, long B);

    /// <summary>
    /// A 3-byte element aligned to 1 byte.
    /// </summary>
    private readonly record struct Bytes3(byte A, byte B, byte C);

    private readonly Context _context;
    private readonly Accelerator _accelerator;

    public PermutePlanningTests()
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

    public static TheoryData<long> Lengths => new() { 1L, 2L, 1000L, 1_000_003L };

    /// <summary>
    /// Returns the bytes of the typed plan and of the untyped plan of the same type.
    /// </summary>
    private (long Typed, long Untyped, long Expected) Plan<T>(long length)
        where T : unmanaged
    {
        var stream = _accelerator.DefaultStream;
        var typed = stream.CreateAllocationBuilder();
        typed.AddPermutationBuffer<T>(length);
        var untyped = stream.CreateAllocationBuilder();
        untyped.AddPermutationBuffer(Interop.SizeOf<T>(), length);
        var expected = stream.CreateAllocationBuilder();
        expected.AddBuffer<ulong>(length);
        expected.AddRadixSortPairsBuffer<
            ulong,
            T,
            RadixSortSpecializations.Specialization4>(length);
        return (typed.LengthInBytes, untyped.LengthInBytes, expected.LengthInBytes);
    }

    /// <summary>
    /// Asserts that the typed plan is the keys plus the pairs plan and that the
    /// untyped plan is at least the typed plan.
    /// </summary>
    private void AssertPlans<T>(long length) where T : unmanaged
    {
        var (typed, untyped, expected) = Plan<T>(length);
        Assert.Equal(expected, typed);
        Assert.True(
            untyped >= typed,
            $"{typeof(T).Name}: untyped plan {untyped} < typed plan {typed}");
    }

    [Theory]
    [MemberData(nameof(Lengths))]
    public void Planners_TypedIsExactAndUntypedIsAnUpperBound(long length)
    {
        AssertPlans<byte>(length);
        AssertPlans<short>(length);
        AssertPlans<int>(length);
        AssertPlans<float>(length);
        AssertPlans<long>(length);
        AssertPlans<double>(length);
        AssertPlans<Bytes3>(length);
        AssertPlans<Triple>(length);
        AssertPlans<LongPair>(length);
        AssertPlans<Vector128<float>>(length);
        AssertPlans<Int128>(length);
        AssertPlans<decimal>(length);
    }

    /// <summary>
    /// For element types aligned to at most 8 bytes whose size is not a multiple of
    /// 16, the untyped planner is exact, since the pair is 8 + the element size
    /// rounded up to 8 bytes.
    /// </summary>
    [Fact]
    public void UntypedPlanner_IsExactForSmallAlignments()
    {
        foreach (var (typed, untyped, _) in new[]
        {
            Plan<byte>(1000),
            Plan<int>(1000),
            Plan<long>(1000),
            Plan<Bytes3>(1000),
            Plan<Triple>(1000),
        })
        {
            Assert.Equal(typed, untyped);
        }
    }

    [Theory]
    [InlineData(0, 10L, "elementSize")]
    [InlineData(-1, 10L, "elementSize")]
    [InlineData(4, 0L, "length")]
    [InlineData(4, 1L + uint.MaxValue, "length")]
    public void UntypedPlanner_RejectsInvalidArguments(
        int elementSize,
        long length,
        string paramName)
    {
        var builder = _accelerator.DefaultStream.CreateAllocationBuilder();
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => builder.AddPermutationBuffer(elementSize, length));
        Assert.Equal(paramName, exception.ParamName);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-5L)]
    [InlineData(1L + uint.MaxValue)]
    public void TypedPlanner_RejectsInvalidLengths(long length)
    {
        var builder = _accelerator.DefaultStream.CreateAllocationBuilder();
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => builder.AddPermutationBuffer<int>(length));
        Assert.Equal("length", exception.ParamName);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HostLayoutVerifierTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Tests.Kernels;
using System;
using System.Runtime.CompilerServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies that <see cref="HostLayoutVerifier"/> measures the size, the alignment and
/// the field offsets of value types and rejects layouts that differ in any of them.
/// </summary>
public sealed class HostLayoutVerifierTests
{
    private static readonly Type Pair = typeof((int, long));
    private static readonly Type Nested = typeof((int, (int, int)));

    /// <summary>
    /// The measured layout holds the size, the alignment, the number of fields and
    /// the offsets of the fields, followed by those of the nested value types.
    /// </summary>
    [Fact]
    public void Measure_ReportsSizeAlignmentAndOffsets()
    {
        // The runtime orders the long of the pair first
        Assert.Equal(new[] { 16, 8, 2, 8, 0 }, HostLayoutVerifier.Measure(Pair));

        // The nested pair of ints is aligned to 8 bytes by the runtime
        Assert.Equal(
            new[] { 16, 8, 2, 0, 8, 8, 8, 2, 0, 4 },
            HostLayoutVerifier.Measure(Nested));
    }

    [Fact]
    public void Verify_AcceptsTheMeasuredLayout()
    {
        HostLayoutVerifier.Verify("K", Pair, HostLayoutVerifier.Measure(Pair));
        HostLayoutVerifier.Verify("K", Nested, HostLayoutVerifier.Measure(Nested));
    }

    [Fact]
    public void Verify_RejectsDifferentSizes()
    {
        var expected = HostLayoutVerifier.Measure(Pair);
        expected[0] = 12;
        var exception = Assert.Throws<NotSupportedException>(
            () => HostLayoutVerifier.Verify("TheKernel", Pair, expected));
        Assert.Contains("'TheKernel'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("size is 12", exception.Message, StringComparison.Ordinal);
        Assert.Contains("with 16", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_RejectsDifferentAlignments()
    {
        var expected = HostLayoutVerifier.Measure(Pair);
        expected[1] = 4;
        var exception = Assert.Throws<NotSupportedException>(
            () => HostLayoutVerifier.Verify("K", Pair, expected));
        Assert.Contains("alignment is 4", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// Layouts that keep the size and the alignment but place the fields at other
    /// offsets, such as the pair (int, long) with the int first, are rejected.
    /// </summary>
    [Fact]
    public void Verify_RejectsDifferentOffsets()
    {
        var expected = HostLayoutVerifier.Measure(Pair);
        (expected[3], expected[4]) = (expected[4], expected[3]);
        var exception = Assert.Throws<NotSupportedException>(
            () => HostLayoutVerifier.Verify("K", Pair, expected));
        Assert.Contains(
            "offset of the field",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_RejectsDifferentOffsetsOfNestedTypes()
    {
        var expected = HostLayoutVerifier.Measure(Nested);
        (expected[8], expected[9]) = (expected[9], expected[8]);
        var exception = Assert.Throws<NotSupportedException>(
            () => HostLayoutVerifier.Verify("K", Nested, expected));
        Assert.Contains(
            "System.ValueTuple`2[System.Int32,System.Int32]",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Structures holding tuples are measured field by field.
    /// </summary>
    [Fact]
    public void Measure_ReportsStructuresHoldingTuples()
    {
        var layout = HostLayoutVerifier.Measure(typeof(TupleViewHolder));
        HostLayoutVerifier.Verify("K", typeof(TupleViewHolder), layout);
        Assert.Equal(
            RuntimeHelpers.SizeOf(typeof(TupleViewHolder).TypeHandle),
            layout[0]);
    }

    [Fact]
    public void VerifyViewElement_ResolvesViewFieldsOfStructures()
    {
        var holder = typeof(ViewOfTuplesHolder);
        var expected = HostLayoutVerifier.Measure(Nested);
        HostLayoutVerifier.VerifyViewElement("K", holder, "Inner.V", expected);
        HostLayoutVerifier.VerifyViewElement(
            "K",
            typeof(ArrayView<(int, (int, int))>),
            null,
            expected);

        expected[0] = 24;
        Assert.Throws<NotSupportedException>(
            () => HostLayoutVerifier.VerifyViewElement(
                "K",
                holder,
                "Inner.V",
                expected));
        Assert.Throws<NotSupportedException>(
            () => HostLayoutVerifier.VerifyViewElement("K", holder, "Inner.A", expected));
        Assert.Throws<NotSupportedException>(
            () => HostLayoutVerifier.VerifyViewElement("K", holder, "Missing", expected));
    }

    // Only the types of the fields are inspected, so nothing assigns them.
#pragma warning disable CS0649
    private struct ViewOfTuplesInner
    {
        public int A;
        public ArrayView<(int, (int, int))> V;
    }

    private struct ViewOfTuplesHolder
    {
        public ViewOfTuplesInner Inner;
    }
#pragma warning restore CS0649
}

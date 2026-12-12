// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedVectorIdentityTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using ILGPU.Vectors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that One, MultiplicativeIdentity, Zero and AdditiveIdentity of
/// the 21 fixed-point vector types hold the value 1 (or 0) in every element, so that
/// they are the identities of *, / and +, and that ++ and -- add and subtract 1.
/// </summary>
public sealed class FixedVectorIdentityTests
{
    /// <summary>
    /// The element values of the vectors the identities are applied to: positive,
    /// negative, fractional and zero values, exact in every fixed-point type.
    /// </summary>
    private static readonly double[] LaneValues =
        [3.0, -4.5, 1.25, 0.0, -0.75, 7.0, -2.0, 12.5];

    /// <summary>
    /// Asserts the identities of one fixed-point vector type.
    /// </summary>
    /// <param name="toDouble">The explicit conversion of an element into double.</param>
    /// <param name="fromDouble">The explicit conversion of a double into an element.
    /// </param>
    private static void AssertIdentities<TVector, TElement>(
        Func<TElement, double> toDouble,
        Func<double, TElement> fromDouble)
        where TVector : struct, IVectorType<TVector, TElement>
        where TElement : unmanaged, INumber<TElement>
    {
        var lanes = LaneValues.Take(TVector.Length).ToArray();
        var vector = (TVector)Activator.CreateInstance(
            typeof(TVector),
            lanes.Select(v => (object)fromDouble(v)).ToArray())!;
        Assert.Equal(lanes, vector.AsSpan().ToArray().Select(toDouble));

        // One and MultiplicativeIdentity hold the value 1 in every element
        var one = TVector.One;
        Assert.All(one.AsSpan().ToArray(), e => Assert.Equal(TElement.One, e));
        Assert.All(one.AsSpan().ToArray(), e => Assert.Equal(1.0, toDouble(e)));
        Assert.Equal(TVector.FromScalar(TElement.One), one);
        Assert.Equal(TVector.FromScalar(fromDouble(1.0)), one);
        Assert.Equal(one, TVector.MultiplicativeIdentity);

        // One is the identity of * and /
        Assert.Equal(vector, one * vector);
        Assert.Equal(vector, vector * one);
        Assert.Equal(vector, vector / one);
        Assert.Equal(vector, TVector.MultiplicativeIdentity * vector);

        // ++ and -- add and subtract 1 in every element
        var incremented = vector;
        ++incremented;
        Assert.Equal(
            lanes.Select(v => v + 1.0),
            incremented.AsSpan().ToArray().Select(toDouble));
        var decremented = vector;
        --decremented;
        Assert.Equal(
            lanes.Select(v => v - 1.0),
            decremented.AsSpan().ToArray().Select(toDouble));

        // Zero and AdditiveIdentity hold the value 0 in every element
        var zero = TVector.Zero;
        Assert.All(zero.AsSpan().ToArray(), e => Assert.Equal(TElement.Zero, e));
        Assert.All(zero.AsSpan().ToArray(), e => Assert.Equal(0.0, toDouble(e)));
        Assert.Equal(zero, TVector.AdditiveIdentity);
        Assert.Equal(vector, zero + vector);
        Assert.Equal(vector, vector - zero);
        Assert.Equal(zero, zero * vector);
    }

    private static readonly Dictionary<string, Action> Vectors = new()
    {
        ["FixedInt2DPx2"] = () => AssertIdentities<FixedInt2DPx2, FixedInt2DP>(
            v => (double)v, v => (FixedInt2DP)v),
        ["FixedInt2DPx4"] = () => AssertIdentities<FixedInt2DPx4, FixedInt2DP>(
            v => (double)v, v => (FixedInt2DP)v),
        ["FixedInt2DPx8"] = () => AssertIdentities<FixedInt2DPx8, FixedInt2DP>(
            v => (double)v, v => (FixedInt2DP)v),
        ["FixedInt4DPx2"] = () => AssertIdentities<FixedInt4DPx2, FixedInt4DP>(
            v => (double)v, v => (FixedInt4DP)v),
        ["FixedInt4DPx4"] = () => AssertIdentities<FixedInt4DPx4, FixedInt4DP>(
            v => (double)v, v => (FixedInt4DP)v),
        ["FixedInt4DPx8"] = () => AssertIdentities<FixedInt4DPx8, FixedInt4DP>(
            v => (double)v, v => (FixedInt4DP)v),
        ["FixedInt6DPx2"] = () => AssertIdentities<FixedInt6DPx2, FixedInt6DP>(
            v => (double)v, v => (FixedInt6DP)v),
        ["FixedInt6DPx4"] = () => AssertIdentities<FixedInt6DPx4, FixedInt6DP>(
            v => (double)v, v => (FixedInt6DP)v),
        ["FixedInt6DPx8"] = () => AssertIdentities<FixedInt6DPx8, FixedInt6DP>(
            v => (double)v, v => (FixedInt6DP)v),
        ["FixedLong2DPx2"] = () => AssertIdentities<FixedLong2DPx2, FixedLong2DP>(
            v => (double)v, v => (FixedLong2DP)v),
        ["FixedLong2DPx4"] = () => AssertIdentities<FixedLong2DPx4, FixedLong2DP>(
            v => (double)v, v => (FixedLong2DP)v),
        ["FixedLong2DPx8"] = () => AssertIdentities<FixedLong2DPx8, FixedLong2DP>(
            v => (double)v, v => (FixedLong2DP)v),
        ["FixedLong4DPx2"] = () => AssertIdentities<FixedLong4DPx2, FixedLong4DP>(
            v => (double)v, v => (FixedLong4DP)v),
        ["FixedLong4DPx4"] = () => AssertIdentities<FixedLong4DPx4, FixedLong4DP>(
            v => (double)v, v => (FixedLong4DP)v),
        ["FixedLong4DPx8"] = () => AssertIdentities<FixedLong4DPx8, FixedLong4DP>(
            v => (double)v, v => (FixedLong4DP)v),
        ["FixedLong6DPx2"] = () => AssertIdentities<FixedLong6DPx2, FixedLong6DP>(
            v => (double)v, v => (FixedLong6DP)v),
        ["FixedLong6DPx4"] = () => AssertIdentities<FixedLong6DPx4, FixedLong6DP>(
            v => (double)v, v => (FixedLong6DP)v),
        ["FixedLong6DPx8"] = () => AssertIdentities<FixedLong6DPx8, FixedLong6DP>(
            v => (double)v, v => (FixedLong6DP)v),
        ["FixedLong8DPx2"] = () => AssertIdentities<FixedLong8DPx2, FixedLong8DP>(
            v => (double)v, v => (FixedLong8DP)v),
        ["FixedLong8DPx4"] = () => AssertIdentities<FixedLong8DPx4, FixedLong8DP>(
            v => (double)v, v => (FixedLong8DP)v),
        ["FixedLong8DPx8"] = () => AssertIdentities<FixedLong8DPx8, FixedLong8DP>(
            v => (double)v, v => (FixedLong8DP)v),
    };

    public static TheoryData<string> VectorNames => new(Vectors.Keys);

    /// <summary>
    /// Every fixed-point vector type is listed above.
    /// </summary>
    [Fact]
    public void AllFixedPointVectorTypes_AreTested()
    {
        var fixedVectors = typeof(IVectorType).Assembly.GetExportedTypes()
            .Where(t => t.Namespace == "ILGPU.Vectors" && t.Name.StartsWith(
                "Fixed",
                StringComparison.Ordinal))
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(Vectors.Keys.Order(StringComparer.Ordinal), fixedVectors);
        Assert.Equal(21, Vectors.Count);
    }

    /// <summary>
    /// One and MultiplicativeIdentity hold 1 in every element (regression test
    /// for the identities of the generated vector types) and are the identity
    /// of * and /; Zero and AdditiveIdentity hold 0 and are the identity of +.
    /// </summary>
    [Theory]
    [MemberData(nameof(VectorNames))]
    public void Identities_HoldOneAndZero(string vectorName) => Vectors[vectorName]();
}

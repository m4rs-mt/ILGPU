// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorPredicateTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using ILGPU.Vectors;
using System;
using System.Linq;
using System.Numerics;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that the INumberBase predicates of the integer, fixed-point and
/// floating-point vector types agree with the predicates of their element types: a
/// vector is an integer, normal, odd or even (and so on) exactly when every element
/// is, and it is infinite or NaN when any element is.
/// </summary>
public sealed class VectorPredicateTests
{
    /// <summary>
    /// Element patterns that every element type holds exactly. A vector of length n
    /// takes the first n values of the pattern, repeated.
    /// </summary>
    private static readonly double[][] IntegerPatterns =
    [
        [0.0], [1.0], [2.0], [3.0], [3.0, 5.0, 7.0, 9.0], [3.0, 2.0], [2.0, 3.0],
        [1.0, 0.0], [0.0, 1.0], [2.0, 4.0, 0.0, 6.0], [4.0, 6.0, 8.0, 10.0, 12.0, 14.0,
        16.0, 17.0],
    ];

    /// <summary>
    /// Negative element patterns for the signed element types.
    /// </summary>
    private static readonly double[][] SignedPatterns =
    [
        [-1.0], [-2.0], [-3.0], [-3.0, 3.0], [-2.0, 0.0], [-1.0, 1.0],
    ];

    /// <summary>
    /// Fractional element patterns that the fixed-point and floating-point element
    /// types hold exactly.
    /// </summary>
    private static readonly double[][] FractionalPatterns =
    [
        [0.5], [2.5], [-0.25], [3.0, 0.5], [0.5, 3.0], [2.0, -1.5], [0.75, 0.0],
    ];

    /// <summary>
    /// Asserts every predicate of one vector type for every pattern.
    /// </summary>
    /// <param name="fromDouble">The conversion of a double into an element.</param>
    /// <param name="signed">True if the element type holds negative values.</param>
    /// <param name="fractional">True if the element type holds fractional values.
    /// </param>
    private static void AssertPredicates<TVector, TElement>(
        Func<double, TElement> fromDouble,
        bool signed,
        bool fractional)
        where TVector : struct, IVectorType<TVector, TElement>
        where TElement : unmanaged, INumber<TElement>
    {
        var patterns = IntegerPatterns.AsEnumerable();
        if (signed)
            patterns = patterns.Concat(SignedPatterns);
        if (fractional)
            patterns = patterns.Concat(FractionalPatterns);

        foreach (var pattern in patterns)
        {
            var lanes = Enumerable.Range(0, TVector.Length)
                .Select(i => fromDouble(pattern[i % pattern.Length]))
                .ToArray();
            var vector = (TVector)Activator.CreateInstance(
                typeof(TVector),
                lanes.Select(v => (object)v).ToArray())!;
            Assert.Equal(lanes, vector.AsSpan().ToArray());

            var name = $"{typeof(TVector).Name}({string.Join(", ", lanes)})";
            void All(string predicate, Func<TVector, bool> ofVector,
                Func<TElement, bool> ofElement) =>
                Assert.True(
                    lanes.All(ofElement) == ofVector(vector),
                    $"{predicate}({name}) is {ofVector(vector)}");
            void Any(string predicate, Func<TVector, bool> ofVector,
                Func<TElement, bool> ofElement) =>
                Assert.True(
                    lanes.Any(ofElement) == ofVector(vector),
                    $"{predicate}({name}) is {ofVector(vector)}");

            All("IsCanonical", TVector.IsCanonical, TElement.IsCanonical);
            All("IsComplexNumber", TVector.IsComplexNumber,
                TElement.IsComplexNumber);
            All("IsEvenInteger", TVector.IsEvenInteger,
                TElement.IsEvenInteger);
            All("IsFinite", TVector.IsFinite, TElement.IsFinite);
            All("IsImaginaryNumber", TVector.IsImaginaryNumber,
                TElement.IsImaginaryNumber);
            Any("IsInfinity", TVector.IsInfinity, TElement.IsInfinity);
            All("IsInteger", TVector.IsInteger, TElement.IsInteger);
            Any("IsNaN", TVector.IsNaN, TElement.IsNaN);
            All("IsNegative", TVector.IsNegative, TElement.IsNegative);
            Any("IsNegativeInfinity", TVector.IsNegativeInfinity,
                TElement.IsNegativeInfinity);
            All("IsNormal", TVector.IsNormal, TElement.IsNormal);
            All("IsOddInteger", TVector.IsOddInteger,
                TElement.IsOddInteger);
            All("IsPositive", TVector.IsPositive, TElement.IsPositive);
            Any("IsPositiveInfinity", TVector.IsPositiveInfinity,
                TElement.IsPositiveInfinity);
            All("IsRealNumber", TVector.IsRealNumber,
                TElement.IsRealNumber);
            All("IsSubnormal", TVector.IsSubnormal, TElement.IsSubnormal);
            All("IsZero", TVector.IsZero, TElement.IsZero);
        }
    }

    /// <summary>
    /// The fixed-point vectors: 0.5 is not an integer, a zero element is not normal,
    /// and even elements are not odd.
    /// </summary>
    [Fact]
    public void FixedPointVectors()
    {
        AssertPredicates<FixedInt2DPx2, FixedInt2DP>(v => (FixedInt2DP)v, true, true);
        AssertPredicates<FixedInt2DPx4, FixedInt2DP>(v => (FixedInt2DP)v, true, true);
        AssertPredicates<FixedInt2DPx8, FixedInt2DP>(v => (FixedInt2DP)v, true, true);
        AssertPredicates<FixedInt4DPx2, FixedInt4DP>(v => (FixedInt4DP)v, true, true);
        AssertPredicates<FixedInt4DPx4, FixedInt4DP>(v => (FixedInt4DP)v, true, true);
        AssertPredicates<FixedInt4DPx8, FixedInt4DP>(v => (FixedInt4DP)v, true, true);
        AssertPredicates<FixedInt6DPx2, FixedInt6DP>(v => (FixedInt6DP)v, true, true);
        AssertPredicates<FixedInt6DPx4, FixedInt6DP>(v => (FixedInt6DP)v, true, true);
        AssertPredicates<FixedInt6DPx8, FixedInt6DP>(v => (FixedInt6DP)v, true, true);
        AssertPredicates<FixedLong2DPx2, FixedLong2DP>(v => (FixedLong2DP)v, true, true);
        AssertPredicates<FixedLong2DPx4, FixedLong2DP>(v => (FixedLong2DP)v, true, true);
        AssertPredicates<FixedLong2DPx8, FixedLong2DP>(v => (FixedLong2DP)v, true, true);
        AssertPredicates<FixedLong4DPx2, FixedLong4DP>(v => (FixedLong4DP)v, true, true);
        AssertPredicates<FixedLong4DPx4, FixedLong4DP>(v => (FixedLong4DP)v, true, true);
        AssertPredicates<FixedLong4DPx8, FixedLong4DP>(v => (FixedLong4DP)v, true, true);
        AssertPredicates<FixedLong6DPx2, FixedLong6DP>(v => (FixedLong6DP)v, true, true);
        AssertPredicates<FixedLong6DPx4, FixedLong6DP>(v => (FixedLong6DP)v, true, true);
        AssertPredicates<FixedLong6DPx8, FixedLong6DP>(v => (FixedLong6DP)v, true, true);
        AssertPredicates<FixedLong8DPx2, FixedLong8DP>(v => (FixedLong8DP)v, true, true);
        AssertPredicates<FixedLong8DPx4, FixedLong8DP>(v => (FixedLong8DP)v, true, true);
        AssertPredicates<FixedLong8DPx8, FixedLong8DP>(v => (FixedLong8DP)v, true, true);
    }

    /// <summary>
    /// The integer vectors: a zero element is not normal, and even elements are not
    /// odd.
    /// </summary>
    [Fact]
    public void IntegerVectors()
    {
        AssertPredicates<Int8x2, sbyte>(v => (sbyte)v, true, false);
        AssertPredicates<Int8x4, sbyte>(v => (sbyte)v, true, false);
        AssertPredicates<Int8x8, sbyte>(v => (sbyte)v, true, false);
        AssertPredicates<Int16x2, short>(v => (short)v, true, false);
        AssertPredicates<Int16x4, short>(v => (short)v, true, false);
        AssertPredicates<Int16x8, short>(v => (short)v, true, false);
        AssertPredicates<Int32x2, int>(v => (int)v, true, false);
        AssertPredicates<Int32x4, int>(v => (int)v, true, false);
        AssertPredicates<Int32x8, int>(v => (int)v, true, false);
        AssertPredicates<Int64x2, long>(v => (long)v, true, false);
        AssertPredicates<Int64x4, long>(v => (long)v, true, false);
        AssertPredicates<Int64x8, long>(v => (long)v, true, false);
        AssertPredicates<UInt8x2, byte>(v => (byte)v, false, false);
        AssertPredicates<UInt8x4, byte>(v => (byte)v, false, false);
        AssertPredicates<UInt8x8, byte>(v => (byte)v, false, false);
        AssertPredicates<UInt16x2, ushort>(v => (ushort)v, false, false);
        AssertPredicates<UInt16x4, ushort>(v => (ushort)v, false, false);
        AssertPredicates<UInt16x8, ushort>(v => (ushort)v, false, false);
        AssertPredicates<UInt32x2, uint>(v => (uint)v, false, false);
        AssertPredicates<UInt32x4, uint>(v => (uint)v, false, false);
        AssertPredicates<UInt32x8, uint>(v => (uint)v, false, false);
        AssertPredicates<UInt64x2, ulong>(v => (ulong)v, false, false);
        AssertPredicates<UInt64x4, ulong>(v => (ulong)v, false, false);
        AssertPredicates<UInt64x8, ulong>(v => (ulong)v, false, false);
    }

    /// <summary>
    /// The floating-point vectors, whose predicates were already those of the
    /// elements.
    /// </summary>
    [Fact]
    public void FloatingPointVectors()
    {
        AssertPredicates<Float16x2, Half>(v => (Half)v, true, true);
        AssertPredicates<Float16x4, Half>(v => (Half)v, true, true);
        AssertPredicates<Float16x8, Half>(v => (Half)v, true, true);
        AssertPredicates<Float32x2, float>(v => (float)v, true, true);
        AssertPredicates<Float32x4, float>(v => (float)v, true, true);
        AssertPredicates<Float32x8, float>(v => (float)v, true, true);
        AssertPredicates<Float64x2, double>(v => (double)v, true, true);
        AssertPredicates<Float64x4, double>(v => (double)v, true, true);
        AssertPredicates<Float64x8, double>(v => (double)v, true, true);
    }

    /// <summary>
    /// The cases of the original report, spelled out.
    /// </summary>
    [Fact]
    public void ReportedCases()
    {
        var half = (FixedInt2DP)0.5;
        Assert.False(FixedInt2DP.IsInteger(half));
        Assert.False(FixedInt2DPx2.IsInteger(FixedInt2DPx2.FromScalar(half)));
        Assert.False(FixedInt2DPx2.IsOddInteger(FixedInt2DPx2.FromScalar(half)));

        Assert.False(FixedInt2DP.IsNormal(FixedInt2DP.Zero));
        Assert.False(FixedInt2DPx2.IsNormal(FixedInt2DPx2.Zero));
        Assert.True(FixedInt2DPx2.IsNormal(FixedInt2DPx2.One));

        var two = (FixedLong8DP)2.0;
        Assert.False(FixedLong8DPx4.IsOddInteger(FixedLong8DPx4.FromScalar(two)));
        Assert.True(FixedLong8DPx4.IsEvenInteger(FixedLong8DPx4.FromScalar(two)));
        Assert.True(FixedLong8DPx4.IsOddInteger(FixedLong8DPx4.FromScalar(
            (FixedLong8DP)3.0)));

        Assert.False(Int32x4.IsNormal(Int32x4.Zero));
        Assert.True(Int32x4.IsNormal(Int32x4.One));
        Assert.False(Int32x4.IsOddInteger(Int32x4.FromScalar(2)));
        Assert.True(Int32x4.IsOddInteger(Int32x4.FromScalar(-3)));
        Assert.True(Int32x4.IsInteger(Int32x4.FromScalar(2)));
        Assert.False(UInt8x2.IsNormal(UInt8x2.Zero));
        Assert.False(UInt64x8.IsOddInteger(UInt64x8.FromScalar(2UL)));
    }
}

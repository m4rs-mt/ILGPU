// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorEqualityTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using ILGPU.Vectors;
using System;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that the equality members of the vector types behave exactly
/// like the members a record generates: each vector is compared with a record of
/// the same fields that keeps the generated members.
/// </summary>
public sealed class VectorEqualityTests
{
    private readonly record struct Float32x4Record(float X, float Y, float Z, float W)
        : IEqualityOperators<Float32x4Record, Float32x4Record, bool>;
    private readonly record struct Float16x2Record(Half X, Half Y)
        : IEqualityOperators<Float16x2Record, Float16x2Record, bool>;
    private readonly record struct Float64x2Record(double X, double Y)
        : IEqualityOperators<Float64x2Record, Float64x2Record, bool>;
    private readonly record struct Int32x2Record(int X, int Y)
        : IEqualityOperators<Int32x2Record, Int32x2Record, bool>;
    private readonly record struct UInt8x8Record(
        byte X, byte Y, byte Z, byte W, byte I, byte J, byte K, byte L)
        : IEqualityOperators<UInt8x8Record, UInt8x8Record, bool>;
    private readonly record struct FixedInt2DPx2Record(FixedInt2DP X, FixedInt2DP Y)
        : IEqualityOperators<FixedInt2DPx2Record, FixedInt2DPx2Record, bool>;

    /// <summary>
    /// The float values: zeros of both signs, NaNs with different payloads,
    /// infinities and ordinary numbers.
    /// </summary>
    private static readonly double[] FloatValues =
    [
        0.0, -0.0, 1.0, -1.0, double.NaN, BitConverter.Int64BitsToDouble(
            0x7FF8000000000001), double.PositiveInfinity, double.NegativeInfinity,
        2.5,
    ];

    private static readonly int[] IntValues =
        [0, 1, -1, 2, int.MinValue, int.MaxValue];

    /// <summary>
    /// Compares ==, !=, Equals(T), Equals(object) and GetHashCode of every pair of
    /// vectors with the same members of the corresponding records.
    /// </summary>
    private static void AssertRecordEquality<TVector, TRecord>(
        TVector[] vectors,
        TRecord[] records)
        where TVector : struct, IEquatable<TVector>,
            IEqualityOperators<TVector, TVector, bool>
        where TRecord : struct, IEquatable<TRecord>,
            IEqualityOperators<TRecord, TRecord, bool>
    {
        Assert.Equal(records.Length, vectors.Length);
        for (int i = 0; i < vectors.Length; ++i)
        {
            var vector = vectors[i];
            var record = records[i];
            Assert.Equal(record.GetHashCode(), vector.GetHashCode());
            Assert.False(vector.Equals((object?)null));
            Assert.False(vector.Equals((object)record));
            for (int j = 0; j < vectors.Length; ++j)
            {
                var expected = record.Equals(records[j]);
                Assert.Equal(expected, vector.Equals(vectors[j]));
                Assert.Equal(expected, vector.Equals((object)vectors[j]));
                Assert.Equal(record == records[j], vector == vectors[j]);
                Assert.Equal(record != records[j], vector != vectors[j]);
                Assert.Equal(expected, vector == vectors[j]);
            }
        }
    }

    private static (T, T)[] Pairs<T>(T[] values) =>
        values.SelectMany(x => values.Select(y => (x, y))).ToArray();

    [Fact]
    public void Float32x4_MatchesRecordEquality()
    {
        var pairs = Pairs(FloatValues.Select(v => (float)v).ToArray());
        AssertRecordEquality(
            pairs.Select(p => new Float32x4(p.Item1, 1.0f, p.Item2, -0.0f)).ToArray(),
            pairs.Select(p => new Float32x4Record(p.Item1, 1.0f, p.Item2, -0.0f))
                .ToArray());
    }

    [Fact]
    public void Float16x2_MatchesRecordEquality()
    {
        var pairs = Pairs(FloatValues.Select(v => (Half)v)
            .Append(BitConverter.UInt16BitsToHalf(0x7E01))
            .ToArray());
        AssertRecordEquality(
            pairs.Select(p => new Float16x2(p.Item1, p.Item2)).ToArray(),
            pairs.Select(p => new Float16x2Record(p.Item1, p.Item2)).ToArray());
    }

    [Fact]
    public void Float64x2_MatchesRecordEquality()
    {
        var pairs = Pairs(FloatValues);
        AssertRecordEquality(
            pairs.Select(p => new Float64x2(p.Item1, p.Item2)).ToArray(),
            pairs.Select(p => new Float64x2Record(p.Item1, p.Item2)).ToArray());
    }

    [Fact]
    public void Int32x2_MatchesRecordEquality()
    {
        var pairs = Pairs(IntValues);
        AssertRecordEquality(
            pairs.Select(p => new Int32x2(p.Item1, p.Item2)).ToArray(),
            pairs.Select(p => new Int32x2Record(p.Item1, p.Item2)).ToArray());
    }

    [Fact]
    public void UInt8x8_MatchesRecordEquality()
    {
        var pairs = Pairs(IntValues.Select(v => (byte)v).Distinct().ToArray());
        AssertRecordEquality(
            pairs.Select(p => new UInt8x8(p.Item1, 0, 1, 2, 3, 4, 5, p.Item2))
                .ToArray(),
            pairs.Select(p => new UInt8x8Record(p.Item1, 0, 1, 2, 3, 4, 5, p.Item2))
                .ToArray());
    }

    [Fact]
    public void FixedInt2DPx2_MatchesRecordEquality()
    {
        var pairs = Pairs(IntValues.Select(v => new FixedInt2DP(v)).ToArray());
        AssertRecordEquality(
            pairs.Select(p => new FixedInt2DPx2(p.Item1, p.Item2)).ToArray(),
            pairs.Select(p => new FixedInt2DPx2Record(p.Item1, p.Item2)).ToArray());
    }

    /// <summary>
    /// The vector types stay records: ToString, Deconstruct and with expressions
    /// are unchanged.
    /// </summary>
    [Fact]
    public void VectorTypes_StayRecords()
    {
        var vector = new Float32x4(1.0f, float.NaN, -0.0f, 4.0f);
        var (x, y, z, w) = vector;
        Assert.Equal(1.0f, x);
        Assert.True(float.IsNaN(y));
        Assert.True(float.IsNegative(z));
        Assert.Equal(4.0f, w);
        Assert.Equal(
            new Float32x4(1.0f, float.NaN, 2.0f, 4.0f),
            vector with { Z = 2.0f });
        Assert.Equal(
            new Float32x4Record(1.0f, float.NaN, -0.0f, 4.0f),
            new Float32x4Record(x, y, z, w));
        Assert.Equal($"{1.0f}, {float.NaN}, {-0.0f}, {4.0f}", vector.ToString());
    }

    /// <summary>
    /// Every vector type declares Equals(T) and GetHashCode itself, so that no
    /// vector type falls back to the generated equality, which uses
    /// EqualityComparer{T}.Default and does not compile in kernels.
    /// </summary>
    [Fact]
    public void EveryVectorType_DeclaresEquality()
    {
        var vectorTypes = typeof(IVectorType<,>).Assembly.GetTypes()
            .Where(type => type.IsValueType && type.Namespace == "ILGPU.Vectors" &&
                type.GetInterfaces().Any(i => i.IsGenericType &&
                    i.GetGenericTypeDefinition() == typeof(IVectorType<,>)))
            .ToArray();

        // The vector types are named <element type>x<lanes>: every such struct
        // is found by the reflection above, whatever their number
        var namedTypes = typeof(IVectorType<,>).Assembly.GetTypes()
            .Where(type => type.IsValueType && type.Namespace == "ILGPU.Vectors" &&
                Regex.IsMatch(type.Name, "x[248]$"))
            .ToArray();
        Assert.NotEmpty(vectorTypes);
        Assert.Equal(
            namedTypes.Select(type => type.FullName).Order(),
            vectorTypes.Select(type => type.FullName).Order());
        foreach (var type in vectorTypes)
        {
            var equals = type.GetMethod(
                nameof(Equals),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                [type]);
            Assert.NotNull(equals);
            Assert.Null(equals.GetCustomAttribute<CompilerGeneratedAttribute>());
            var hashCode = type.GetMethod(
                nameof(GetHashCode),
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly,
                Type.EmptyTypes);
            Assert.NotNull(hashCode);
            Assert.Null(hashCode.GetCustomAttribute<CompilerGeneratedAttribute>());
        }
    }
}

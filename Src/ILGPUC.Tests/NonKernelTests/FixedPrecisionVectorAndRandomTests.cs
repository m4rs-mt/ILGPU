// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedPrecisionVectorAndRandomTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using ILGPU.Random;
using ILGPU.Vectors;
using System.Globalization;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Smoke tests for the vectorized fixed-precision wrappers and for the
/// <see cref="RandomExtensions"/> overloads that produce fixed-precision values.
/// Vector operators delegate per-element to the scalar operators verified by
/// <see cref="FixedPrecisionTests"/>; these tests just confirm the delegation
/// is wired up correctly.
/// </summary>
public sealed class FixedPrecisionVectorAndRandomTests
{
    // -----------------------------------------------------------------------------------
    // Vector arithmetic — operators apply element-wise
    // -----------------------------------------------------------------------------------

    [Fact]
    public void VectorAdd_AppliesElementWise()
    {
        var a = new FixedInt2DPx2(new FixedInt2DP(150), new FixedInt2DP(250));
        var b = new FixedInt2DPx2(new FixedInt2DP(50), new FixedInt2DP(125));
        var sum = a + b;
        Assert.Equal(new FixedInt2DP(200), sum.X);
        Assert.Equal(new FixedInt2DP(375), sum.Y);
    }

    [Fact]
    public void VectorMul_AppliesElementWise_PreservingFixedPointSemantics()
    {
        // 1.50 * 2.00 = 3.00 ; 0.50 * 4.00 = 2.00
        var a = new FixedInt2DPx2(new FixedInt2DP(150), new FixedInt2DP(50));
        var b = new FixedInt2DPx2(new FixedInt2DP(200), new FixedInt2DP(400));
        var product = a * b;
        Assert.Equal(new FixedInt2DP(300), product.X);
        Assert.Equal(new FixedInt2DP(200), product.Y);
    }

    [Fact]
    public void VectorNeg_AppliesElementWise()
    {
        var a = new FixedInt2DPx2(new FixedInt2DP(150), new FixedInt2DP(-50));
        var neg = -a;
        Assert.Equal(new FixedInt2DP(-150), neg.X);
        Assert.Equal(new FixedInt2DP(50), neg.Y);
    }

    [Fact]
    public void VectorEquality_RecordStructComparesPerField()
    {
        var a = new FixedInt2DPx2(new FixedInt2DP(150), new FixedInt2DP(250));
        var b = new FixedInt2DPx2(new FixedInt2DP(150), new FixedInt2DP(250));
        var c = new FixedInt2DPx2(new FixedInt2DP(150), new FixedInt2DP(251));
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void VectorFromScalar_BroadcastsToAllLanes()
    {
        var v = FixedInt2DPx2.FromScalar(new FixedInt2DP(150));
        Assert.Equal(new FixedInt2DP(150), v.X);
        Assert.Equal(new FixedInt2DP(150), v.Y);
    }

    [Fact]
    public void VectorToString_FormatsAllLanes()
    {
        var v = new FixedInt2DPx2(new FixedInt2DP(150), new FixedInt2DP(-50));
        // X.ToString() invokes the scalar formatter; -50 must render as "-0.50".
        Assert.Equal(
            "1.50, -0.50",
            v.ToString(null, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void LongVectorAdd_AppliesElementWise()
    {
        var a = new FixedLong2DPx2(new FixedLong2DP(150), new FixedLong2DP(250));
        var b = new FixedLong2DPx2(new FixedLong2DP(50), new FixedLong2DP(125));
        var sum = a + b;
        Assert.Equal(new FixedLong2DP(200), sum.X);
        Assert.Equal(new FixedLong2DP(375), sum.Y);
    }

    // -----------------------------------------------------------------------------------
    // RandomExtensions.Next for fixed-precision types
    //
    // The bounds are inclusive lower / exclusive upper, expressed as fixed-precision
    // values. Internally each call delegates to the long Next overload on raw values
    // and re-wraps via the record-struct constructor, so neither path goes through
    // the conversion operators.
    // -----------------------------------------------------------------------------------

    [Fact]
    public void RandomNext_FixedInt2DP_StaysWithinBounds()
    {
        var rng = XorShift32.Create(new System.Random(42));
        var min = new FixedInt2DP(150);  // 1.50
        var max = new FixedInt2DP(550);  // 5.50
        for (int i = 0; i < 1000; i++)
        {
            var sample = RandomExtensions.Next(ref rng, min, max);
            Assert.InRange(sample.RawValue, min.RawValue, max.RawValue - 1);
        }
    }

    [Fact]
    public void RandomNext_FixedLong4DP_StaysWithinBounds()
    {
        var rng = XorShift32.Create(new System.Random(123));
        var min = new FixedLong4DP(-10_000L); // -1.0000
        var max = new FixedLong4DP(10_000L);  //  1.0000
        for (int i = 0; i < 1000; i++)
        {
            var sample = RandomExtensions.Next(ref rng, min, max);
            Assert.InRange(sample.RawValue, min.RawValue, max.RawValue - 1L);
        }
    }

    [Fact]
    public void RandomNext_FixedInt6DP_IsDeterministicForSeed()
    {
        var rng1 = XorShift32.Create(new System.Random(7));
        var rng2 = XorShift32.Create(new System.Random(7));
        var min = new FixedInt6DP(0);
        var max = new FixedInt6DP(1_000_000); // 1.000000
        for (int i = 0; i < 32; i++)
        {
            var a = RandomExtensions.Next(ref rng1, min, max);
            var b = RandomExtensions.Next(ref rng2, min, max);
            Assert.Equal(a, b);
        }
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedIntVectorTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using ILGPU.Vectors;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that the element-wise functions of the fixed-point vector types
/// compute with the raw values of the elements and keep their scale.
/// </summary>
public sealed class FixedIntVectorTests
{
    /// <summary>
    /// Abs, Min and Max of the fixed-point vector types compute with the raw values
    /// of the elements and keep their scale.
    /// </summary>
    [Fact]
    public void VectorMinMaxAbsKeepScale()
    {
        var x = new FixedInt2DPx2(new FixedInt2DP(-75), new FixedInt2DP(30));
        var y = new FixedInt2DPx2(new FixedInt2DP(-30), new FixedInt2DP(-15));
        Assert.Equal(
            new FixedInt2DPx2(new FixedInt2DP(75), new FixedInt2DP(30)),
            FixedInt2DPx2.Abs(x));
        Assert.Equal(
            new FixedInt2DPx2(new FixedInt2DP(-75), new FixedInt2DP(-15)),
            FixedInt2DPx2.Min(x, y));
        Assert.Equal(
            new FixedInt2DPx2(new FixedInt2DP(-30), new FixedInt2DP(30)),
            FixedInt2DPx2.Max(x, y));

        var lx = new FixedLong8DPx2(
            new FixedLong8DP(-75000000000L), new FixedLong8DP(30));
        var ly = new FixedLong8DPx2(
            new FixedLong8DP(-30000000000L), new FixedLong8DP(-15));
        Assert.Equal(
            new FixedLong8DPx2(new FixedLong8DP(75000000000L), new FixedLong8DP(30)),
            FixedLong8DPx2.Abs(lx));
        Assert.Equal(
            new FixedLong8DPx2(new FixedLong8DP(-75000000000L), new FixedLong8DP(-15)),
            FixedLong8DPx2.Min(lx, ly));
        Assert.Equal(
            new FixedLong8DPx2(new FixedLong8DP(-30000000000L), new FixedLong8DP(30)),
            FixedLong8DPx2.Max(lx, ly));
    }
}

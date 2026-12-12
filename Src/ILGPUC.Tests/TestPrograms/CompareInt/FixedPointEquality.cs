// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedPointEquality.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: FixedPointEquality
// ==, != and Equals of the fixed-point types compare their raw values, as on the
// host. The same holds for Equals and == called through generic constraints, and
// GetHashCode returns the hash code of the raw value. Each lane prints one bit
// mask per fixed-point type: 1 (==), 2 (!=), 4 (Equals), 8 (IEquatable<T>.Equals),
// 16 (IEqualityOperators<T, T, bool>.==) and 32 (equal hash codes). Equal values
// print 61 and different values print 2, except for long.MaxValue and
// long.MinValue, whose hash codes are equal (34).
// Expected output per lane: FixedInt2DP, FixedInt4DP, FixedInt6DP, FixedLong2DP,
// FixedLong4DP, FixedLong6DP, FixedLong8DP
//   61 x7, 2 x7, 61 x7, 61 61 61 2 2 2 2, 2 x7, 2 2 2 34 34 34 34,
//   61 61 61 2 2 2 2

using System;
using System.Numerics;
using ILGPU;
using ILGPU.FixedPrecision;
using ILGPU.Runtime;

static class Kernels
{
    internal static bool GenericEquals<T>(T a, T b) where T : IEquatable<T> =>
        a.Equals(b);

    internal static bool GenericEqualsOperator<T>(T a, T b)
        where T : IEqualityOperators<T, T, bool> =>
        a == b;

    internal static long Mask<T>(T a, T b)
        where T : IEquatable<T>, IEqualityOperators<T, T, bool> =>
        (GenericEquals(a, b) ? 8 : 0) | (GenericEqualsOperator(a, b) ? 16 : 0);

    internal static long Mask(FixedInt2DP a, FixedInt2DP b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<FixedInt2DP>(a, b) |
        (a.GetHashCode() == b.GetHashCode() ? 32 : 0);

    internal static long Mask(FixedInt4DP a, FixedInt4DP b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<FixedInt4DP>(a, b) |
        (a.GetHashCode() == b.GetHashCode() ? 32 : 0);

    internal static long Mask(FixedInt6DP a, FixedInt6DP b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<FixedInt6DP>(a, b) |
        (a.GetHashCode() == b.GetHashCode() ? 32 : 0);

    internal static long Mask(FixedLong2DP a, FixedLong2DP b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<FixedLong2DP>(a, b) |
        (a.GetHashCode() == b.GetHashCode() ? 32 : 0);

    internal static long Mask(FixedLong4DP a, FixedLong4DP b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<FixedLong4DP>(a, b) |
        (a.GetHashCode() == b.GetHashCode() ? 32 : 0);

    internal static long Mask(FixedLong6DP a, FixedLong6DP b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<FixedLong6DP>(a, b) |
        (a.GetHashCode() == b.GetHashCode() ? 32 : 0);

    internal static long Mask(FixedLong8DP a, FixedLong8DP b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) | Mask<FixedLong8DP>(a, b) |
        (a.GetHashCode() == b.GetHashCode() ? 32 : 0);

    public static void FixedPointEqualityKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int ia = ints[index * 2];
        int ib = ints[index * 2 + 1];
        long la = longs[index * 2];
        long lb = longs[index * 2 + 1];
        output[index * 7] = Mask(new FixedInt2DP(ia), new FixedInt2DP(ib));
        output[index * 7 + 1] = Mask(new FixedInt4DP(ia), new FixedInt4DP(ib));
        output[index * 7 + 2] = Mask(new FixedInt6DP(ia), new FixedInt6DP(ib));
        output[index * 7 + 3] = Mask(new FixedLong2DP(la), new FixedLong2DP(lb));
        output[index * 7 + 4] = Mask(new FixedLong4DP(la), new FixedLong4DP(lb));
        output[index * 7 + 5] = Mask(new FixedLong6DP(la), new FixedLong6DP(lb));
        output[index * 7 + 6] = Mask(new FixedLong8DP(la), new FixedLong8DP(lb));
    }
}

static class Program
{
    internal const int NumLanes = 7;

    // Per lane: the raw values a and b of the FixedInt types.
    internal static readonly int[] Ints =
    [
        1, 1,
        1, 2,
        int.MinValue, int.MinValue,
        0, 0,
        -1, 1,
        int.MaxValue, int.MinValue,
        int.MaxValue, int.MaxValue,
    ];

    // Per lane: the raw values a and b of the FixedLong types. Lanes 3 and 6
    // differ only in the upper 32 bits.
    internal static readonly long[] Longs =
    [
        1L, 1L,
        1L, 2L,
        long.MinValue, long.MinValue,
        0L, 0x1_0000_0000L,
        -1L, 1L,
        long.MaxValue, long.MinValue,
        -1L, 0xFFFF_FFFFL,
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var ints = stream.Allocate1D(Ints);
        using var longs = stream.Allocate1D(Longs);
        using var output = stream.Allocate1D<long>(NumLanes * 7);
        stream.Launch((Index1D)NumLanes, index => Kernels.FixedPointEqualityKernel(index, ints.View, longs.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RecordStructEquality.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: RecordStructEquality
// ==, != and Equals of KernelIndex, KernelSize and XMath.IntegerParts compare their
// fields, as on the host, also when Equals is called through IEquatable<T>.
// GetHashCode returns the hash code a record generates. Each lane prints one bit
// mask per type, 1 (==), 2 (!=), 4 (Equals), 8 (IEquatable<T>.Equals) and 16 (equal
// hash codes), followed by the hash code of the first value of each type.
// KernelIndex and KernelSize are built from (Longs[2i], Ints[2i]) and
// (Longs[2i + 1], Ints[2i + 1]); IntegerParts is XMath.Decompose of both longs.
// Expected output per lane: mask KernelIndex, mask KernelSize, mask IntegerParts,
// hash KernelIndex, hash KernelSize, hash IntegerParts
//   0: 29 29 29 -1521134293 -1521134293 -1521134295
//   1: 2 2 29 -1521134293 -1521134293 -1521134295
//   2: 2 2 2 -1521134293 -1521134293 -1521134295
//   3: 2 2 2 0 0 0
//   4: 29 29 29 -1 -1 1521134294
//   5: 18 18 2 0 0 -626349354
//   6: 2 2 2 984263124 984263124 984263117
//   7: 18 18 2 -268435580 -268435580 1252698707

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal static bool GenericEquals<T>(T a, T b) where T : IEquatable<T> =>
        a.Equals(b);

    internal static long Mask(KernelIndex a, KernelIndex b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) |
        (GenericEquals(a, b) ? 8 : 0) | (a.GetHashCode() == b.GetHashCode() ? 16 : 0);

    internal static long Mask(KernelSize a, KernelSize b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) |
        (GenericEquals(a, b) ? 8 : 0) | (a.GetHashCode() == b.GetHashCode() ? 16 : 0);

    internal static long Mask(XMath.IntegerParts a, XMath.IntegerParts b) =>
        (a == b ? 1 : 0) | (a != b ? 2 : 0) | (a.Equals(b) ? 4 : 0) |
        (GenericEquals(a, b) ? 8 : 0) | (a.GetHashCode() == b.GetHashCode() ? 16 : 0);

    public static void RecordStructEqualityKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> longs,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        long la = longs[index * 2];
        long lb = longs[index * 2 + 1];
        int ia = ints[index * 2];
        int ib = ints[index * 2 + 1];
        var indexA = new KernelIndex(la, ia);
        var sizeA = new KernelSize(la, ia);
        var partsA = XMath.Decompose(la);
        output[index * 6] = Mask(indexA, new KernelIndex(lb, ib));
        output[index * 6 + 1] = Mask(sizeA, new KernelSize(lb, ib));
        output[index * 6 + 2] = Mask(partsA, XMath.Decompose(lb));
        output[index * 6 + 3] = indexA.GetHashCode();
        output[index * 6 + 4] = sizeA.GetHashCode();
        output[index * 6 + 5] = partsA.GetHashCode();
    }
}

static class Program
{
    internal const int NumLanes = 8;

    // Per lane: the first and second long field. Lane 3 differs only in the upper
    // 32 bits, and lane 7 swaps the lower and upper 32 bits, which gives equal
    // long hash codes.
    internal static readonly long[] Longs =
    [
        1L, 1L,
        1L, 1L,
        1L, 2L,
        0L, 0x1_0000_0000L,
        -1L, -1L,
        long.MaxValue, long.MinValue,
        5L, 7L,
        0x1_0000_0002L, 0x2_0000_0001L,
    ];

    // Per lane: the first and second int field. In lane 5 the first values have
    // the same hash codes as the second ones, since long.MaxValue and
    // long.MinValue have equal hash codes. In lane 6 the second values swap the
    // two fields of the first ones.
    internal static readonly int[] Ints =
    [
        2, 2,
        2, 3,
        2, 2,
        0, 0,
        -1, -1,
        int.MinValue, int.MinValue,
        7, 5,
        9, 9,
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var longs = stream.Allocate1D(Longs);
        using var ints = stream.Allocate1D(Ints);
        using var output = stream.Allocate1D<long>(NumLanes * 6);
        stream.Launch((Index1D)NumLanes, index => Kernels.RecordStructEqualityKernel(index, longs.View, ints.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

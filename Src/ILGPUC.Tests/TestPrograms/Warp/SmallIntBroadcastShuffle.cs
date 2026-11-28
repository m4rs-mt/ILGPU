// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallIntBroadcastShuffle.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SmallIntBroadcastShuffle
// Broadcasts, shuffles, reductions and scans of byte, sbyte, ushort and short
// values with the top bit set (0x80.. and 0x8000..), whose results are widened to
// long after the collective. The collectives compute these values in 32 bits; their
// results must extend with the signedness of their types.
// Expected output: one line "<type> <collective> mismatches 0" per type and
// collective.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Forms = 10;
    public const int Count = 4 * Forms;

    public static void SmallIntBroadcastShuffleKernel(
        ArrayView1D<long, Stride1D.Dense> output)
    {
        int i = Group.Index;
        int offset = i * Count;
        int next = (Warp.LaneIndex + 1) % Warp.Dimension;

        byte b = (byte)(0x80 + i);
        output[offset] = Group.Broadcast(b, 0);
        output[offset + 1] = Warp.Broadcast(b);
        output[offset + 2] = Warp.Shuffle(b, next);
        output[offset + 3] = Warp.ShuffleDown(b, 1);
        output[offset + 4] = Warp.ShuffleUp(b, 1);
        output[offset + 5] = Warp.ShuffleXor(b, 1);
        output[offset + 6] = Warp.AllReduce(b, Math.Max);
        output[offset + 7] = Warp.InclusiveScan(b, Math.Max);
        output[offset + 8] = Group.AllReduce(b, byte.MinValue, Math.Max);
        output[offset + 9] = Group.ExclusiveScan(b, byte.MinValue, Math.Max);

        offset += Forms;
        sbyte sb = (sbyte)(-128 + i);
        output[offset] = Group.Broadcast(sb, 0);
        output[offset + 1] = Warp.Broadcast(sb);
        output[offset + 2] = Warp.Shuffle(sb, next);
        output[offset + 3] = Warp.ShuffleDown(sb, 1);
        output[offset + 4] = Warp.ShuffleUp(sb, 1);
        output[offset + 5] = Warp.ShuffleXor(sb, 1);
        output[offset + 6] = Warp.AllReduce(sb, XMath.Max);
        output[offset + 7] = Warp.InclusiveScan(sb, XMath.Max);
        output[offset + 8] = Group.AllReduce(sb, sbyte.MinValue, XMath.Max);
        output[offset + 9] = Group.ExclusiveScan(sb, sbyte.MinValue, XMath.Max);

        offset += Forms;
        ushort us = (ushort)(0x8000 + i);
        output[offset] = Group.Broadcast(us, 0);
        output[offset + 1] = Warp.Broadcast(us);
        output[offset + 2] = Warp.Shuffle(us, next);
        output[offset + 3] = Warp.ShuffleDown(us, 1);
        output[offset + 4] = Warp.ShuffleUp(us, 1);
        output[offset + 5] = Warp.ShuffleXor(us, 1);
        output[offset + 6] = Warp.AllReduce(us, Math.Max);
        output[offset + 7] = Warp.InclusiveScan(us, Math.Max);
        output[offset + 8] = Group.AllReduce(us, ushort.MinValue, Math.Max);
        output[offset + 9] = Group.ExclusiveScan(us, ushort.MinValue, Math.Max);

        offset += Forms;
        short s = (short)(-32768 + i);
        output[offset] = Group.Broadcast(s, 0);
        output[offset + 1] = Warp.Broadcast(s);
        output[offset + 2] = Warp.Shuffle(s, next);
        output[offset + 3] = Warp.ShuffleDown(s, 1);
        output[offset + 4] = Warp.ShuffleUp(s, 1);
        output[offset + 5] = Warp.ShuffleXor(s, 1);
        output[offset + 6] = Warp.AllReduce(s, XMath.Max);
        output[offset + 7] = Warp.InclusiveScan(s, XMath.Max);
        output[offset + 8] = Group.AllReduce(s, short.MinValue, XMath.Max);
        output[offset + 9] = Group.ExclusiveScan(s, short.MinValue, XMath.Max);
    }
}

static class Program
{
    static readonly string[] Types = ["byte", "sbyte", "ushort", "short"];

    static readonly string[] Collectives =
    [
        "Group.Broadcast",
        "Warp.Broadcast",
        "Warp.Shuffle",
        "Warp.ShuffleDown",
        "Warp.ShuffleUp",
        "Warp.ShuffleXor",
        "Warp.AllReduce",
        "Warp.InclusiveScan",
        "Group.AllReduce",
        "Group.ExclusiveScan",
    ];

    static long Value(int type, int thread) => type switch
    {
        0 => (byte)(0x80 + thread),
        1 => (sbyte)(-128 + thread),
        2 => (ushort)(0x8000 + thread),
        _ => (short)(-32768 + thread),
    };

    static long MinValue(int type) => type switch
    {
        0 => byte.MinValue,
        1 => sbyte.MinValue,
        2 => ushort.MinValue,
        _ => short.MinValue,
    };

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int warpSize = accelerator.WarpSize;

        // Two warps where groups can be wider than a warp
        int groupSize = Math.Min(2 * warpSize, accelerator.MaxNumThreadsPerGroup);
        if (accelerator.AcceleratorType == AcceleratorType.CPU)
            groupSize = warpSize;
        groupSize = Math.Min(groupSize, 64);

        using var output = stream.Allocate1D<long>(groupSize * Kernels.Count);
        stream.Launch(new KernelConfig(1, groupSize), index =>
            Kernels.SmallIntBroadcastShuffleKernel(output.View));
        stream.Synchronize();
        var values = output.GetAsArray1D();

        for (int type = 0; type < 4; ++type)
        {
            for (int kind = 0; kind < Kernels.Forms; ++kind)
            {
                int mismatches = 0;
                string first = string.Empty;
                for (int thread = 0; thread < groupSize; ++thread)
                {
                    int lane = thread % warpSize;
                    int warpStart = thread - lane;
                    long? expected = kind switch
                    {
                        0 => Value(type, 0),
                        1 => Value(type, warpStart),
                        2 => Value(type, warpStart + (lane + 1) % warpSize),
                        // Lanes shuffled from outside the warp are undefined
                        3 => lane < warpSize - 1 ? Value(type, thread + 1) : null,
                        4 => lane > 0 ? Value(type, thread - 1) : null,
                        5 => Value(type, warpStart + (lane ^ 1)),
                        6 => Value(type, warpStart + warpSize - 1),
                        7 => Value(type, thread),
                        8 => Value(type, groupSize - 1),
                        _ => thread > 0 ? Value(type, thread - 1) : MinValue(type),
                    };
                    long actual = values[
                        thread * Kernels.Count + type * Kernels.Forms + kind];
                    if (expected.HasValue && actual != expected.Value)
                    {
                        if (mismatches == 0)
                            first = $" (thread {thread}: {actual}, expected {expected})";
                        ++mismatches;
                    }
                }
                Console.WriteLine(
                    $"{Types[type]} {Collectives[kind]} mismatches {mismatches}{first}");
            }
        }
    }
}

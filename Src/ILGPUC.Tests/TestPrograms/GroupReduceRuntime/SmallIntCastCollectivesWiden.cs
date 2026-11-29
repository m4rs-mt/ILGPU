// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallIntCastCollectivesWiden.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SmallIntCastCollectivesWiden
// Warp and group reductions and scans over byte and ushort values whose lambdas narrow
// their operation, such as (a, b) => (byte)(a | b), with results that have the highest
// bit set and are widened to long: they extend with zeros, as the values of their type
// do. The same collectives over sbyte and short values extend with their sign.
// Expected output: one line "<collective> mismatches 0" per collective.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Count = 6;

    public static void SmallIntCastWidenKernel(ArrayView1D<long, Stride1D.Dense> output)
    {
        int index = Group.Index;
        byte b = (byte)(0x80 + index);
        ushort u = (ushort)(0x8000 + index);
        sbyte s = (sbyte)(0x80 + index);
        short h = (short)(0x8000 + index);
        int offset = index * Count;
        output[offset] = Warp.AllReduce(b, (x, y) => (byte)(x | y));
        output[offset + 1] = Group.AllReduce(b, (byte)0, (x, y) => (byte)(x | y));
        output[offset + 2] = Warp.AllReduce(u, (x, y) => (ushort)(x | y));
        output[offset + 3] = Warp.InclusiveScan(b, (x, y) => (byte)(x | y));
        output[offset + 4] = Warp.AllReduce(s, (x, y) => (sbyte)(x | y));
        output[offset + 5] = Group.AllReduce(h, (short)0, (x, y) => (short)(x | y));
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // One warp, so that warp and group collectives see the same threads
        int groupSize = accelerator.WarpSize;
        using var output = stream.Allocate1D<long>(groupSize * Kernels.Count);
        stream.Launch(new KernelConfig(1, groupSize), index =>
            Kernels.SmallIntCastWidenKernel(output.View));
        stream.Synchronize();
        var values = output.GetAsArray1D();

        long orB = 0, orU = 0, orS = 0, orH = 0;
        for (int t = 0; t < groupSize; ++t)
        {
            orB |= (byte)(0x80 + t);
            orU |= (ushort)(0x8000 + t);
            orS |= (sbyte)(0x80 + t);
            orH |= (short)(0x8000 + t);
        }

        string[] names =
        [
            "byte warp all reduce or",
            "byte group all reduce or",
            "ushort warp all reduce or",
            "byte warp inclusive scan or",
            "sbyte warp all reduce or",
            "short group all reduce or",
        ];
        for (int k = 0; k < Kernels.Count; ++k)
        {
            int mismatches = 0;
            string first = "";
            long scan = 0;
            for (int t = 0; t < groupSize; ++t)
            {
                scan |= (byte)(0x80 + t);
                long expected = k switch
                {
                    0 or 1 => orB,
                    2 => orU,
                    3 => scan,
                    4 => orS,
                    _ => orH,
                };
                long actual = values[t * Kernels.Count + k];
                if (actual != expected)
                {
                    if (mismatches == 0)
                        first = $" (thread {t}: {actual}, expected {expected})";
                    ++mismatches;
                }
            }
            Console.WriteLine($"{names[k]} mismatches {mismatches}{first}");
        }
    }
}

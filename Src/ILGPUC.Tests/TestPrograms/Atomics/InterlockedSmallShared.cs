// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedSmallShared.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: InterlockedSmallShared
// The threads of each group increment 8 byte counters and 4 ushort counters in shared
// memory with compare-exchange loops on Interlocked.CompareExchange, and exchange
// their own byte of a shared byte array with Interlocked.Exchange. They also
// increment 10 counters in a sub-view that starts at the odd offset 3 of a shared byte
// array of 13 bytes, whose length is not a multiple of 4. The first thread of each
// group then compares the counters and the bytes with the expected values.
// Expected output: mismatches 0

using System;
using System.Threading;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int MaxGroupSize = 64;
    public const int OddLength = 13;
    public const int OddOffset = 3;
    public const int OddCounters = 10;

    public static void InterlockedSmallSharedKernel(
        ArrayView1D<int, Stride1D.Dense> mismatches)
    {
        var counters = Group.GetSharedMemory<byte>(8);
        var wide = Group.GetSharedMemory<ushort>(4);
        var own = Group.GetSharedMemory<byte>(MaxGroupSize);
        if (Group.IsFirstThread)
        {
            for (int i = 0; i < 8; ++i)
                counters[i] = 0;
            for (int i = 0; i < 4; ++i)
                wide[i] = 0;
        }
        var oddBytes = Group.GetSharedMemory<byte>(OddLength);
        var odd = oddBytes.SubView(OddOffset, OddCounters);
        if (Group.IsFirstThread)
        {
            for (int i = 0; i < OddLength; ++i)
                oddBytes[i] = 0;
        }
        own[Group.Index] = 0xFF;
        Group.Barrier();

        ref byte counter = ref counters[Group.Index % 8];
        byte current = counter;
        while (true)
        {
            byte seen = Interlocked.CompareExchange(
                ref counter, (byte)(current + 1), current);
            if (seen == current)
                break;
            current = seen;
        }

        ref ushort wideCounter = ref wide[Group.Index % 4];
        ushort currentWide = wideCounter;
        while (true)
        {
            ushort seen = Interlocked.CompareExchange(
                ref wideCounter, (ushort)(currentWide + 1), currentWide);
            if (seen == currentWide)
                break;
            currentWide = seen;
        }

        ref byte oddCounter = ref odd[Group.Index % OddCounters];
        byte currentOdd = oddCounter;
        while (true)
        {
            byte seen = Interlocked.CompareExchange(
                ref oddCounter, (byte)(currentOdd + 1), currentOdd);
            if (seen == currentOdd)
                break;
            currentOdd = seen;
        }

        int previous = Interlocked.Exchange(ref own[Group.Index], (byte)Group.Index);
        Group.Barrier();

        if (Group.IsFirstThread)
        {
            int count = 0;
            int groupSize = Group.Dimension;
            for (int i = 0; i < 8; ++i)
            {
                if (counters[i] != groupSize / 8)
                    ++count;
            }
            for (int i = 0; i < 4; ++i)
            {
                if (wide[i] != groupSize / 4)
                    ++count;
            }
            for (int i = 0; i < OddLength; ++i)
            {
                int expected = 0;
                if (i >= OddOffset && i < OddOffset + OddCounters)
                {
                    for (int j = i - OddOffset; j < groupSize; j += OddCounters)
                        ++expected;
                }
                if (oddBytes[i] != expected)
                    ++count;
            }
            for (int i = 0; i < groupSize; ++i)
            {
                if (own[i] != i)
                    ++count;
            }
            if (previous != 0xFF)
                ++count;
            mismatches[(int)Grid.Index] = count;
        }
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

        int groupSize = Math.Min(accelerator.MaxNumThreadsPerGroup, Kernels.MaxGroupSize);
        const int GridSize = 4;
        var config = new KernelConfig(GridSize, groupSize);
        using var mismatches = stream.Allocate1D<int>(GridSize);
        mismatches.MemSetToZero();
        stream.Launch(in config, index =>
            Kernels.InterlockedSmallSharedKernel(mismatches.View));
        stream.Synchronize();

        int total = 0;
        foreach (var count in mismatches.GetAsArray1D())
            total += count;
        Console.WriteLine($"mismatches {total}");
    }
}

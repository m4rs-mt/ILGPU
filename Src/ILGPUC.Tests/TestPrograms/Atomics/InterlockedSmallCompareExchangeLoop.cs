// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedSmallCompareExchangeLoop.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: InterlockedSmallCompareExchangeLoop
// 256 threads increment 8 byte counters and 4 ushort counters, which share 32-bit
// words, with compare-exchange loops on Interlocked.CompareExchange. Then
// every thread exchanges its own byte and ushort next to those of the other threads.
// No increment or exchange may be lost although neighboring values in the same word
// change concurrently.
// Expected output: 32 32 32 32 32 32 32 32 64 64 64 64 256 256

using System;
using System.Threading;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void InterlockedSmallCompareExchangeLoopKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> b,
        ArrayView1D<ushort, Stride1D.Dense> u)
    {
        ref byte counter = ref b[index % 8];
        byte current = counter;
        while (true)
        {
            byte seen = Interlocked.CompareExchange(
                ref counter, (byte)(current + 1), current);
            if (seen == current)
                break;
            current = seen;
        }

        ref ushort wide = ref u[index % 4];
        ushort currentWide = wide;
        while (true)
        {
            ushort seen = Interlocked.CompareExchange(
                ref wide, (ushort)(currentWide + 1), currentWide);
            if (seen == currentWide)
                break;
            currentWide = seen;
        }

        // Every thread exchanges its own byte of b[8..263] and its own ushort of
        // u[4..259], while the other threads exchange the rest of their words
        int previous = Interlocked.Exchange(ref b[8 + index], (byte)((int)index + 1));
        previous += Interlocked.Exchange(ref u[4 + index], (ushort)((int)index + 1000));
        if (previous != 0)
            b[8 + index] = 0;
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

        using var b = stream.Allocate1D<byte>(8 + 256);
        b.MemSetToZero();
        using var u = stream.Allocate1D<ushort>(4 + 256);
        u.MemSetToZero();
        stream.Launch((Index1D)256, index =>
            Kernels.InterlockedSmallCompareExchangeLoopKernel(index, b.View, u.View));
        stream.Synchronize();

        var bytes = b.GetAsArray1D();
        var shorts = u.GetAsArray1D();
        for (int i = 0; i < 8; ++i)
            Console.WriteLine(bytes[i]);
        for (int i = 0; i < 4; ++i)
            Console.WriteLine(shorts[i]);
        int exchangedBytes = 0;
        int exchangedShorts = 0;
        for (int i = 0; i < 256; ++i)
        {
            if (bytes[8 + i] == (byte)(i + 1))
                ++exchangedBytes;
            if (shorts[4 + i] == i + 1000)
                ++exchangedShorts;
        }
        Console.WriteLine(exchangedBytes);
        Console.WriteLine(exchangedShorts);
    }
}

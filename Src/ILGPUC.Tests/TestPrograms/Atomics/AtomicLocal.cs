// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicLocal.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: AtomicLocal
// Atomics on the elements of a thread-local array, which no other thread can see: add,
// exchange, min, max and two compare-and-swaps, with the previous values they return
// and the final array.
// Expected output per thread: 5 2 8 9 7 6 1 6 9

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AtomicLocalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[3];
        local[0] = 5;
        local[1] = 2;
        local[2] = 9;
        int add = Atomic.Add(ref local[0], 3);
        int exchange = Atomic.Exchange(ref local[1], 7);
        int min = Atomic.Min(ref local[0], 1);
        int max = Atomic.Max(ref local[2], 4);
        int cas = Atomic.CompareExchange(ref local[1], 7, 6);
        int failedCas = Atomic.CompareExchange(ref local[1], 7, 100);
        int offset = index * 9;
        output[offset + 0] = add;
        output[offset + 1] = exchange;
        output[offset + 2] = min;
        output[offset + 3] = max;
        output[offset + 4] = cas;
        output[offset + 5] = failedCas;
        output[offset + 6] = local[0];
        output[offset + 7] = local[1];
        output[offset + 8] = local[2];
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

        using var output = stream.Allocate1D<int>(9 * 2);
        stream.Launch((Index1D)2, index => Kernels.AtomicLocalKernel(index, output.View));
        stream.Synchronize();

        var data = output.GetAsArray1D();
        for (int t = 0; t < 2; ++t)
        {
            var parts = new string[9];
            for (int i = 0; i < 9; ++i)
                parts[i] = data[t * 9 + i].ToString();
            Console.WriteLine(string.Join(" ", parts));
        }
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicLocalElementIndex.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: AtomicLocalElementIndex
// Atomics on the elements of local memory private to every thread, addressed by
// a 64-bit (long) and by a 32-bit (int) element index: thread t adds 10 to
// element (t + k) % 4, which differs per thread, and 100 to element k, which is
// uniform, of its own buffer holding 0, 1, 2, 3, and returns the old values.
// Expected output (k = 1): per thread t, the buffer elements packed in base 1000
// and the two old values, for the long and then the int index.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AtomicLocalLongIndexKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output,
        long k)
    {
        var local = Group.GetLocalMemoryPerThread<int>(4);
        for (int j = 0; j < 4; ++j)
            local[j] = j;
        long i = (index.X + k) % 4;
        int first = Atomic.Add(ref local[i], 10);
        int second = Atomic.Add(ref local[k], 100);
        output[index.X * 3] =
            local[0] + local[1] * 1000L + local[2] * 1000_000L + local[3] * 1000_000_000L;
        output[index.X * 3 + 1] = first;
        output[index.X * 3 + 2] = second;
    }

    public static void AtomicLocalIntIndexKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> output,
        int k)
    {
        var local = Group.GetLocalMemoryPerThread<int>(4);
        for (int j = 0; j < 4; ++j)
            local[j] = j;
        int i = (index.X + k) % 4;
        int first = Atomic.Add(ref local[i], 10);
        int second = Atomic.Add(ref local[k], 100);
        output[index.X * 3] =
            local[0] + local[1] * 1000L + local[2] * 1000_000L + local[3] * 1000_000_000L;
        output[index.X * 3 + 1] = first;
        output[index.X * 3 + 2] = second;
    }
}

static class Program
{
    const int N = 5;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using (var output = stream.Allocate1D<long>(N * 3))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicLocalLongIndexKernel(index, output.View, 1L));
            stream.Synchronize();
            Print("long", output.GetAsArray1D());
        }
        using (var output = stream.Allocate1D<long>(N * 3))
        {
            stream.Launch(
                (Index1D)N,
                index => Kernels.AtomicLocalIntIndexKernel(index, output.View, 1));
            stream.Synchronize();
            Print("int", output.GetAsArray1D());
        }
    }

    static void Print(string label, long[] output)
    {
        for (int t = 0; t < N; ++t)
        {
            Console.WriteLine(
                $"{label} {t}: {output[t * 3]} {output[t * 3 + 1]} {output[t * 3 + 2]}");
        }
    }
}

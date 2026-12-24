// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicParityBarrier.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: AtomicParityBarrier
// Combines shared-memory atomics with Group.Barrier(): every thread adds
// into shared storage, the barrier publishes the group subtotal, and the
// group's first thread folds it into a global counter. The result is
// invariant to how the runtime partitions threads into groups.
// Expected output:
//   36  (sum of 1..8)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AtomicParityBarrierKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        var shared = Group.GetSharedMemory<int>(1);
        if (Group.IsFirstThread)
            shared[0] = 0;
        Group.Barrier();

        Atomic.Add(ref shared[0], (int)index + 1);
        Group.Barrier();

        if (Group.IsFirstThread)
            Atomic.Add(ref result[0], shared[0]);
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

        using var result = stream.Allocate1D<int>(1);
        result.MemSetToZero();
        stream.Launch((Index1D)8,
            index => Kernels.AtomicParityBarrierKernel(index, result.View));
        stream.Synchronize();
        Console.WriteLine(result.GetAsArray1D()[0]);
    }
}

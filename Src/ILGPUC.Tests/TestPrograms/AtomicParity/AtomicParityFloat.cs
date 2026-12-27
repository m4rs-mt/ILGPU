// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicParityFloat.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: AtomicParityFloat
// Exercises the float atomic add path (MSL atomic<float>). Increments are
// dyadic (0.25) so the sum is exact regardless of arrival order.
// (ILGPU.Atomic exposes no float exchange/compare-exchange overloads, and
// MSL atomic<float> has no fetch_min/fetch_max.)
// Expected output:
//   2  (8 threads x 0.25)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AtomicParityAddFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        float value)
    {
        Atomic.Add(ref data[0], value);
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

        using var sum = stream.Allocate1D<float>(1);
        sum.MemSetToZero();
        stream.Launch((Index1D)8,
            index => Kernels.AtomicParityAddFloatKernel(index, sum.View, 0.25f));
        stream.Synchronize();
        Console.WriteLine(sum.GetAsArray1D()[0]);
    }
}

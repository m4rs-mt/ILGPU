// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicLocalFloat.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: AtomicLocalFloat
// Compare-and-swap on a float in thread-local memory compares bits, like a compare-and-swap
// on a float in global memory: a NaN matches itself (same bits), and -0.0 does not match
// +0.0. The kernel runs the three swaps on a thread-local array and on a global buffer and
// prints the bits (a NaN as int.MaxValue) of the previous values and of the final contents.
// Expected output: the same line for the thread-local array and for the global buffer.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // The bits of a value; every NaN is int.MaxValue, as devices differ in the
    // payload they keep
    static int Bits(float value) =>
        float.IsNaN(value) ? int.MaxValue : (int)Interop.FloatAsInt(value);

    public static void AtomicLocalFloatKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        ArrayView1D<float, Stride1D.Dense> global)
    {
        float[] local = new float[3];
        local[0] = float.NaN;
        local[1] = -0.0f;
        local[2] = 0.0f;
        global[0] = float.NaN;
        global[1] = -0.0f;
        global[2] = 0.0f;
        float nan = Atomic.CompareExchange(ref local[0], float.NaN, 1.0f);
        float negativeZero = Atomic.CompareExchange(ref local[1], 0.0f, 2.0f);
        float zero = Atomic.CompareExchange(ref local[2], 0.0f, 3.0f);
        float globalNan = Atomic.CompareExchange(ref global[0], float.NaN, 1.0f);
        float globalNegativeZero = Atomic.CompareExchange(ref global[1], 0.0f, 2.0f);
        float globalZero = Atomic.CompareExchange(ref global[2], 0.0f, 3.0f);
        int offset = index * 12;
        output[offset + 0] = Bits(nan);
        output[offset + 1] = Bits(negativeZero);
        output[offset + 2] = Bits(zero);
        output[offset + 3] = Bits(local[0]);
        output[offset + 4] = Bits(local[1]);
        output[offset + 5] = Bits(local[2]);
        output[offset + 6] = Bits(globalNan);
        output[offset + 7] = Bits(globalNegativeZero);
        output[offset + 8] = Bits(globalZero);
        output[offset + 9] = Bits(global[0]);
        output[offset + 10] = Bits(global[1]);
        output[offset + 11] = Bits(global[2]);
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

        using var output = stream.Allocate1D<int>(12);
        using var global = stream.Allocate1D<float>(3);
        stream.Launch(
            (Index1D)1,
            index => Kernels.AtomicLocalFloatKernel(index, output.View, global.View));
        stream.Synchronize();

        var data = output.GetAsArray1D();
        Console.WriteLine(string.Join(" ", data[..6]));
        Console.WriteLine(string.Join(" ", data[6..]));
    }
}

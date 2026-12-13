// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayOutLoopAllocations.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ArrayOutLoopAllocations
// A helper that is not inlined and stores its array to an out parameter reuses
// the buffer of the array in every call of a loop, which gives the same results
// as in .NET as long as no iteration uses an array of an earlier iteration after
// the call: the array of an iteration, the array of the previous iteration
// before the call and the array of the last iteration after the loop. Every
// thread writes two results.
// Expected output (per thread):
//   0: 10 1
//   1: 31 2
//   2: 63 3
//   3: 106 4

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void MakeOut(int value, out int[] values)
    {
        values = new int[2];
        values[1] = value;
    }

    public static void ArrayOutLoopAllocationKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int i = index.X;
        int sum = 0;
        int[] values = null;
        for (int k = 0; k < i + 2; ++k)
        {
            if (values != null)
                sum += values[1];
            MakeOut(k, out values);
            sum += values[0] + values[1] * 10;
            values[0] = 5;
        }
        output[i * 2] = sum;
        output[i * 2 + 1] = values[1];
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

        using var output = stream.Allocate1D<int>(8);
        stream.Launch(
            (Index1D)4,
            index => Kernels.ArrayOutLoopAllocationKernel(index, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

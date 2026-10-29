// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupRadixSortDescendingFloatRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupRadixSortDescendingFloatRuntime
// Input read from a runtime buffer so the optimizer cannot fold.
// 8 threads in one group (matches CPU VectorWidth=8).
// Input = [3.5, 1+ulp, -1, +0, -(1+ulp), 1, -0, -100.25], which has keys that
// differ only in their lowest mantissa bit, in both signs, and +0 next to -0.
// Group.RadixSort<float, DescendingFloat> sorts within the group from the largest
// key to the smallest: +0 comes before -0 (the opposite of the ascending order).
// Expected output: 3.5 1.0000001 1 0 -0 -1 -1.0000001 -100.25

using System;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Kernels
{
    public static void GroupRadixSortDescendingFloatRuntimeKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        float value = input[index];
        float sorted = Group.RadixSort<float, DescendingFloat>(value);
        output[index] = sorted;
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

        float[] inputData =
        [
            3.5f, BitConverter.Int32BitsToSingle(0x3F800001), -1.0f, 0.0f,
            BitConverter.Int32BitsToSingle(unchecked((int)0xBF800001)), 1.0f,
            -0.0f, -100.25f,
        ];
        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<float>(8);
        stream.Launch(
            (Index1D)8,
            index => Kernels.GroupRadixSortDescendingFloatRuntimeKernel(
                index, input.View, output.View));
        stream.Synchronize();

        var data = output.GetAsArray1D();
        foreach (var v in data)
            Console.WriteLine(v);
    }
}

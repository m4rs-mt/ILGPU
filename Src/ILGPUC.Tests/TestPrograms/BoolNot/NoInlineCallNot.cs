// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NoInlineCallNot.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: NoInlineCallNot
// Kernel branches on the result of a non-inlined bool function, passes its negation to
// another non-inlined function, calls a function that returns a negation and combines a
// negation with an or.
// Input: [1,2,3,4]
// Expected output (branch, negation, returned negation, negation or odd index per
// thread): 1 0 0 0 2 1 1 1 1 0 0 0 2 1 1 1

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsOdd(int value) => (value & 1) != 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsEven(int value) => !IsOdd(value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ToInt(bool value) => value ? 1 : 0;

    public static void NoInlineCallNotKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int value = input[index];
        if (IsOdd(value))
            output[index * 4] = 1;
        else
            output[index * 4] = 2;
        output[index * 4 + 1] = ToInt(!IsOdd(value));
        output[index * 4 + 2] = ToInt(IsEven(value));
        output[index * 4 + 3] = ToInt(!IsOdd(value) | IsOdd(index.X));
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

        using var input = stream.Allocate1D(new int[] { 1, 2, 3, 4 });
        using var output = stream.Allocate1D<int>(16);
        stream.Launch(
            (Index1D)4,
            index => Kernels.NoInlineCallNotKernel(index, input.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

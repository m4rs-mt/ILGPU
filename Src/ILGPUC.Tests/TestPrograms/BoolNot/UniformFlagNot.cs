// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UniformFlagNot.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: UniformFlagNot
// Every thread computes the same two flags over the whole input with non-inlined
// functions, like a group-wide vote, branches on the first flag and negates the second
// one. Each thread passes the input in a different order.
// Input: [1,2,3,4]
// Expected output (branch, negation per thread): 1 0 1 0 1 0 1 0

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool AllPositive(int a, int b, int c, int d) =>
        a > 0 & b > 0 & c > 0 & d > 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool AnyAbove(int a, int b, int c, int d, int limit) =>
        a > limit | b > limit | c > limit | d > limit;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ToInt(bool value) => value ? 1 : 0;

    public static void UniformFlagNotKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int a = input[index];
        int b = input[(index + 1) & 3];
        int c = input[(index + 2) & 3];
        int d = input[(index + 3) & 3];
        bool all = AllPositive(a, b, c, d);
        bool any = AnyAbove(a, b, c, d, 2);
        if (all)
            output[index * 2] = 1;
        else
            output[index * 2] = 2;
        output[index * 2 + 1] = ToInt(!any);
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
        using var output = stream.Allocate1D<int>(8);
        stream.Launch(
            (Index1D)4,
            index => Kernels.UniformFlagNotKernel(index, input.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

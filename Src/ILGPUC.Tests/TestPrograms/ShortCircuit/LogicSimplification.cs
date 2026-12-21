// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LogicSimplification.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: LogicSimplification
// Truth table of logical and/or combinations of equivalent and complementary
// operands that the IR builder simplifies (absorption, complements, factoring and
// nested forms), over x = (t & 1) != 0 and y = (t & 2) != 0 for t = 0..3.
// Expected output: one bit mask per line, bit i is the result of expression i.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void LogicKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int t = data[index];
        bool x = (t & 1) != 0;
        bool y = (t & 2) != 0;
        int result = 0;
        if ((x & y) | !x) result |= 1 << 0;
        if ((x | y) & !x) result |= 1 << 1;
        if ((x & y) | x) result |= 1 << 2;
        if ((x | y) & x) result |= 1 << 3;
        if ((x & y) & !x) result |= 1 << 4;
        if ((x | y) | !x) result |= 1 << 5;
        if ((x & y) | (x & !y)) result |= 1 << 6;
        if ((x | y) & (x | !y)) result |= 1 << 7;
        if ((x & y) | !x | !y) result |= 1 << 8;
        if ((x | y) & !x & !y) result |= 1 << 9;
        if ((x & y) | (!x & !y)) result |= 1 << 10;
        if (x != y & (x | y)) result |= 1 << 11;
        data[index] = result;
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

        var input = new int[4];
        for (int i = 0; i < input.Length; ++i)
            input[i] = i;
        using var data = stream.Allocate1D(input);
        stream.Launch((Index1D)input.Length, index => Kernels.LogicKernel(index, data.View));
        stream.Synchronize();

        foreach (var v in data.GetAsArray1D())
            Console.WriteLine(v);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FloatLogicSimplification.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: FloatLogicSimplification
// Logical and/or combinations of float comparisons that must keep their IEEE
// semantics: ordered comparisons are false for NaN operands, so a < b and a >= b
// are not complementary, while a < b and !(a < b) are.
// Expected output: one bit mask per line and input pair, bit i is the result of
// expression i.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void FloatLogicKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> first,
        ArrayView1D<float, Stride1D.Dense> second,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        float a = first[index];
        float b = second[index];
        bool p = a < b;
        bool c = a > 0.0f;
        int result = 0;
        if (p || !p) result |= 1 << 0;
        if (p && !p) result |= 1 << 1;
        if (a < b || a >= b) result |= 1 << 2;
        if (!(a < b) && !(a >= b)) result |= 1 << 3;
        if (a < b || b <= a) result |= 1 << 4;
        if (a < b || !(b <= a)) result |= 1 << 5;
        if (a == b || a != b) result |= 1 << 6;
        if (a == b && a != b) result |= 1 << 7;
        if ((p & c) | !p) result |= 1 << 8;
        if ((p | c) & !p) result |= 1 << 9;
        if ((p | c) & (a >= b)) result |= 1 << 10;
        if ((p & c) | (a >= b)) result |= 1 << 11;
        if (a < b && a >= b) result |= 1 << 12;
        output[index] = result;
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

        var first = new float[] { 1.0f, 2.0f, 1.0f, float.NaN, 1.0f, float.NaN, -1.0f };
        var second = new float[] { 2.0f, 1.0f, 1.0f, 1.0f, float.NaN, float.NaN, 0.5f };
        using var firstBuffer = stream.Allocate1D(first);
        using var secondBuffer = stream.Allocate1D(second);
        using var output = stream.Allocate1D<int>(first.Length);
        stream.Launch(
            (Index1D)first.Length,
            index => Kernels.FloatLogicKernel(
                index, firstBuffer.View, secondBuffer.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfUnorderedComparisons.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: HalfUnorderedComparisons
// The negations of the ordered Half comparisons and x != y are unordered
// comparisons (true for NaN operands). Each lane prints a bit mask of
// !(x < y), !(x <= y), !(x > y), !(x >= y), !(x == y) and x != y.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal static long Compare(Half x, Half y) =>
        (!(x < y) ? 1 : 0) |
        (!(x <= y) ? 2 : 0) |
        (!(x > y) ? 4 : 0) |
        (!(x >= y) ? 8 : 0) |
        (!(x == y) ? 16 : 0) |
        (x != y ? 32 : 0);

    public static void HalfUnorderedComparisonsKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> x,
        ArrayView1D<Half, Stride1D.Dense> y,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        output[index] = Compare(x[index], y[index]);
    }
}

static class Program
{
    internal static readonly Half[] X =
    [
        (Half)(-2.0f), Half.NegativeZero, (Half)1.0f, (Half)1.0f, Half.NaN, (Half)1.0f,
        Half.NaN, Half.PositiveInfinity, Half.PositiveInfinity, Half.NegativeInfinity,
        Half.Zero, (Half)(-3.0f), (Half)2.5f,
    ];

    internal static readonly Half[] Y =
    [
        (Half)1.0f, Half.Zero, (Half)1.0f, (Half)(-1.0f), (Half)1.0f, Half.NaN,
        Half.NaN, Half.PositiveInfinity, Half.NegativeInfinity, Half.PositiveInfinity,
        Half.NegativeZero, (Half)(-2.0f), (Half)2.5f,
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var x = stream.Allocate1D(X);
        using var y = stream.Allocate1D(Y);
        using var output = stream.Allocate1D<long>(X.Length);
        stream.Launch((Index1D)X.Length, index => Kernels.HalfUnorderedComparisonsKernel(index, x.View, y.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RoundingAndRootsDouble.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: RoundingAndRootsDouble
// The double variants of RoundingAndRoots: Math.Round rounds halfway cases in
// [1, 2) to even, Math.Cbrt keeps the sign of negative inputs, XMath.Exp2 folds
// to 2^x, XMath.Rem and Math.IEEERemainder compute their remainders, and
// double.IsInteger and XMath.IsOddInteger are exact. Math.FusedMultiplyAdd
// rounds once on per-lane, uniform and mixed operands: the lane operand
// a = 1 + k * 2^-27 gives a * a = 1 + k * 2^-26 + k^2 * 2^-54, which a
// separately rounded product would lose for odd k. Each lane prints the
// results times 1000 and the fused results times 2^54.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    internal const int NumResults = 12;

    internal static long Scale(double value) =>
        (long)(value * 1000.0 + (value < 0.0 ? -0.5 : 0.5));

    internal static double Result(double x, int k) => k switch
    {
        0 => Math.Round(x),
        1 => Math.Round(-x),
        2 => Math.Cbrt(x * x * x),
        3 => XMath.Exp2(3.0) + x,
        4 => XMath.Rem(x, 1.25),
        5 => Math.IEEERemainder(x, 1.25),
        6 => Math.FusedMultiplyAdd(x, x, -x),
        7 => double.IsInteger(x) ? 1.0 : 0.0,
        _ => XMath.IsOddInteger(x) ? 1.0 : 0.0,
    };

    public static void RoundingAndRootsDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        ArrayView1D<double, Stride1D.Dense> a,
        ArrayView1D<double, Stride1D.Dense> c,
        ArrayView1D<long, Stride1D.Dense> output,
        double uniformA,
        double uniformC)
    {
        for (int k = 0; k < 9; ++k)
            output[index * NumResults + k] = Scale(Result(data[index], k));
        output[index * NumResults + 9] =
            (long)(Math.FusedMultiplyAdd(a[index], a[index], c[index]) * 18014398509481984.0);
        output[index * NumResults + 10] =
            (long)(Math.FusedMultiplyAdd(uniformA, uniformA, uniformC) * 18014398509481984.0);
        output[index * NumResults + 11] =
            (long)(Math.FusedMultiplyAdd(a[index], a[index], uniformC) * 18014398509481984.0);
    }
}

static class Program
{
    internal static readonly double[] Data = [1.5, -1.5, 0.5, 2.5, -2.0, 3.0, 1.25, -0.75];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var a = new double[Data.Length];
        var c = new double[Data.Length];
        for (int i = 0; i < Data.Length; i++)
        {
            int k = 2 * i + 1;
            a[i] = 1.0 + k * (1.0 / 134217728.0);
            c[i] = -(1.0 + k * (1.0 / 67108864.0));
        }
        double uniformA = 1.0 + 3.0 * (1.0 / 134217728.0);
        double uniformC = -(1.0 + 3.0 * (1.0 / 67108864.0));

        using var data = stream.Allocate1D(Data);
        using var aBuffer = stream.Allocate1D(a);
        using var cBuffer = stream.Allocate1D(c);
        using var output = stream.Allocate1D<long>(Kernels.NumResults * Data.Length);
        stream.Launch(
            (Index1D)Data.Length,
            index => Kernels.RoundingAndRootsDoubleKernel(
                index, data.View, aBuffer.View, cBuffer.View, output.View, uniformA, uniformC));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

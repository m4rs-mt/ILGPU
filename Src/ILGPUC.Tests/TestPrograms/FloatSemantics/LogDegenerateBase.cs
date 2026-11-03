// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LogDegenerateBase.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: LogDegenerateBase
// XMath.Log(x, newBase) on floats matches .NET for every pair of special values,
// including the base 1, for which .NET returns NaN, and the bases 0, -0 and
// +infinity, for which .NET returns NaN unless the value is 1. Each lane
// computes the log of its own pair, the log of its value to a uniform base
// and the log of a uniform pair; every pair is launched once as the uniform
// pair. MathF.Log(x, newBase), whose .NET implementation is compiled, is checked on
// the pairs of the lanes as well. Each mismatching pair is printed once
// before the number of mismatching pairs of each group.
// Expected output: lane: mismatches 0, uniform base: mismatches 0,
// uniform: mismatches 0, MathF lane: mismatches 0

using System;
using System.Collections.Generic;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void LogDegenerateBaseKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> x,
        ArrayView1D<float, Stride1D.Dense> newBase,
        ArrayView1D<float, Stride1D.Dense> output,
        float uniformX,
        float uniformBase)
    {
        output[index * 4] = XMath.Log(x[index], newBase[index]);
        output[index * 4 + 1] = XMath.Log(x[index], uniformBase);
        output[index * 4 + 2] = XMath.Log(uniformX, uniformBase);
        output[index * 4 + 3] = MathF.Log(x[index], newBase[index]);
    }
}

static class Program
{
    static string Text(float value) =>
        value.ToString("R", CultureInfo.InvariantCulture);

    static bool Matches(float expected, float actual)
    {
        if (float.IsNaN(expected) || float.IsNaN(actual))
            return float.IsNaN(expected) && float.IsNaN(actual);
        if (float.IsInfinity(expected) || expected == 0f)
            return BitConverter.SingleToInt32Bits(expected) ==
                BitConverter.SingleToInt32Bits(actual);
        return MathF.Abs(expected - actual) <= 1e-5f * MathF.Abs(expected);
    }

    static readonly string[] Groups =
        ["lane", "uniform base", "uniform", "MathF lane"];
    static readonly List<HashSet<string>> Mismatches = [[], [], [], []];

    static void Check(int group, float x, float newBase, float actual)
    {
        float expected = MathF.Log(x, newBase);
        if (Matches(expected, actual))
            return;
        string text = $"{Groups[group]} ({Text(x)}, {Text(newBase)}): " +
            $"expected {Text(expected)} but got {Text(actual)}";
        if (Mismatches[group].Add(text))
            Console.WriteLine(text);
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        float[] specials =
        [
            1f, 0f, -0f, float.PositiveInfinity, float.NegativeInfinity,
            float.NaN, 2f, 0.5f, -2f, 10f,
        ];
        var xs = new float[specials.Length * specials.Length];
        var bases = new float[xs.Length];
        for (int i = 0; i < xs.Length; ++i)
        {
            xs[i] = specials[i / specials.Length];
            bases[i] = specials[i % specials.Length];
        }

        using var x = stream.Allocate1D(xs);
        using var newBase = stream.Allocate1D(bases);
        using var output = stream.Allocate1D<float>(xs.Length * 4);
        for (int launch = 0; launch < xs.Length; ++launch)
        {
            float uniformX = xs[launch];
            float uniformBase = bases[launch];
            stream.Launch(
                (Index1D)xs.Length,
                index => Kernels.LogDegenerateBaseKernel(
                    index, x.View, newBase.View, output.View, uniformX, uniformBase));
            stream.Synchronize();

            var results = output.GetAsArray1D();
            for (int i = 0; i < xs.Length; ++i)
            {
                Check(0, xs[i], bases[i], results[i * 4]);
                Check(1, xs[i], uniformBase, results[i * 4 + 1]);
                Check(2, uniformX, uniformBase, results[i * 4 + 2]);
                Check(3, xs[i], bases[i], results[i * 4 + 3]);
            }
        }

        for (int group = 0; group < Groups.Length; ++group)
            Console.WriteLine($"{Groups[group]}: mismatches {Mismatches[group].Count}");
    }
}

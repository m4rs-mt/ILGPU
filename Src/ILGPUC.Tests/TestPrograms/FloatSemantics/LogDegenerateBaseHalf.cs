// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LogDegenerateBaseHalf.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: LogDegenerateBaseHalf
// Half.Log(x, newBase) and XMath.Log(x, newBase) on halves match .NET
// for every pair of special values, including the base 1, for which .NET
// returns NaN, and the bases 0, -0 and +infinity, for which .NET returns NaN
// unless the value is 1. Each lane computes the log of its own pair and the
// log of its value to a uniform base with Half.Log, and the log of a uniform
// pair and of its own pair with XMath.Log; every pair is launched once as the
// uniform pair. Each mismatching pair is printed once before the number of
// mismatching pairs of each group.
// Expected output: lane: mismatches 0, uniform base: mismatches 0,
// uniform: mismatches 0, XMath lane: mismatches 0

using System;
using System.Collections.Generic;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void LogDegenerateBaseHalfKernel(
        Index1D index,
        ArrayView1D<Half, Stride1D.Dense> x,
        ArrayView1D<Half, Stride1D.Dense> newBase,
        ArrayView1D<Half, Stride1D.Dense> output,
        Half uniformX,
        Half uniformBase)
    {
        output[index * 4] = Half.Log(x[index], newBase[index]);
        output[index * 4 + 1] = Half.Log(x[index], uniformBase);
        output[index * 4 + 2] = XMath.Log(uniformX, uniformBase);
        output[index * 4 + 3] = XMath.Log(x[index], newBase[index]);
    }
}

static class Program
{
    static string Text(Half value) =>
        value.ToString("R", CultureInfo.InvariantCulture);

    static bool Matches(Half expected, Half actual)
    {
        if (Half.IsNaN(expected) || Half.IsNaN(actual))
            return Half.IsNaN(expected) && Half.IsNaN(actual);
        if (Half.IsInfinity(expected) || expected == Half.Zero)
            return BitConverter.HalfToInt16Bits(expected) ==
                BitConverter.HalfToInt16Bits(actual);
        return MathF.Abs((float)expected - (float)actual) <=
            2e-3f * MathF.Abs((float)expected);
    }

    static readonly string[] Groups =
        ["lane", "uniform base", "uniform", "XMath lane"];
    static readonly List<HashSet<string>> Mismatches = [[], [], [], []];

    static void Check(int group, Half x, Half newBase, Half actual)
    {
        Half expected = Half.Log(x, newBase);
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

        Half[] specials =
        [
            (Half)1f, (Half)0f, Half.NegativeZero, Half.PositiveInfinity,
            Half.NegativeInfinity, Half.NaN, (Half)2f, (Half)0.5f, (Half)(-2f),
            (Half)10f,
        ];
        var xs = new Half[specials.Length * specials.Length];
        var bases = new Half[xs.Length];
        for (int i = 0; i < xs.Length; ++i)
        {
            xs[i] = specials[i / specials.Length];
            bases[i] = specials[i % specials.Length];
        }

        using var x = stream.Allocate1D(xs);
        using var newBase = stream.Allocate1D(bases);
        using var output = stream.Allocate1D<Half>(xs.Length * 4);
        for (int launch = 0; launch < xs.Length; ++launch)
        {
            Half uniformX = xs[launch];
            Half uniformBase = bases[launch];
            stream.Launch(
                (Index1D)xs.Length,
                index => Kernels.LogDegenerateBaseHalfKernel(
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

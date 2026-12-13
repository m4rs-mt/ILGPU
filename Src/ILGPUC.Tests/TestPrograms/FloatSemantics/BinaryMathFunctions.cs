// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BinaryMathFunctions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: BinaryMathFunctions
// MathF.Atan2 and MathF.Log with a base on values that differ per lane, and
// XMath.Atan2 and XMath.Log with a base on uniform kernel arguments, match
// .NET within a relative tolerance of 1e-5 (plus 1e-6 absolute for results of at
// least 1e-6 in magnitude). Atan2 covers all four quadrants,
// both axes, signed zeros, infinities and NaNs; Log covers bases below and
// above one, inputs below one, exact powers and zero, negative, infinite and
// NaN inputs. Bases of 0, 1 and infinity, for which .NET returns NaN, and
// subnormal inputs, which devices may flush to zero, are not covered.
// Mismatches are printed before the number of mismatches of each group.
// Expected output: atan2: mismatches 0, atan2 special values: mismatches 0,
// log: mismatches 0, log special values: mismatches 0

using System;
using System.Collections.Generic;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void BinaryMathFunctionsKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> a,
        ArrayView1D<float, Stride1D.Dense> b,
        ArrayView1D<float, Stride1D.Dense> output,
        float uniformA,
        float uniformB)
    {
        output[index * 4] = MathF.Atan2(a[index], b[index]);
        output[index * 4 + 1] = MathF.Log(a[index], b[index]);
        output[index * 4 + 2] = XMath.Atan2(uniformA, uniformB);
        output[index * 4 + 3] = XMath.Log(uniformA, uniformB);
    }
}

static class Program
{
    static readonly Random Random = new(1234);

    static string Text(float value) =>
        value.ToString("R", CultureInfo.InvariantCulture);

    static bool Matches(float expected, float actual)
    {
        if (float.IsNaN(expected) || float.IsNaN(actual))
            return float.IsNaN(expected) && float.IsNaN(actual);
        if (float.IsInfinity(expected) || expected == 0f)
            return BitConverter.SingleToInt32Bits(expected) ==
                BitConverter.SingleToInt32Bits(actual);

        // A tiny result must keep its sign and match without an absolute term,
        // which would accept zero or a wrong sign (Atan2(5, 1e20) is 5e-20)
        float tolerance = 1e-5f * MathF.Abs(expected);
        if (MathF.Abs(expected) >= 1e-6f)
            tolerance += 1e-6f;
        else if (MathF.Sign(expected) != MathF.Sign(actual))
            return false;
        return MathF.Abs(expected - actual) <= tolerance;
    }

    static int Mismatches;

    static void Check(string name, float lhs, float rhs, bool isAtan2, float actual)
    {
        float expected = isAtan2 ? MathF.Atan2(lhs, rhs) : MathF.Log(lhs, rhs);
        if (Matches(expected, actual))
            return;
        Console.WriteLine(
            $"{name} ({Text(lhs)}, {Text(rhs)}): expected {Text(expected)} " +
            $"but got {Text(actual)}");
        ++Mismatches;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Each group runs one kernel per pair: a lane pairs a[i] with b[i], and
        // the uniform arguments are the pair of the launch
        var groups = new List<(string Name, bool Atan2, float[] A, float[] B)>();

        // y and x of all four quadrants, close to and on both axes
        var y = new List<float> { 1f, -1f, 3f, 0.5f, 7f, 1f, -3f, -2f, 1e-20f, 5f };
        var x = new List<float> { 1f, 2f, -4f, 0.25f, 2f, -1f, -4f, 1e-20f, -1f, 1e20f };
        for (int i = 0; i < 100; ++i)
        {
            y.Add((float)(Random.NextDouble() * 200 - 100));
            x.Add((float)(Random.NextDouble() * 200 - 100));
        }
        groups.Add(("atan2", true, y.ToArray(), x.ToArray()));

        // Signed zeros, points on the axes, infinities and NaNs
        float inf = float.PositiveInfinity;
        float nan = float.NaN;
        groups.Add((
            "atan2 special values",
            true,
            [0f, -0f, 0f, -0f, 0f, -0f, 2f, -2f, 0f, -0f, inf, -inf, inf, -inf, inf, 1f, -1f, 1f, -1f, nan, 1f],
            [1f, 1f, -1f, -1f, 0f, 0f, 0f, 0f, -0f, -0f, 1f, 1f, inf, -inf, -inf, inf, inf, -inf, -inf, 1f, nan]));

        // Values and bases below and above one, inputs below one, exact powers
        var values = new List<float> { 8f, 100f, 27f, 0.5f, 64f, 0.001f, 1000f, 0.125f, 3f, 1e30f };
        var bases = new List<float> { 2f, 10f, 3f, 2f, 4f, 10f, 0.1f, 0.5f, 7.5f, 2f };
        for (int i = 0; i < 100; ++i)
        {
            values.Add((float)Math.Exp(Random.NextDouble() * 40 - 20));
            float logBase = (float)(Random.NextDouble() * 4 + 0.1);
            bases.Add(Random.Next(2) == 0 ? 1f / (1f + logBase) : 1f + logBase);
        }
        groups.Add(("log", false, values.ToArray(), bases.ToArray()));

        // One, zero, negative and infinite inputs and the base itself
        groups.Add((
            "log special values",
            false,
            [1f, 1f, 0f, -0f, -1f, inf, inf, 5f, 0.25f, nan, 2f],
            [2f, 0.5f, 2f, 10f, 2f, 2f, 0.5f, 5f, 0.25f, 2f, nan]));

        foreach (var (name, isAtan2, a, b) in groups)
        {
            using var aBuffer = stream.Allocate1D(a);
            using var bBuffer = stream.Allocate1D(b);
            using var output = stream.Allocate1D<float>(a.Length * 4);
            Mismatches = 0;
            for (int launch = 0; launch < a.Length; ++launch)
            {
                float uniformA = a[launch];
                float uniformB = b[launch];
                stream.Launch(
                    (Index1D)a.Length,
                    index => Kernels.BinaryMathFunctionsKernel(
                        index, aBuffer.View, bBuffer.View, output.View,
                        uniformA, uniformB));
                stream.Synchronize();

                var results = output.GetAsArray1D();
                for (int i = 0; i < a.Length; ++i)
                {
                    // The first launch checks the per-lane results, and every
                    // launch checks the uniform result of lane 0 against .NET
                    // and that every other lane has the same uniform result
                    if (launch == 0)
                        Check(name, a[i], b[i], isAtan2, results[i * 4 + (isAtan2 ? 0 : 1)]);
                    int uniform = isAtan2 ? 2 : 3;
                    if (i == 0 ||
                        BitConverter.SingleToInt32Bits(results[i * 4 + uniform]) !=
                        BitConverter.SingleToInt32Bits(results[uniform]))
                    {
                        Check(name, uniformA, uniformB, isAtan2, results[i * 4 + uniform]);
                    }
                }
            }
            Console.WriteLine($"{name}: mismatches {Mismatches}");
        }
    }
}

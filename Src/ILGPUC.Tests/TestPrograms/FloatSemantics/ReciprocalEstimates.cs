// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReciprocalEstimates.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// Test program: ReciprocalEstimates
// MathF.ReciprocalEstimate, MathF.ReciprocalSqrtEstimate and the float
// methods of the same names, which forward to MathF, on ordinary values,
// a negative value, zero and infinity. Each lane prints the four estimates of
// its value and the sum of both estimates of a uniform value of 4. Values are
// rounded to four decimals, as the estimates may differ from the exact
// results in the last bits.
// Expected output: see
// FloatSemanticsExecutionTests.ReciprocalEstimates_ProducesCorrectOutput.

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ReciprocalEstimatesKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output,
        float uniform)
    {
        float x = input[index];
        output[index * 5 + 0] = MathF.ReciprocalEstimate(x);
        output[index * 5 + 1] = MathF.ReciprocalSqrtEstimate(x);
        output[index * 5 + 2] = float.ReciprocalEstimate(x);
        output[index * 5 + 3] = float.ReciprocalSqrtEstimate(x);
        output[index * 5 + 4] =
            MathF.ReciprocalEstimate(uniform) + float.ReciprocalSqrtEstimate(uniform);
    }
}

static class Program
{
    static string Value(float v) =>
        float.IsNaN(v) ? "nan"
        : float.IsPositiveInfinity(v) ? "inf"
        : float.IsNegativeInfinity(v) ? "-inf"
        : v.ToString("0.0000", CultureInfo.InvariantCulture);

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        float[] values = [4f, 16f, 0.25f, 2f, -8f, 0f, float.PositiveInfinity];
        using var input = stream.Allocate1D(values);
        using var output = stream.Allocate1D<float>(values.Length * 5);
        stream.Launch(
            (Index1D)values.Length,
            index => Kernels.ReciprocalEstimatesKernel(
                index, input.View, output.View, 4f));
        stream.Synchronize();

        var results = output.GetAsArray1D();
        for (int i = 0; i < values.Length; ++i)
        {
            var line = new string[5];
            for (int j = 0; j < line.Length; ++j)
                line[j] = Value(results[i * 5 + j]);
            Console.WriteLine(string.Join(" ", line));
        }
    }
}

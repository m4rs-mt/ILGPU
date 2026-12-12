// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedZeroWarpMinMax.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SignedZeroWarpMinMax
// Float warp reductions and scans with the minimum and maximum order -0 below +0
// like .NET, wherever the zeros of opposite signs are: Math.Max(+0, -0) is +0 and
// Math.Min(-0, +0) is -0. Four lanes hold zeros, numbers and infinities in several
// combinations, and every lane result of the all-reduce, the inclusive scan and the
// exclusive scan is compared with the fold of the operation on the host (by bits).
// Mismatches are printed before the number of mismatches.
// Expected output: mismatches 0

using System;
using System.Globalization;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AllReduceMaxKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = Warp.AllReduce(data[index], XMath.Max);

    public static void AllReduceMinKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = Warp.AllReduce(data[index], XMath.Min);

    public static void InclusiveScanMaxKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = Warp.InclusiveScan(data[index], XMath.Max);

    public static void InclusiveScanMinKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = Warp.InclusiveScan(data[index], XMath.Min);

    public static void ExclusiveScanMaxKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = Warp.ExclusiveScan(
            data[index], float.NegativeInfinity, XMath.Max);

    public static void ExclusiveScanMinKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
        data[index] = Warp.ExclusiveScan(
            data[index], float.PositiveInfinity, XMath.Min);
}

static class Program
{
    const int Lanes = 4;

    static string Text(float value) =>
        value == 0 ? (float.IsNegative(value) ? "-0" : "+0")
        : value.ToString("R", CultureInfo.InvariantCulture);

    static string Text(float[] values) =>
        "[" + string.Join(", ", Array.ConvertAll(values, Text)) + "]";

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        float inf = float.PositiveInfinity;
        float[][] inputs =
        [
            [-0f, -0f, -0f, 0f],
            [0f, -0f, -0f, -0f],
            [-0f, 0f, -0f, -0f],
            [-0f, -0f, 0f, -0f],
            [-0f, -0f, -0f, -0f],
            [0f, 0f, 0f, -0f],
            [-0f, 0f, 0f, 0f],
            [0f, 0f, -0f, 0f],
            [0f, 0f, 0f, 0f],
            [-1f, -0f, -2f, -0f],
            [1f, 0f, 2f, 0f],
            [-0f, 0f, -1f, 1f],
            [-inf, -0f, 0f, inf],
            [-inf, -0f, -inf, -0f],
            [inf, 0f, inf, 0f],
        ];

        using var buffer = stream.Allocate1D<float>(Lanes);
        int mismatches = 0;
        for (int kernel = 0; kernel < 6; ++kernel)
        {
            bool isMax = kernel % 2 == 0;
            int kind = kernel / 2;
            foreach (var input in inputs)
            {
                buffer.CopyFromCPU(stream, input);
                switch (kernel)
                {
                    case 0: stream.Launch((Index1D)Lanes, i => Kernels.AllReduceMaxKernel(i, buffer.View)); break;
                    case 1: stream.Launch((Index1D)Lanes, i => Kernels.AllReduceMinKernel(i, buffer.View)); break;
                    case 2: stream.Launch((Index1D)Lanes, i => Kernels.InclusiveScanMaxKernel(i, buffer.View)); break;
                    case 3: stream.Launch((Index1D)Lanes, i => Kernels.InclusiveScanMinKernel(i, buffer.View)); break;
                    case 4: stream.Launch((Index1D)Lanes, i => Kernels.ExclusiveScanMaxKernel(i, buffer.View)); break;
                    default: stream.Launch((Index1D)Lanes, i => Kernels.ExclusiveScanMinKernel(i, buffer.View)); break;
                }
                stream.Synchronize();
                var actual = buffer.GetAsArray1D();

                for (int lane = 0; lane < Lanes; ++lane)
                {
                    // The lanes that the lane combines: all, a prefix including
                    // the lane, or a prefix excluding the lane
                    int count = kind == 0 ? Lanes : kind == 1 ? lane + 1 : lane;
                    float expected = isMax ? float.NegativeInfinity : inf;
                    for (int j = 0; j < count; ++j)
                        expected = isMax
                            ? Math.Max(expected, input[j])
                            : Math.Min(expected, input[j]);
                    if (BitConverter.SingleToInt32Bits(expected) ==
                        BitConverter.SingleToInt32Bits(actual[lane]))
                        continue;
                    Console.WriteLine(
                        $"{Text(input)} kernel {kernel} lane {lane}: expected " +
                        $"{Text(expected)} but got {Text(actual[lane])}");
                    ++mismatches;
                }
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}

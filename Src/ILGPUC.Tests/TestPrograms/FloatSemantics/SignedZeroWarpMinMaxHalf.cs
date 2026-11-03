// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedZeroWarpMinMaxHalf.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: SignedZeroWarpMinMaxHalf
// Half warp reductions and scans with the minimum and maximum order -0 below +0
// like .NET, wherever the zeros of opposite signs are: Half.Max(+0, -0) is +0 and
// Half.Min(-0, +0) is -0. Four lanes hold zeros, numbers and infinities in several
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
        Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
        data[index] = Warp.AllReduce(data[index], XMath.Max);

    public static void AllReduceMinKernel(
        Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
        data[index] = Warp.AllReduce(data[index], XMath.Min);

    public static void InclusiveScanMaxKernel(
        Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
        data[index] = Warp.InclusiveScan(data[index], XMath.Max);

    public static void InclusiveScanMinKernel(
        Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
        data[index] = Warp.InclusiveScan(data[index], XMath.Min);

    public static void ExclusiveScanMaxKernel(
        Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
        data[index] = Warp.ExclusiveScan(
            data[index], Half.NegativeInfinity, XMath.Max);

    public static void ExclusiveScanMinKernel(
        Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
        data[index] = Warp.ExclusiveScan(
            data[index], Half.PositiveInfinity, XMath.Min);
}

static class Program
{
    const int Lanes = 4;

    static string Text(Half value) =>
        value == Half.Zero ? (Half.IsNegative(value) ? "-0" : "+0")
        : value.ToString("R", CultureInfo.InvariantCulture);

    static string Text(Half[] values) =>
        "[" + string.Join(", ", Array.ConvertAll(values, Text)) + "]";

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        Half inf = Half.PositiveInfinity;
        Half z = Half.Zero;
        Half nz = Half.NegativeZero;
        Half[][] inputs =
        [
            [nz, nz, nz, z],
            [z, nz, nz, nz],
            [nz, z, nz, nz],
            [nz, nz, z, nz],
            [nz, nz, nz, nz],
            [z, z, z, nz],
            [nz, z, z, z],
            [z, z, nz, z],
            [z, z, z, z],
            [Half.NegativeOne, nz, (Half)(-2), nz],
            [Half.One, z, (Half)2, z],
            [nz, z, Half.NegativeOne, Half.One],
            [-inf, nz, z, inf],
            [-inf, nz, -inf, nz],
            [inf, z, inf, z],
        ];

        using var buffer = stream.Allocate1D<Half>(Lanes);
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
                    Half expected = isMax ? Half.NegativeInfinity : inf;
                    for (int j = 0; j < count; ++j)
                        expected = isMax
                            ? Half.Max(expected, input[j])
                            : Half.Min(expected, input[j]);
                    if (BitConverter.HalfToInt16Bits(expected) ==
                        BitConverter.HalfToInt16Bits(actual[lane]))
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

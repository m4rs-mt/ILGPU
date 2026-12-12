// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolIntCompare.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: BoolIntCompare
// Kernel compares bools turned into ints with `flag ? 1 : 0` with integers other
// than 0 and 1. Optimized IL keeps the bool and compares it with the integer
// directly, such as `ldarg flag; ldc.i4.0; cgt.un; ldc.i4.2; clt`: constant bools
// (static readonly fields), bool parameters and per-lane bools, compared with
// constants, a parameter and the lane index, plus all six operators against 0 and 1,
// the bool on the right and two non-constant bools as controls. The kernel runs
// with the flag set and cleared. The host compares the results with the values
// .NET computes.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Constants
{
    public static readonly bool On = true;
    public static readonly bool Off = false;
}

static class Kernels
{
    public const int Paths = 30;

    public static void BoolIntCompareKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        bool flag,
        int n)
    {
        int x = index;
        int o = x * Paths;
        data[o] = (Constants.On ? 1 : 0) < 2 ? 1 : 0;
        data[o + 1] = (Constants.On ? 1 : 0) == 2 ? 1 : 0;
        data[o + 2] = (Constants.Off ? 1 : 0) > -1 ? 1 : 0;
        data[o + 3] = (Constants.On ? 1 : 0) >= n ? 1 : 0;
        data[o + 4] = (flag ? 1 : 0) < 2 ? 1 : 0;
        data[o + 5] = (flag ? 1 : 0) == n ? 1 : 0;
        data[o + 6] = (flag ? 1 : 0) != n ? 1 : 0;
        data[o + 7] = (flag ? 1 : 0) > -1 ? 1 : 0;
        data[o + 8] = (flag ? 1 : 0) >= n ? 1 : 0;
        data[o + 9] = (flag ? 1 : 0) < n ? 7 : 3;
        data[o + 10] = (uint)(flag ? 1 : 0) < 2u ? 1 : 0;
        data[o + 11] = (x > 1 ? 1 : 0) < x ? 1 : 0;
        data[o + 12] = (x > 1 ? 1 : 0) == x - 1 ? 1 : 0;
        data[o + 13] = (flag ? 1 : 0) == 0 ? 1 : 0;
        data[o + 14] = (flag ? 1 : 0) != 0 ? 1 : 0;
        data[o + 15] = (flag ? 1 : 0) < 0 ? 1 : 0;
        data[o + 16] = (flag ? 1 : 0) <= 0 ? 1 : 0;
        data[o + 17] = (flag ? 1 : 0) > 0 ? 1 : 0;
        data[o + 18] = (flag ? 1 : 0) >= 0 ? 1 : 0;
        data[o + 19] = (flag ? 1 : 0) == 1 ? 1 : 0;
        data[o + 20] = (flag ? 1 : 0) != 1 ? 1 : 0;
        data[o + 21] = (flag ? 1 : 0) < 1 ? 1 : 0;
        data[o + 22] = (flag ? 1 : 0) <= 1 ? 1 : 0;
        data[o + 23] = (flag ? 1 : 0) > 1 ? 1 : 0;
        data[o + 24] = (flag ? 1 : 0) >= 1 ? 1 : 0;
        data[o + 25] = 2 > (flag ? 1 : 0) ? 1 : 0;
        data[o + 26] = (x > 1 ? 1 : 0) < (flag ? 1 : 0) ? 1 : 0;
        data[o + 27] = (x > 1 ? 1 : 0) <= (flag ? 1 : 0) ? 1 : 0;
        data[o + 28] = (x > 1 ? 1 : 0) > (flag ? 1 : 0) ? 1 : 0;
        data[o + 29] = (x > 1 ? 1 : 0) >= (flag ? 1 : 0) ? 1 : 0;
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

        const int Lanes = 4;
        int mismatches = 0;
        foreach (bool flag in new[] { true, false })
        {
            mismatches += Run(stream, Lanes, flag);
        }
        Console.WriteLine($"mismatches {mismatches}");
    }

    static int Run(AcceleratorStream stream, int lanes, bool flag)
    {
        const int N = 2;
        using var buffer = stream.Allocate1D<int>(lanes * Kernels.Paths);
        stream.Launch(
            (Index1D)lanes,
            index => Kernels.BoolIntCompareKernel(index, buffer.View, flag, N));
        stream.Synchronize();

        var data = buffer.GetAsArray1D();
        int n = N;
        int mismatches = 0;
        for (int x = 0; x < lanes; ++x)
        {
            int[] expected =
            [
                (Constants.On ? 1 : 0) < 2 ? 1 : 0,
                (Constants.On ? 1 : 0) == 2 ? 1 : 0,
                (Constants.Off ? 1 : 0) > -1 ? 1 : 0,
                (Constants.On ? 1 : 0) >= n ? 1 : 0,
                (flag ? 1 : 0) < 2 ? 1 : 0,
                (flag ? 1 : 0) == n ? 1 : 0,
                (flag ? 1 : 0) != n ? 1 : 0,
                (flag ? 1 : 0) > -1 ? 1 : 0,
                (flag ? 1 : 0) >= n ? 1 : 0,
                (flag ? 1 : 0) < n ? 7 : 3,
                (uint)(flag ? 1 : 0) < 2u ? 1 : 0,
                (x > 1 ? 1 : 0) < x ? 1 : 0,
                (x > 1 ? 1 : 0) == x - 1 ? 1 : 0,
                (flag ? 1 : 0) == 0 ? 1 : 0,
                (flag ? 1 : 0) != 0 ? 1 : 0,
                (flag ? 1 : 0) < 0 ? 1 : 0,
                (flag ? 1 : 0) <= 0 ? 1 : 0,
                (flag ? 1 : 0) > 0 ? 1 : 0,
                (flag ? 1 : 0) >= 0 ? 1 : 0,
                (flag ? 1 : 0) == 1 ? 1 : 0,
                (flag ? 1 : 0) != 1 ? 1 : 0,
                (flag ? 1 : 0) < 1 ? 1 : 0,
                (flag ? 1 : 0) <= 1 ? 1 : 0,
                (flag ? 1 : 0) > 1 ? 1 : 0,
                (flag ? 1 : 0) >= 1 ? 1 : 0,
                2 > (flag ? 1 : 0) ? 1 : 0,
                (x > 1 ? 1 : 0) < (flag ? 1 : 0) ? 1 : 0,
                (x > 1 ? 1 : 0) <= (flag ? 1 : 0) ? 1 : 0,
                (x > 1 ? 1 : 0) > (flag ? 1 : 0) ? 1 : 0,
                (x > 1 ? 1 : 0) >= (flag ? 1 : 0) ? 1 : 0,
            ];
            for (int p = 0; p < Kernels.Paths; ++p)
            {
                int actual = data[x * Kernels.Paths + p];
                if (actual == expected[p])
                    continue;
                ++mismatches;
                Console.WriteLine(
                    $"FAIL flag {flag} lane {x} path {p} exp={expected[p]} act={actual}");
            }
        }
        return mismatches;
    }
}

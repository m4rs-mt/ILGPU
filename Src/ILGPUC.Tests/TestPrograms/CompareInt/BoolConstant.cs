// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolConstant.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: BoolConstant
// Kernel turns constant bools into ints with `flag ? 1 : 0`, which optimized IL
// computes as an unsigned greater-than comparison of the bool with 0: static
// readonly bool fields, bool literals passed to a helper and helpers returning
// a constant bool, next to bools that are not constant. The host compares the
// results with the values .NET computes.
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
    public const int Paths = 12;

    static int ToInt(bool value) => value ? 1 : 0;

    static bool IsOn() => Constants.On;

    public static void BoolConstantKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        bool flag)
    {
        int o = index * Paths;
        data[o] = Constants.On ? 1 : 0;
        data[o + 1] = Constants.Off ? 1 : 0;
        data[o + 2] = (Constants.On ? 1 : 0) + index;
        data[o + 3] = ToInt(Constants.On);
        data[o + 4] = ToInt(Constants.Off);
        data[o + 5] = ToInt(true);
        data[o + 6] = ToInt(false);
        data[o + 7] = IsOn() ? 1 : 0;
        data[o + 8] = !Constants.On ? 1 : 0;
        data[o + 9] = Constants.On == Constants.Off ? 1 : 0;
        data[o + 10] = ToInt(index > 1);
        data[o + 11] = flag ? 1 : 0;
    }
}

static class Program
{
    static int ToInt(bool value) => value ? 1 : 0;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        const int Lanes = 4;
        using var buffer = stream.Allocate1D<int>(Lanes * Kernels.Paths);
        stream.Launch(
            (Index1D)Lanes,
            index => Kernels.BoolConstantKernel(index, buffer.View, true));
        stream.Synchronize();

        var data = buffer.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < Lanes; ++i)
        {
            int[] expected =
            [
                Constants.On ? 1 : 0,
                Constants.Off ? 1 : 0,
                (Constants.On ? 1 : 0) + i,
                ToInt(Constants.On),
                ToInt(Constants.Off),
                ToInt(true),
                ToInt(false),
                Constants.On ? 1 : 0,
                !Constants.On ? 1 : 0,
                Constants.On == Constants.Off ? 1 : 0,
                ToInt(i > 1),
                1,
            ];
            for (int p = 0; p < Kernels.Paths; ++p)
            {
                int actual = data[i * Kernels.Paths + p];
                if (actual == expected[p])
                    continue;
                ++mismatches;
                Console.WriteLine(
                    $"FAIL lane {i} path {p} exp={expected[p]} act={actual}");
            }
        }
        Console.WriteLine($"mismatches {mismatches}");
    }
}

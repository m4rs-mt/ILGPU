// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolOrderedPair.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: BoolOrderedPair
// Kernel compares two bools turned into ints with `a ? 1 : 0` in every ordered
// comparison kind. Optimized IL computes `a ? 1 : 0` as a bool (`ldc.i4.0; cgt.un`)
// and compares the two bools: as values (clt, cgt), in conditional branches (blt,
// ble, bgt, bge) and unsigned (clt.un, cgt.un, blt.un, ble.un, bgt.un, bge.un). The
// host compares the results with the values .NET computes.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Paths = 16;

    public static void BoolOrderedPairKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = input[index];
        bool a = (value & 1) != 0;
        bool b = (value & 2) != 0;
        int o = index * Paths;
        data[o] = (a ? 1 : 0) < (b ? 1 : 0) ? 1 : 0;
        data[o + 1] = (a ? 1 : 0) <= (b ? 1 : 0) ? 1 : 0;
        data[o + 2] = (a ? 1 : 0) > (b ? 1 : 0) ? 1 : 0;
        data[o + 3] = (a ? 1 : 0) >= (b ? 1 : 0) ? 1 : 0;
        data[o + 4] = (a ? 1 : 0) < (b ? 1 : 0) ? 7 : 3;
        data[o + 5] = (a ? 1 : 0) <= (b ? 1 : 0) ? 7 : 3;
        data[o + 6] = (a ? 1 : 0) > (b ? 1 : 0) ? 7 : 3;
        data[o + 7] = (a ? 1 : 0) >= (b ? 1 : 0) ? 7 : 3;
        data[o + 8] = (uint)(a ? 1 : 0) < (uint)(b ? 1 : 0) ? 1 : 0;
        data[o + 9] = (uint)(a ? 1 : 0) <= (uint)(b ? 1 : 0) ? 1 : 0;
        data[o + 10] = (uint)(a ? 1 : 0) > (uint)(b ? 1 : 0) ? 1 : 0;
        data[o + 11] = (uint)(a ? 1 : 0) >= (uint)(b ? 1 : 0) ? 1 : 0;
        data[o + 12] = (uint)(a ? 1 : 0) < (uint)(b ? 1 : 0) ? 7 : 3;
        data[o + 13] = (uint)(a ? 1 : 0) <= (uint)(b ? 1 : 0) ? 7 : 3;
        data[o + 14] = (uint)(a ? 1 : 0) > (uint)(b ? 1 : 0) ? 7 : 3;
        data[o + 15] = (uint)(a ? 1 : 0) >= (uint)(b ? 1 : 0) ? 7 : 3;
    }
}

static class Program
{
    static int[] Expected(bool a, bool b) =>
        [
            (a ? 1 : 0) < (b ? 1 : 0) ? 1 : 0,
            (a ? 1 : 0) <= (b ? 1 : 0) ? 1 : 0,
            (a ? 1 : 0) > (b ? 1 : 0) ? 1 : 0,
            (a ? 1 : 0) >= (b ? 1 : 0) ? 1 : 0,
            (a ? 1 : 0) < (b ? 1 : 0) ? 7 : 3,
            (a ? 1 : 0) <= (b ? 1 : 0) ? 7 : 3,
            (a ? 1 : 0) > (b ? 1 : 0) ? 7 : 3,
            (a ? 1 : 0) >= (b ? 1 : 0) ? 7 : 3,
            (uint)(a ? 1 : 0) < (uint)(b ? 1 : 0) ? 1 : 0,
            (uint)(a ? 1 : 0) <= (uint)(b ? 1 : 0) ? 1 : 0,
            (uint)(a ? 1 : 0) > (uint)(b ? 1 : 0) ? 1 : 0,
            (uint)(a ? 1 : 0) >= (uint)(b ? 1 : 0) ? 1 : 0,
            (uint)(a ? 1 : 0) < (uint)(b ? 1 : 0) ? 7 : 3,
            (uint)(a ? 1 : 0) <= (uint)(b ? 1 : 0) ? 7 : 3,
            (uint)(a ? 1 : 0) > (uint)(b ? 1 : 0) ? 7 : 3,
            (uint)(a ? 1 : 0) >= (uint)(b ? 1 : 0) ? 7 : 3,
        ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int[] inputData = [0, 1, 2, 3, 3, 2, 1, 0];
        using var input = stream.Allocate1D(inputData);
        using var buffer = stream.Allocate1D<int>(inputData.Length * Kernels.Paths);
        stream.Launch(
            (Index1D)inputData.Length,
            index => Kernels.BoolOrderedPairKernel(index, input.View, buffer.View));
        stream.Synchronize();

        var data = buffer.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < inputData.Length; ++i)
        {
            int value = inputData[i];
            int[] expected = Expected((value & 1) != 0, (value & 2) != 0);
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

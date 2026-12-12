// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolOrdered.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: BoolOrdered
// Kernel compares bools turned into ints with `a ? 1 : 0` with the constants 0 and 1
// in every comparison kind. Optimized IL computes `a ? 1 : 0` as a bool (`ldc.i4.0;
// cgt.un`) and compares it with the constant as a bool: as values (cgt, clt, ceq),
// in conditional branches (bgt, bge, blt, ble, beq, bne.un) and unsigned (cgt.un,
// bge.un, ble.un). The host compares the results with the values .NET computes.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int Paths = 27;

    public static void BoolOrderedKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        bool a = input[index] != 0;
        int o = index * Paths;
        data[o] = (a ? 1 : 0) > 0 ? 1 : 0;
        data[o + 1] = (a ? 1 : 0) > 1 ? 1 : 0;
        data[o + 2] = (a ? 1 : 0) < 0 ? 1 : 0;
        data[o + 3] = (a ? 1 : 0) < 1 ? 1 : 0;
        data[o + 4] = (a ? 1 : 0) >= 0 ? 1 : 0;
        data[o + 5] = (a ? 1 : 0) >= 1 ? 1 : 0;
        data[o + 6] = (a ? 1 : 0) <= 0 ? 1 : 0;
        data[o + 7] = (a ? 1 : 0) <= 1 ? 1 : 0;
        data[o + 8] = (a ? 1 : 0) == 0 ? 1 : 0;
        data[o + 9] = (a ? 1 : 0) == 1 ? 1 : 0;
        data[o + 10] = (a ? 1 : 0) != 0 ? 1 : 0;
        data[o + 11] = (a ? 1 : 0) != 1 ? 1 : 0;
        data[o + 12] = (a ? 1 : 0) > 0 ? 7 : 3;
        data[o + 13] = (a ? 1 : 0) > 1 ? 7 : 3;
        data[o + 14] = (a ? 1 : 0) < 0 ? 7 : 3;
        data[o + 15] = (a ? 1 : 0) < 1 ? 7 : 3;
        data[o + 16] = (a ? 1 : 0) >= 0 ? 7 : 3;
        data[o + 17] = (a ? 1 : 0) >= 1 ? 7 : 3;
        data[o + 18] = (a ? 1 : 0) <= 0 ? 7 : 3;
        data[o + 19] = (a ? 1 : 0) <= 1 ? 7 : 3;
        data[o + 20] = (a ? 1 : 0) == 0 ? 7 : 3;
        data[o + 21] = (a ? 1 : 0) == 1 ? 7 : 3;
        data[o + 22] = (a ? 1 : 0) != 0 ? 7 : 3;
        data[o + 23] = (a ? 1 : 0) != 1 ? 7 : 3;
        data[o + 24] = (uint)(a ? 1 : 0) > 1u ? 1 : 0;
        data[o + 25] = (uint)(a ? 1 : 0) >= 1u ? 7 : 3;
        data[o + 26] = (uint)(a ? 1 : 0) <= 0u ? 7 : 3;
    }
}

static class Program
{
    static int[] Expected(bool a) =>
        [
            (a ? 1 : 0) > 0 ? 1 : 0,
            (a ? 1 : 0) > 1 ? 1 : 0,
            (a ? 1 : 0) < 0 ? 1 : 0,
            (a ? 1 : 0) < 1 ? 1 : 0,
            (a ? 1 : 0) >= 0 ? 1 : 0,
            (a ? 1 : 0) >= 1 ? 1 : 0,
            (a ? 1 : 0) <= 0 ? 1 : 0,
            (a ? 1 : 0) <= 1 ? 1 : 0,
            (a ? 1 : 0) == 0 ? 1 : 0,
            (a ? 1 : 0) == 1 ? 1 : 0,
            (a ? 1 : 0) != 0 ? 1 : 0,
            (a ? 1 : 0) != 1 ? 1 : 0,
            (a ? 1 : 0) > 0 ? 7 : 3,
            (a ? 1 : 0) > 1 ? 7 : 3,
            (a ? 1 : 0) < 0 ? 7 : 3,
            (a ? 1 : 0) < 1 ? 7 : 3,
            (a ? 1 : 0) >= 0 ? 7 : 3,
            (a ? 1 : 0) >= 1 ? 7 : 3,
            (a ? 1 : 0) <= 0 ? 7 : 3,
            (a ? 1 : 0) <= 1 ? 7 : 3,
            (a ? 1 : 0) == 0 ? 7 : 3,
            (a ? 1 : 0) == 1 ? 7 : 3,
            (a ? 1 : 0) != 0 ? 7 : 3,
            (a ? 1 : 0) != 1 ? 7 : 3,
            (uint)(a ? 1 : 0) > 1u ? 1 : 0,
            (uint)(a ? 1 : 0) >= 1u ? 7 : 3,
            (uint)(a ? 1 : 0) <= 0u ? 7 : 3,
        ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int[] inputData = [0, 1, 1, 0];
        using var input = stream.Allocate1D(inputData);
        using var buffer = stream.Allocate1D<int>(inputData.Length * Kernels.Paths);
        stream.Launch(
            (Index1D)inputData.Length,
            index => Kernels.BoolOrderedKernel(index, input.View, buffer.View));
        stream.Synchronize();

        var data = buffer.GetAsArray1D();
        int mismatches = 0;
        for (int i = 0; i < inputData.Length; ++i)
        {
            int[] expected = Expected(inputData[i] != 0);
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

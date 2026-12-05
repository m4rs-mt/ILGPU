// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FoldedBranchPhi.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: FoldedBranchPhi
// Phis merging a value from a block that a constant condition removes.
// Disabled is a static readonly bool (false) the frontend folds.
//   Launch 1: DoWhileKernel: value = index; do value += 2 while (Disabled) -> 2 3 4 5
//     (the folded back edge leaves the loop header with a single predecessor)
//   Launch 2: SwitchKernel: mode = Disabled ? 1 : 2 -> value = index + 7 -> 7 8 9 10
//     (the switch on the constant mode is folded, removing the other cases)
// Expected output: 2 3 4 5 7 8 9 10

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    private static readonly bool Disabled = false;

    public static void DoWhileKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = index;
        do
        {
            value += 2;
        }
        while (Disabled);
        data[index] = value;
    }

    public static void SwitchKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int mode = Disabled ? 1 : 2;
        int value = index;
        switch (mode)
        {
            case 0:
                value = index + 1;
                break;
            case 1:
                value = index * 3;
                break;
            case 2:
                value = index + 7;
                break;
        }
        data[index] = value;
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

        using var buffer = stream.Allocate1D<int>(4);
        stream.Launch((Index1D)4, index => Kernels.DoWhileKernel(index, buffer.View));
        Print(stream, buffer);
        stream.Launch((Index1D)4, index => Kernels.SwitchKernel(index, buffer.View));
        Print(stream, buffer);
    }

    static void Print(AcceleratorStream stream, MemoryBuffer1D<int, Stride1D.Dense> buffer)
    {
        stream.Synchronize();
        foreach (var v in buffer.GetAsArray1D())
            Console.WriteLine(v);
    }
}

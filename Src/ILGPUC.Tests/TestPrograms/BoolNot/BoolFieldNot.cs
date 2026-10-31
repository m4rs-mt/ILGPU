// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolFieldNot.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: BoolFieldNot
// Kernel loads a struct with a bool field, branches on the field and passes the negated
// field to a non-inlined function.
// Items: {10,T} {20,F} {30,T} {40,F}
// Expected output (value or -1, negated flag per thread): 10 0 -1 1 30 0 -1 1

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;

[StructLayout(LayoutKind.Sequential)]
struct Item
{
    public int Value;
    public bool Flag;
}

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ToInt(bool value) => value ? 1 : 0;

    public static void BoolFieldNotKernel(
        Index1D index,
        ArrayView1D<Item, Stride1D.Dense> items,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        Item item = items[index];
        if (item.Flag)
            output[index * 2] = item.Value;
        else
            output[index * 2] = -1;
        output[index * 2 + 1] = ToInt(!item.Flag);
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

        var data = new Item[]
        {
            new Item { Value = 10, Flag = true },
            new Item { Value = 20, Flag = false },
            new Item { Value = 30, Flag = true },
            new Item { Value = 40, Flag = false },
        };
        using var items = stream.Allocate1D(data);
        using var output = stream.Allocate1D<int>(8);
        stream.Launch(
            (Index1D)4,
            index => Kernels.BoolFieldNotKernel(index, items.View, output.View));
        stream.Synchronize();

        foreach (var v in output.GetAsArray1D())
            Console.WriteLine(v);
    }
}

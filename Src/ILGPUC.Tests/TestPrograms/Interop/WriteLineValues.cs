// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WriteLineValues.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: WriteLineValues
// A kernel writes a bool, a char above 255, a float and a half, which the CPU
// formats as .NET values and the GPU backends with printf conversions.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ValuesKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = data[index];
        if (index.X == 0)
        {
            Interop.WriteLine(
                "{0} {1} {2} {3}",
                value != 0,
                (char)(value + 0x20AA),
                value * 0.25f,
                (Half)(value * 0.5f));
        }
        data[index] = value + 1;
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

        using var buffer = stream.Allocate1D(new[] { 2, 3 });
        var view = buffer.View;
        stream.Launch((Index1D)2, index => Kernels.ValuesKernel(index, view));
        stream.Synchronize();

        foreach (var v in buffer.GetAsArray1D())
            Console.WriteLine(v);
    }
}

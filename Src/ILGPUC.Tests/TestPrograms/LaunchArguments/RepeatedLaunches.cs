// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RepeatedLaunches.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: a kernel launched first with an int and then with a float
// argument for the same float parameter. Each line prints the values the
// kernel wrote.
// Expected output: int 3 6 | float 2.5 5

using System;
using System.Globalization;
using System.Linq;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void RepeatedKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output,
        float scale)
    {
        output[index] = (index + 1) * scale;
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

        using var output = stream.Allocate1D<float>(2);
        var view = output.View;

        stream.Launch((Index1D)2, i => Kernels.RepeatedKernel(i, view, 3));
        stream.Synchronize();
        Print("int", output.GetAsArray1D());

        stream.Launch((Index1D)2, i => Kernels.RepeatedKernel(i, view, 2.5f));
        stream.Synchronize();
        Print("float", output.GetAsArray1D());
    }

    static void Print(string label, float[] values) =>
        Console.WriteLine(
            label + " " + string.Join(
                " ",
                values.Select(v => v.ToString(CultureInfo.InvariantCulture))));
}

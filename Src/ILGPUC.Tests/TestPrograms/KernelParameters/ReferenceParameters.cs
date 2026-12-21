// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReferenceParameters.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ReferenceParameters
// Kernel methods with a class, a string and an array parameter, and with a
// struct holding a string, and an inline kernel capturing such a struct.
// Kernels cannot receive references to host objects, so the build rejects the
// five arguments and captures with ILGPU1103 instead of failing while
// compiling the kernels.

using System;
using ILGPU;
using ILGPU.Runtime;

class Box
{
    public int X;
}

struct Named
{
    public string Name;
    public int B;
}

static class Kernels
{
    public static void BoxKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, Box box) =>
        output[0] = box.X;

    public static void StringKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, string text) =>
        output[0] = text.Length;

    public static void ArrayKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, int[] values) =>
        output[0] = values[0];

    public static void NamedKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, Named named) =>
        output[0] = named.B;
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var output = stream.Allocate1D<int>(1);
        var view = output.View;

        var box = new Box { X = 1 };
        var values = new int[] { 2 };
        var named = new Named { Name = "abc", B = 3 };
        stream.Launch((Index1D)1, i => Kernels.BoxKernel(i, view, box));
        stream.Launch((Index1D)1, i => Kernels.StringKernel(i, view, named.Name));
        stream.Launch((Index1D)1, i => Kernels.ArrayKernel(i, view, values));
        stream.Launch((Index1D)1, i => Kernels.NamedKernel(i, view, named));
        stream.Launch((Index1D)1, i => view[0] = named.B);
        stream.Synchronize();
        Console.WriteLine($"result {output.GetAsArray1D()[0]}");
    }
}

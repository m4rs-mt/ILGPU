// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DisposedAccelerator.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: DisposedAccelerator
// Two accelerators of the same device load the same kernel. Each accelerator
// launches the kernel it loaded itself, so a launch on the first accelerator
// still runs after the second one was disposed, and the other way round.
// Expected output: first 0 3 6 9, second 0 3 6 9, first after dispose 0 3 6 9,
// third 0 3 6 9, third after dispose 0 3 6 9.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ScaleKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int factor) =>
        data[index] = index * factor;
}

static class Program
{
    static void Run(Accelerator accelerator, string label)
    {
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<int>(4);
        var view = buffer.View;
        stream.Launch((Index1D)4, index => Kernels.ScaleKernel(index, view, 3));
        stream.Synchronize();
        Console.WriteLine($"{label} {string.Join(" ", buffer.GetAsArray1D())}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        var device = context.GetPreferredDevice(preferCPU: false);

        var first = device.CreateAccelerator(context);
        Run(first, "first");
        using (var second = device.CreateAccelerator(context))
            Run(second, "second");
        Run(first, "first after dispose");

        // An accelerator created after the first one launched the kernel
        using var third = device.CreateAccelerator(context);
        Run(third, "third");
        first.Dispose();
        Run(third, "third after dispose");
    }
}

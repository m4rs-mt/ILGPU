// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompiledKernelRegistration.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: CompiledKernelRegistration
// Launches three kernels, which the compiled program registers one by one with
// the context for the accelerator type it was compiled for. Reports the number
// of registered kernels, which counts every kernel once, the accelerator type
// of the preferred device of a context with all devices of the machine, which
// is a device of the accelerator type the kernels were compiled for (the CPU
// when a GPU is present, which cannot run CPU kernels), and whether the warp
// dimension the kernels were compiled for is the warp size of the accelerator.
// Expected output: registered kernels 3, registered kernels per type 3,
// preferred device <accelerator type>, warp dimension matches True

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void FirstKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = index + 1;

    public static void SecondKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = index * 2;

    public static void ThirdKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output) =>
        output[index] = Warp.Dimension;
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        var preferred = context.GetPreferredDevice(preferCPU: false);
        using var accelerator = preferred.CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var output = stream.Allocate1D<int>(4);
        stream.Launch((Index1D)4, index => Kernels.FirstKernel(index, output.View));
        stream.Launch((Index1D)4, index => Kernels.SecondKernel(index, output.View));
        stream.Launch((Index1D)4, index => Kernels.ThirdKernel(index, output.View));
        stream.Synchronize();
        var warpDimension = output.GetAsArray1D()[0];

        int perType = 0;
        for (var type = AcceleratorType.None; type < AcceleratorType.NumAcceleratorTypes;
            ++type)
        {
            perType += Context.GetNumCompiledKernels(type);
        }

        Console.WriteLine($"registered kernels {Context.NumCompiledKernels}");
        Console.WriteLine($"registered kernels per type {perType}");
        Console.WriteLine($"preferred device {preferred.AcceleratorType}");
        Console.WriteLine(
            $"warp dimension matches {warpDimension == accelerator.WarpSize}");
    }
}

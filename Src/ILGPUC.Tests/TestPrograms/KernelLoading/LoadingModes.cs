// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LoadingModes.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LoadingModes
// By default an accelerator loads each kernel when it is launched first, so a
// kernel that is never launched is never loaded. LoadKernels loads all
// registered kernels at once. With KernelLoadingMode.Eager the accelerator
// loads all registered kernels when it is created.
// Expected output: the mode and the status of both kernels after each step,
// and the results of the launches.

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

    public static void OffsetKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int offset) =>
        data[index] = index + offset;
}

static class Program
{
    static void Scale(Accelerator accelerator, string label)
    {
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<int>(4);
        var view = buffer.View;
        stream.Launch((Index1D)4, index => Kernels.ScaleKernel(index, view, 3));
        stream.Synchronize();
        Console.WriteLine($"{label} {string.Join(" ", buffer.GetAsArray1D())}");
    }

    static void Offset(Accelerator accelerator, string label)
    {
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<int>(4);
        var view = buffer.View;
        stream.Launch((Index1D)4, index => Kernels.OffsetKernel(index, view, 5));
        stream.Synchronize();
        Console.WriteLine($"{label} {string.Join(" ", buffer.GetAsArray1D())}");
    }

    static void PrintStatus(Accelerator accelerator, string label)
    {
        var scale = accelerator.GetKernelStatus("Kernels.ScaleKernel");
        var offset = accelerator.GetKernelStatus("Kernels.OffsetKernel");
        Console.WriteLine(
            $"{label} ScaleKernel {scale?.State} OffsetKernel {offset?.State}");
    }

    static void Main()
    {
        using (var context = Context.Create(b => b.Default()))
        {
            Console.WriteLine($"mode {context.Properties.KernelLoadingMode}");
            using var accelerator = context.GetPreferredDevice(preferCPU: false)
                .CreateAccelerator(context);
            PrintStatus(accelerator, "created");
            Scale(accelerator, "scale");
            PrintStatus(accelerator, "launched");

            var report = accelerator.LoadKernels().EnsureAllLoaded();
            Console.WriteLine(
                $"report {report.Kernels.Length} all loaded {report.AllLoaded}");
            PrintStatus(accelerator, "loaded");
        }

        using (var context = Context.Create(
            b => b.Default().KernelLoading(KernelLoadingMode.Eager)))
        {
            Console.WriteLine($"mode {context.Properties.KernelLoadingMode}");
            using var accelerator = context.GetPreferredDevice(preferCPU: false)
                .CreateAccelerator(context);
            PrintStatus(accelerator, "created");
            Scale(accelerator, "scale");
            Offset(accelerator, "offset");
        }
    }
}

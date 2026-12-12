// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ParallelFirstLaunch.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ParallelFirstLaunch
// Eight threads launch a kernel that the accelerator has not loaded yet at the
// same time, each on a stream of its own. The accelerator loads the kernel for
// the first launch and every launch runs it.
// Expected output: before NotLoaded, threads 8 correct 8, after Loaded.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
    const int NumThreads = 8;
    const int Length = 1024;

    static bool Run(Accelerator accelerator, Barrier barrier, int factor)
    {
        using var stream = accelerator.CreateStream();
        using var buffer = stream.Allocate1D<int>(Length);
        var view = buffer.View;
        barrier.SignalAndWait();
        stream.Launch((Index1D)Length, index => Kernels.ScaleKernel(index, view, factor));
        stream.Synchronize();
        var values = buffer.GetAsArray1D();
        return Enumerable.Range(0, Length).All(i => values[i] == i * factor);
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: false)
            .CreateAccelerator(context);
        var state = accelerator.GetKernelStatus("Kernels.ScaleKernel")?.State;
        Console.WriteLine($"before {state}");

        using var barrier = new Barrier(NumThreads);
        var tasks = Enumerable.Range(1, NumThreads)
            .Select(factor => Task.Factory.StartNew(
                () => Run(accelerator, barrier, factor),
                TaskCreationOptions.LongRunning))
            .ToArray();
        var results = Task.WhenAll(tasks).GetAwaiter().GetResult();
        Console.WriteLine($"threads {results.Length} correct {results.Count(r => r)}");
        state = accelerator.GetKernelStatus("Kernels.ScaleKernel")?.State;
        Console.WriteLine($"after {state}");
    }
}

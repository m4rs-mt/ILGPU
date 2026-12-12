// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PipelineGroupLimit.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: PipelineGroupLimit
// A Metal compute pipeline can allow fewer threads per threadgroup than its
// device, for example when the kernel uses many registers on a GPU without
// dynamic caching. A dispatch with larger threadgroups runs no threads and
// reports no error. Apple GPUs with dynamic caching keep the device limit for
// every kernel, so the program builds such a pipeline itself: it loads a
// Metal kernel declared with max_total_threads_per_threadgroup(256) that
// counts its threads and the largest threadgroup it runs in, and makes the
// generated launchers of three kernels with the same parameters dispatch it:
// a compiled kernel with the id of a generated kernel replaces its loaded
// kernel on the accelerator.
// Implicitly grouped launches run in groups that fit the pipeline, and
// explicitly grouped launches with larger groups are rejected.
// Expected output: limit 256 max 256 auto 256, implicit 5000 threads 5000 group 256,
// implicit 2D 3000 threads 3000 group 256, explicit 256 threads 2048 group 256,
// explicit 512 rejected True, the message, and threads 0.

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;

static class Kernels
{
    public static void ImplicitCountKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counts) =>
        Atomic.Add(ref counts[0], 1);

    public static void Implicit2DCountKernel(
        Index2D index,
        ArrayView1D<int, Stride1D.Dense> counts) =>
        Atomic.Add(ref counts[0], 1);

    public static void GroupedCountKernel(ArrayView1D<int, Stride1D.Dense> counts) =>
        Atomic.Add(ref counts[0], 1);
}

static class Program
{
    /// <summary>
    /// Counts the threads of a dispatch in counts[0] and records the size of
    /// their threadgroups in counts[1]. The kernels above pass the data of
    /// their view as the first argument.
    /// </summary>
    const string LimitedSource = """
        #include <metal_stdlib>
        using namespace metal;

        [[max_total_threads_per_threadgroup(256)]]
        kernel void LimitedCountKernel(
            device atomic_int* counts [[buffer(0)]],
            uint groupSize [[threads_per_threadgroup]])
        {
            atomic_fetch_add_explicit(&counts[0], 1, memory_order_relaxed);
            atomic_fetch_max_explicit(
                &counts[1], (int)groupSize, memory_order_relaxed);
        }
        """;

    /// <summary>
    /// Returns the id of the generated compiled kernel of the given kernel.
    /// </summary>
    static Guid GetKernelId(string kernelName)
    {
        foreach (var type in typeof(Program).Assembly.GetTypes())
        {
            if (type.IsSubclassOf(typeof(MetalCompiledKernel)) &&
                type.Name.Contains(kernelName, StringComparison.Ordinal))
            {
                return (Guid)type.GetField("KernelId")!.GetValue(null)!;
            }
        }
        throw new InvalidOperationException($"No compiled kernel {kernelName}");
    }

    /// <summary>
    /// Loads the limited kernel and makes the generated launcher of the given
    /// kernel dispatch it.
    /// </summary>
    static Kernel LoadLimitedKernel(MetalAccelerator accelerator, string kernelName) =>
        accelerator.LoadCompiledKernel(new MetalCompiledKernel(
            GetKernelId(kernelName),
            "LimitedCountKernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            MetalTargetOS.macOS,
            accelerator.Device.GPUFamily,
            LimitedSource));

    static void Print(string label, MemoryBuffer1D<int, Stride1D.Dense> counts)
    {
        var values = counts.GetAsArray1D();
        Console.WriteLine($"{label} threads {values[0]} group {values[1]}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = (MetalAccelerator)context
            .GetPreferredDevice(preferCPU: false)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var counts = stream.Allocate1D<int>(2);
        var view = counts.View;

        var implicitKernel = LoadLimitedKernel(accelerator, "ImplicitCountKernel");
        LoadLimitedKernel(accelerator, "Implicit2DCountKernel");
        LoadLimitedKernel(accelerator, "GroupedCountKernel");
        Console.WriteLine(
            $"limit {MetalAPI.GetPipelineMaxThreadsPerThreadgroup(
                ((MetalKernel)implicitKernel).PipelineState)} " +
            $"max {implicitKernel.MaxNumThreadsPerGroup} " +
            $"auto {implicitKernel.AutoGroupSize}");

        // Implicitly grouped launches
        counts.MemSetToZero();
        stream.Launch((Index1D)5000, index => Kernels.ImplicitCountKernel(index, view));
        stream.Synchronize();
        Print("implicit 5000", counts);

        counts.MemSetToZero();
        stream.Launch(
            new Index2D(300, 10),
            index => Kernels.Implicit2DCountKernel(index, view));
        stream.Synchronize();
        Print("implicit 2D 3000", counts);

        // Explicitly grouped launches
        counts.MemSetToZero();
        stream.Launch(
            new KernelConfig(8, 256),
            index => Kernels.GroupedCountKernel(view));
        stream.Synchronize();
        Print("explicit 256", counts);

        counts.MemSetToZero();
        bool rejected = false;
        try
        {
            stream.Launch(
                new KernelConfig(8, 512),
                index => Kernels.GroupedCountKernel(view));
            stream.Synchronize();
        }
        catch (InvalidOperationException exception)
        {
            rejected = true;
            Console.WriteLine(exception.Message);
        }
        Console.WriteLine($"explicit 512 rejected {rejected}");
        Print("explicit 512", counts);
    }
}

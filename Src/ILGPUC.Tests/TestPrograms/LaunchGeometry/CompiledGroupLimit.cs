// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompiledGroupLimit.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: CompiledGroupLimit
// The compiler sizes the shared memory of a kernel for the largest group of
// its target, which some devices exceed, such as OpenCL CPU devices. The
// program loads a Metal kernel whose compiled kernel reports 128 threads per
// group, below the limits of the device and its pipeline, and makes the
// generated launchers of two kernels with the same parameters dispatch it:
// a compiled kernel with the id of a generated kernel replaces its loaded
// kernel on the accelerator.
// Implicitly grouped launches run in groups of 128 threads, and explicitly
// grouped launches with larger groups are rejected.
// Expected output: max 128 auto 128, implicit 5000 threads 5000 group 128,
// explicit 128 threads 1024 group 128, the message, explicit 256 rejected
// True and threads 0.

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

    public static void GroupedCountKernel(ArrayView1D<int, Stride1D.Dense> counts) =>
        Atomic.Add(ref counts[0], 1);
}

/// <summary>
/// A Metal kernel compiled for groups of at most 128 threads.
/// </summary>
sealed class SmallGroupCompiledKernel(
    Guid kernelId,
    MetalGPUFamily gpuFamily,
    string source) :
    MetalCompiledKernel(
        kernelId,
        "SmallGroupCountKernel",
        CompiledKernelType.Auto,
        CompiledKernelSharedMemoryMode.Static,
        MetalTargetOS.macOS,
        gpuFamily,
        source)
{
    public override int? MaxNumThreadsPerGroup => 128;
}

static class Program
{
    /// <summary>
    /// Counts the threads of a dispatch in counts[0] and records the size of
    /// their threadgroups in counts[1]. The kernels above pass the data of
    /// their view as the first argument.
    /// </summary>
    const string Source = """
        #include <metal_stdlib>
        using namespace metal;

        kernel void SmallGroupCountKernel(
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
    /// Loads the small-group kernel and makes the generated launcher of the
    /// given kernel dispatch it.
    /// </summary>
    static Kernel LoadSmallGroupKernel(
        MetalAccelerator accelerator,
        string kernelName) =>
        accelerator.LoadCompiledKernel(new SmallGroupCompiledKernel(
            GetKernelId(kernelName),
            accelerator.Device.GPUFamily,
            Source));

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

        var implicitKernel = LoadSmallGroupKernel(accelerator, "ImplicitCountKernel");
        LoadSmallGroupKernel(accelerator, "GroupedCountKernel");
        Console.WriteLine(
            $"max {implicitKernel.MaxNumThreadsPerGroup} " +
            $"auto {implicitKernel.AutoGroupSize}");

        counts.MemSetToZero();
        stream.Launch((Index1D)5000, index => Kernels.ImplicitCountKernel(index, view));
        stream.Synchronize();
        Print("implicit 5000", counts);

        counts.MemSetToZero();
        stream.Launch(
            new KernelConfig(8, 128),
            index => Kernels.GroupedCountKernel(view));
        stream.Synchronize();
        Print("explicit 128", counts);

        counts.MemSetToZero();
        bool rejected = false;
        try
        {
            stream.Launch(
                new KernelConfig(8, 256),
                index => Kernels.GroupedCountKernel(view));
            stream.Synchronize();
        }
        catch (InvalidOperationException exception)
        {
            rejected = true;
            Console.WriteLine(exception.Message);
        }
        Console.WriteLine($"explicit 256 rejected {rejected}");
        Print("explicit 256", counts);
    }
}

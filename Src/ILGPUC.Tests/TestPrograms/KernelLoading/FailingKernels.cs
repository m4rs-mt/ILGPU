// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FailingKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: FailingKernels
// Registers a kernel that the accelerator cannot load next to a kernel that ILGPUC
// compiled: on CPU a kernel whose load check reports a missing capability, on
// Metal a kernel that the Metal compiler rejects. An eagerly loading accelerator
// is created anyway, keeps the reason of the kernel it could not load and runs
// the other kernel. LoadKernels().EnsureAllLoaded() reports the kernel that is
// not loaded.
// Expected output: the status of both kernels, the result of the launch, the
// report and the exception of EnsureAllLoaded.

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Runtime.Metal;

static class Kernels
{
    public static void ScaleKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int factor) =>
        data[index] = index * factor;
}

/// <summary>
/// A CPU kernel whose load check reports that the device lacks a capability.
/// </summary>
sealed class IncompatibleCPUKernel() :
    CPUCompiledKernel(
        Guid.NewGuid(),
        "KernelEntryPoint",
        CompiledKernelType.Auto,
        CompiledKernelSharedMemoryMode.Static,
        8,
        "IncompatibleCPUKernel"),
    ICompiledKernelKind
{
    public static AcceleratorType GeneralAcceleratorType => AcceleratorType.CPU;

    public override string DisplayName => "BrokenKernel";

    public override int? MaxNumThreadsPerGroup =>
        throw new CapabilityNotSupportedException(
            "the device lacks a feature of the kernel");
}

/// <summary>
/// A Metal kernel that the Metal compiler rejects.
/// </summary>
sealed class BrokenMetalKernel() :
    MetalCompiledKernel(
        Guid.NewGuid(),
        "BrokenKernel",
        CompiledKernelType.Auto,
        CompiledKernelSharedMemoryMode.Static,
        MetalTargetOS.macOS,
        MetalGPUFamily.Apple7,
        "kernel void BrokenKernel() { undeclared_value = 1; }");

static class Program
{
    static void PrintStatus(Accelerator accelerator, string kernelName)
    {
        var status = accelerator.GetKernelStatus(kernelName)!;
        var reason = status.Reason?.Split(':')[0];
        Console.WriteLine($"{status.KernelName} {status.State} {reason}".TrimEnd());
    }

    static void Main()
    {
        using var context = Context.Create(
            b => b.Default().KernelLoading(KernelLoadingMode.Eager));
        var device = context.GetPreferredDevice(preferCPU: false);

        // Registered after the device was chosen for the kernels of ILGPUC
        Context.RegisterKernels<IncompatibleCPUKernel>([new IncompatibleCPUKernel()]);
        Context.RegisterKernels<BrokenMetalKernel>([new BrokenMetalKernel()]);
        using var accelerator = device.CreateAccelerator(context);
        Console.WriteLine("created");
        PrintStatus(accelerator, "BrokenKernel");
        PrintStatus(accelerator, "Kernels.ScaleKernel");

        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<int>(4);
        var view = buffer.View;
        stream.Launch((Index1D)4, index => Kernels.ScaleKernel(index, view, 3));
        stream.Synchronize();
        Console.WriteLine($"scale {string.Join(" ", buffer.GetAsArray1D())}");

        var report = accelerator.LoadKernels();
        Console.WriteLine(
            $"report {report.Kernels.Length} " +
            $"not loaded {report.NotLoadedKernels.Length}");
        try
        {
            report.EnsureAllLoaded();
            Console.WriteLine("all loaded");
        }
        catch (KernelLoadException exception)
        {
            Console.WriteLine(
                $"ensure {exception.Statuses.Length} {exception.Status!.KernelName} " +
                $"{exception.InnerException?.GetType().Name}");
            var target = $"{accelerator.AcceleratorType} ({accelerator.Name})";
            Console.WriteLine(
                "message " + exception.Message.StartsWith(
                    $"1 of 2 kernels are not loaded on {target}: 'BrokenKernel' " +
                    $"({exception.Status.State}): ",
                    StringComparison.Ordinal));
        }
    }
}

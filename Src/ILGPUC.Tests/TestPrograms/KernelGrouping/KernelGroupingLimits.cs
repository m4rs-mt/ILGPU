// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelGroupingLimits.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: KernelGroupingLimits (Metal, with AlgorithmKernelLimits.cs)
// The kernel is loaded again with a compiled limit of 128 and then 96 threads per
// group, below the limit of the device. Group-size requests are fitted to the loaded
// kernel inside the launch: a preferred size above the limit launches with the limit,
// and requests that no size up to the limit satisfies throw before the kernel runs.
// Expected output: see KernelGroupingExecutionTests.

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;

static class Kernels
{
    public static void RecordKernel(ArrayView1D<int, Stride1D.Dense> data)
    {
        if (Grid.GlobalThreadIndex == 0)
            data[0] = Group.Dimension;
        Atomic.Add(ref data[1], 1);
    }
}

static class Program
{
    static void Run(AcceleratorStream stream, string label, GroupSizeRequest request)
    {
        using var data = stream.Allocate1D<int>(2);
        data.View.CopyFromCPU(stream, new int[2]);
        try
        {
            var config = KernelConfig.ForGroups(2).WithGroupSizeRequest(request);
            stream.Launch(config, _ => Kernels.RecordKernel(data.View));
            stream.Synchronize();
            var values = data.GetAsArray1D();
            Console.WriteLine($"{label} group {values[0]} threads {values[1]}");
        }
        catch (InvalidOperationException exception)
        {
            Console.WriteLine(exception.Message);
            Console.WriteLine(
                $"{label} rejected True launched {data.GetAsArray1D()[1] != 0}");
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = (MetalAccelerator)context
            .GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        foreach (int limit in new[] { 128, 96 })
        {
            var kernel = AlgorithmKernelLimits.Limit(
                accelerator,
                limit,
                "RecordKernel")[0];
            Console.WriteLine(
                $"max {kernel.MaxNumThreadsPerGroup} auto {kernel.AutoGroupSize}");
            Run(stream, "preferred 1024", new GroupSizeRequest(1024));
            Run(stream, "powerOfTwo", GroupSizeRequest.PowerOfTwo());
            Run(
                stream,
                "powerOfTwo minimum 65",
                GroupSizeRequest.PowerOfTwo(minimum: 65));
            Run(
                stream,
                "powerOfTwo minimum 256",
                GroupSizeRequest.PowerOfTwo(minimum: 256));
            Run(stream, "exactly 1024", GroupSizeRequest.Exactly(1024));
        }
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelGroupingThirtyTwoBit.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: KernelGroupingThirtyTwoBit (compiled with 32-bit launch indices)
// Kernels with 32-bit launch indices reject launches beyond the threads of a single
// launch. Configurations whose group size the launch chooses are checked with their
// resolved size: ForGroups(3) of groups of 8 threads has 24 threads, more than the
// 16 threads of a launch, and is rejected before the kernel runs.
// Expected output: grouped 16, grouped rejected True launched False

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void CountKernel(ArrayView1D<int, Stride1D.Dense> data) =>
        Atomic.Add(ref data[0], 1);
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        stream.MaxThreadsPerLaunch = 16;

        using var data = stream.Allocate1D<int>(1);
        data.View.CopyFromCPU(stream, new int[1]);
        var fits = KernelConfig.ForGroups(2)
            .WithGroupSizeRequest(GroupSizeRequest.Exactly(8));
        stream.Launch(fits, _ => Kernels.CountKernel(data.View));
        stream.Synchronize();
        Console.WriteLine($"grouped {data.GetAsArray1D()[0]}");

        data.View.CopyFromCPU(stream, new int[1]);
        bool rejected = false;
        try
        {
            var tooMany = KernelConfig.ForGroups(3)
                .WithGroupSizeRequest(GroupSizeRequest.Exactly(8));
            stream.Launch(tooMany, _ => Kernels.CountKernel(data.View));
            stream.Synchronize();
        }
        catch (ArgumentOutOfRangeException)
        {
            rejected = true;
        }
        Console.WriteLine(
            $"grouped rejected {rejected} launched {data.GetAsArray1D()[0] != 0}");
    }
}

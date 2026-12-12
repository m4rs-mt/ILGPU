// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelGrouping.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: KernelGrouping
// Launches a kernel that records Group.Dimension, Grid.Dimension and its number of
// threads with configurations whose group size the launch chooses: ForGroups runs
// exactly the given number of groups of the launched size, and group-size requests
// give the documented sizes. An unsatisfiable minimum throws before the kernel runs.
// Expected output: see KernelGroupingExecutionTests.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void RecordKernel(ArrayView1D<int, Stride1D.Dense> data)
    {
        if (Grid.GlobalThreadIndex == 0)
        {
            data[0] = Group.Dimension;
            data[1] = (int)Grid.Dimension;
        }
        Atomic.Add(ref data[2], 1);
    }
}

static class Program
{
    static (int Group, int Grid, int Threads) Run(
        AcceleratorStream stream,
        KernelConfig config)
    {
        using var data = stream.Allocate1D<int>(3);
        data.View.CopyFromCPU(stream, new int[3]);
        stream.Launch(config, _ => Kernels.RecordKernel(data.View));
        stream.Synchronize();
        var values = data.GetAsArray1D();
        return (values[0], values[1], values[2]);
    }

    static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var groups = Run(stream, KernelConfig.ForGroups(5));
        Console.WriteLine(
            $"forGroups grid {groups.Grid} " +
            $"complete {groups.Threads == 5 * groups.Group}");

        var exactly = Run(
            stream,
            KernelConfig.ForThreads(100)
                .WithGroupSizeRequest(GroupSizeRequest.Exactly(4)));
        Console.WriteLine(
            $"exactly group {exactly.Group} grid {exactly.Grid} " +
            $"threads {exactly.Threads}");

        var power = Run(
            stream,
            KernelConfig.ForGroups(3)
                .WithGroupSizeRequest(GroupSizeRequest.PowerOfTwo()));
        Console.WriteLine(
            $"powerOfTwo {IsPowerOfTwo(power.Group)} grid {power.Grid} " +
            $"complete {power.Threads == 3 * power.Group}");

        var warp = Run(
            stream,
            KernelConfig.ForGroups(2)
                .WithGroupSizeRequest(GroupSizeRequest.WarpMultiple()));
        Console.WriteLine(
            $"warpMultiple {warp.Group % accelerator.WarpSize == 0} grid {warp.Grid}");

        var preferred = Run(
            stream,
            KernelConfig.ForGroups(2).WithGroupSizeRequest(new GroupSizeRequest(3)));
        Console.WriteLine(
            $"preferred group {preferred.Group} threads {preferred.Threads}");

        var minimum = Run(
            stream,
            KernelConfig.ForGroups(2).WithGroupSizeRequest(new GroupSizeRequest(0, 4)));
        Console.WriteLine($"minimum {minimum.Group >= 4}");

        int tooLarge = accelerator.MaxNumThreadsPerGroup + 1;
        using var data = stream.Allocate1D<int>(3);
        data.View.CopyFromCPU(stream, new int[3]);
        bool rejected = false;
        try
        {
            var config = KernelConfig.ForGroups(1)
                .WithGroupSizeRequest(new GroupSizeRequest(0, tooLarge));
            stream.Launch(config, _ => Kernels.RecordKernel(data.View));
            stream.Synchronize();
        }
        catch (InvalidOperationException exception)
        {
            rejected = exception.Message.Contains(
                $"cannot be launched with its group-size request: it needs at least " +
                $"{tooLarge} threads per group, but the kernel allows at most ",
                StringComparison.Ordinal);
        }
        Console.WriteLine(
            $"rejected {rejected} launched {data.GetAsArray1D()[2] != 0}");
    }
}

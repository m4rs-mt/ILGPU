// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupedGroupSizeOverflow.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupedGroupSizeOverflow
// KernelConfig constructors taking 2D or 3D groups reject every group whose size
// (the product of its components) exceeds int.MaxValue with an
// ArgumentOutOfRangeException for groupDim, instead of wrapping it to group size
// 0 (automatic grouping) or to a negative group size, or stopping the process
// with the range assertion of the int size of the group. Groups up to
// int.MaxValue are stored as given and rejected at launch if they exceed the
// accelerator's maximum group size, as before.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // info: [0] threads run, [1] group dimension
    public static void OverflowKernelIndexKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> info,
        int n)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        Atomic.Add(ref info[0], 1);
        if (g == 0)
            info[1] = Group.Dimension;
        if (g < n)
            Atomic.Add(ref data[g], 1);
    }
}

static class Program
{
    const int N = 1001;

    // Launches the configuration and prints whether it ran all threads in
    // groups of the expected size (any size up to the maximum for group size
    // 0), or how the launch was rejected
    static void Launch(AcceleratorStream stream, string label, in KernelConfig config)
    {
        using var data = stream.Allocate1D(new int[N]);
        using var info = stream.Allocate1D(new int[2]);
        try
        {
            stream.Launch(in config, index =>
                Kernels.OverflowKernelIndexKernel(index, data.View, info.View, N));
            stream.Synchronize();
        }
        catch (Exception e) when (
            e is ArgumentException || e is InvalidOperationException)
        {
            Console.WriteLine(
                $"{label} launch rejected {e.GetType().Name} " +
                $"threads {info.GetAsArray1D()[0]}");
            return;
        }
        int written = 0;
        foreach (int value in data.GetAsArray1D())
        {
            if (value == 1)
                ++written;
        }
        int[] infoData = info.GetAsArray1D();
        int groupSize = config.GroupSize;
        int maxGroupSize = stream.Accelerator!.MaxNumThreadsPerGroup;
        bool groupOk = groupSize == 0
            ? infoData[1] >= 1 && infoData[1] <= maxGroupSize
            : infoData[1] == groupSize;
        string group = groupOk ? "ok" : $"{infoData[1]}";
        Console.WriteLine($"{label} written {written}/{N} group {group}");
    }

    // Launches the configuration that create returns, or prints how creating it
    // was rejected; the label ends with the group dimension, e.g. "2D (4, 2)"
    static void RunCreated(
        AcceleratorStream stream,
        string label,
        Func<KernelConfig> create)
    {
        KernelConfig config;
        try
        {
            config = create();
        }
        catch (ArgumentOutOfRangeException e)
        {
            string dim = label.Substring(label.IndexOf('(', StringComparison.Ordinal));
            bool namesDim = e.Message.Contains(dim, StringComparison.Ordinal) &&
                dim.Equals(e.ActualValue?.ToString(), StringComparison.Ordinal);
            bool namesMax = e.Message.Contains("2147483647", StringComparison.Ordinal);
            Console.WriteLine(
                $"{label} rejected {e.GetType().Name} param {e.ParamName} " +
                $"names dim {namesDim} names max {namesMax}");
            return;
        }
        Launch(stream, label, config);
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // 65536 * 65536 wraps to 0 and 2048 * 2048 * 1024 to 0 in int arithmetic
        RunCreated(stream, "2D (65536, 65536)", () =>
            new KernelConfig(new Index2D(N, 1), new Index2D(65536, 65536)));
        RunCreated(stream, "3D (2048, 2048, 1024)", () =>
            new KernelConfig(new Index3D(N, 1, 1), new Index3D(2048, 2048, 1024)));
        RunCreated(stream, "tuple 3D (65536, 65536, 1)", () =>
            (new Index3D(N, 1, 1), new Index2D(65536, 65536)));
        // 46341 * 46341 wraps to a negative group size
        RunCreated(stream, "2D (46341, 46341)", () =>
            new KernelConfig(new Index2D(N, 1), new Index2D(46341, 46341)));
        RunCreated(stream, "long 3D (1291, 1291, 1291)", () =>
            new KernelConfig(new LongIndex3D(N, 1, 1), new Index3D(1291, 1291, 1291)));

        // Group sizes up to int.MaxValue are stored as given: groups above the
        // maximum group size are rejected at launch, valid groups run
        RunCreated(stream, "2D (46340, 46340)", () =>
            new KernelConfig(new Index2D(1, 1), new Index2D(46340, 46340)));
        RunCreated(stream, "2D (4, 2)", () =>
            new KernelConfig(new Index2D((N + 7) / 8, 1), new Index2D(4, 2)));
        RunCreated(stream, "3D (65536, 65536, 0)", () =>
            new KernelConfig(new Index3D(N, 1, 1), new Index3D(65536, 65536, 0)));
    }
}

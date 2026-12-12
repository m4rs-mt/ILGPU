// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupedAutoGroupSize.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupedAutoGroupSize
// A grouped launch whose KernelConfig has group size 0 lets the accelerator
// choose the group size: the grid size is then the number of threads, rounded
// up to whole groups. Every requested thread must run exactly once, the launch
// must consist of whole groups of at most the maximum group size, and the grid
// must hold exactly the groups needed for the requested threads. The group size
// is chosen per kernel, so all launches of a kernel use the same one, whatever
// their number of threads; a launch that only runs the requested threads in one
// partial group shows up as a different group size. Covers kernels
// taking a KernelIndex, kernels taking no index and kernels that synchronize
// their group, with configurations built from 1D, 2D, 3D and long grids and
// thread counts that are not multiples of any group size.

using System;
using System.Collections.Generic;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // info: [0] threads run, [1] grid dimension, [2] group dimension,
    // [3] index disagreements
    public static void AutoKernelIndexKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> info,
        int n)
    {
        int g = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        Atomic.Add(ref info[0], 1);
        if (g != (int)Grid.GlobalThreadIndex)
            Atomic.Add(ref info[3], 1);
        if (g == 0)
        {
            info[1] = (int)Grid.Dimension;
            info[2] = Group.Dimension;
        }
        if (g < n)
            Atomic.Add(ref data[g], 1);
    }

    public static void AutoNoIndexKernel(
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> info,
        int n)
    {
        int g = (int)Grid.GlobalThreadIndex;
        Atomic.Add(ref info[0], 1);
        if (g != (int)Grid.Index * Group.Dimension + Group.Index)
            Atomic.Add(ref info[3], 1);
        if (g == 0)
        {
            info[1] = (int)Grid.Dimension;
            info[2] = Group.Dimension;
        }
        if (g < n)
            Atomic.Add(ref data[g], 1);
    }

    // Every thread counts itself in a shared counter of its group between two
    // barriers; the first thread of each group reports a group that is not
    // complete.
    public static void AutoBarrierKernel(
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> info,
        int n)
    {
        int g = (int)Grid.GlobalThreadIndex;
        ref int counter = ref Group.GetSharedMemory<int>();
        if (Group.Index == 0)
            counter = 0;
        Group.Barrier();
        Atomic.Add(ref info[0], 1);
        Atomic.Add(ref counter, 1);
        Group.Barrier();
        if (Group.Index == 0 && counter != Group.Dimension)
            Atomic.Add(ref info[3], 1);
        if (g == 0)
        {
            info[1] = (int)Grid.Dimension;
            info[2] = Group.Dimension;
        }
        if (g < n)
            Atomic.Add(ref data[g], 1);
    }
}

static class Program
{
    // The group size of the first launch of each kernel
    static readonly Dictionary<string, int> s_groupSizes = [];

    static void Report(
        AcceleratorStream stream,
        string kernel,
        string label,
        int[] data,
        int[] info,
        int n)
    {
        int written = 0;
        for (int i = 0; i < n; ++i)
        {
            if (data[i] == 1)
                ++written;
        }
        int threads = info[0];
        int gridDim = info[1];
        int groupDim = info[2];
        if (!s_groupSizes.TryGetValue(kernel, out int kernelGroupDim))
            s_groupSizes.Add(kernel, kernelGroupDim = groupDim);
        bool groupsOk =
            groupDim == kernelGroupDim &&
            groupDim >= 1 &&
            groupDim <= stream.Accelerator!.MaxNumThreadsPerGroup &&
            gridDim == (n + groupDim - 1) / groupDim &&
            threads == gridDim * groupDim &&
            info[3] == 0;
        string groups = groupsOk
            ? "ok"
            : $"grid {gridDim} group {groupDim} (first {kernelGroupDim}) " +
                $"threads {threads} wrong {info[3]}";
        Console.WriteLine($"{label} written {written}/{n} groups {groups}");
    }

    static void RunKernelIndex(
        AcceleratorStream stream,
        string label,
        in KernelConfig config,
        int n)
    {
        using var data = stream.Allocate1D(new int[n]);
        using var info = stream.Allocate1D(new int[4]);
        stream.Launch(in config, index =>
            Kernels.AutoKernelIndexKernel(index, data.View, info.View, n));
        stream.Synchronize();
        Report(stream, "kernelIndex", label, data.GetAsArray1D(), info.GetAsArray1D(), n);
    }

    static void RunNoIndex(
        AcceleratorStream stream,
        string label,
        in KernelConfig config,
        int n)
    {
        using var data = stream.Allocate1D(new int[n]);
        using var info = stream.Allocate1D(new int[4]);
        stream.Launch(in config, _ =>
            Kernels.AutoNoIndexKernel(data.View, info.View, n));
        stream.Synchronize();
        Report(stream, "noIndex", label, data.GetAsArray1D(), info.GetAsArray1D(), n);
    }

    static void RunBarrier(
        AcceleratorStream stream,
        string label,
        in KernelConfig config,
        int n)
    {
        using var data = stream.Allocate1D(new int[n]);
        using var info = stream.Allocate1D(new int[4]);
        stream.Launch(in config, _ =>
            Kernels.AutoBarrierKernel(data.View, info.View, n));
        stream.Synchronize();
        Report(stream, "barrier", label, data.GetAsArray1D(), info.GetAsArray1D(), n);
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // 1D: a thread count that every group size divides, and one that
        // no group size larger than one divides
        RunKernelIndex(stream, "kernelIndex 1D", new KernelConfig(64, 0), 64);
        RunKernelIndex(stream, "kernelIndex 1D odd", new KernelConfig(1001, 0), 1001);
        RunNoIndex(stream, "noIndex 1D", new KernelConfig(64, 0), 64);
        RunNoIndex(stream, "noIndex 1D odd", new KernelConfig(1001, 0), 1001);
        RunBarrier(stream, "barrier 1D odd", new KernelConfig(1001, 0), 1001);

        // 2D, 3D and long grids are flattened to their number of threads
        var config2D = new KernelConfig(new Index2D(9, 13), new Index2D(0, 0));
        RunKernelIndex(stream, "kernelIndex 2D", config2D, 9 * 13);
        RunNoIndex(stream, "noIndex 2D", config2D, 9 * 13);
        var config3D = new KernelConfig(new Index3D(5, 6, 7), new Index3D(0, 0, 0));
        RunKernelIndex(stream, "kernelIndex 3D", config3D, 5 * 6 * 7);
        RunBarrier(stream, "barrier 3D", config3D, 5 * 6 * 7);
        var configLong = new KernelConfig(new LongIndex1D(333), new Index1D(0));
        RunNoIndex(stream, "noIndex long", configLong, 333);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupedNegativeGroupSize.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupedNegativeGroupSize
// A grouped launch whose KernelConfig has a negative group size is invalid: the launch
// throws an ArgumentOutOfRangeException that names the group size, whose parameter is
// kernelConfig and whose actual value is the group size, the same on the CPU and on
// every other accelerator, and runs no thread. A negative grid size, which the 1D
// constructors of the configuration accept, is rejected in the same way with the grid
// size as its actual value. Group size 0 lets the accelerator choose the group size, and
// positive group sizes up to the maximum run as given; one more than the maximum is
// rejected as before. Covers kernels taking a KernelIndex and kernels taking no index,
// configurations built from 1D, 2D, 3D and long grids, and implicitly grouped launches,
// which take no group size. KernelConfig constructors taking 2D or 3D groups reject
// every group with a negative component with an ArgumentOutOfRangeException for
// groupDim, also when the product of the components is positive; a group with a
// component of 0 has size 0 and lets the accelerator choose the group size.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // info: [0] threads run, [1] group dimension
    public static void NegativeKernelIndexKernel(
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

    public static void NegativeNoIndexKernel(
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> info,
        int n)
    {
        int g = (int)Grid.GlobalThreadIndex;
        Atomic.Add(ref info[0], 1);
        if (g == 0)
            info[1] = Group.Dimension;
        if (g < n)
            Atomic.Add(ref data[g], 1);
    }

    public static void NegativeImplicitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        Atomic.Add(ref data[index], 1);
    }
}

static class Program
{
    const int N = 1001;

    // Prints whether the launch ran all threads in groups of the expected size
    // (any size up to the maximum for group size 0), or how it was rejected
    static void Report(
        AcceleratorStream stream,
        string label,
        int groupSize,
        Exception? error,
        int[] data,
        int[] info)
    {
        int written = 0;
        for (int i = 0; i < N; ++i)
        {
            if (data[i] == 1)
                ++written;
        }
        if (error is not null)
        {
            bool namesSize = error.Message.Contains(
                groupSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
            string detail = error is ArgumentOutOfRangeException range
                ? $" param {range.ParamName} " +
                    $"actual {Equals(range.ActualValue, groupSize)}"
                : string.Empty;
            Console.WriteLine(
                $"{label} rejected {error.GetType().Name} " +
                $"names size {namesSize}{detail} threads {info[0]}");
            return;
        }
        int groupDim = info[1];
        int maxGroupSize = stream.Accelerator!.MaxNumThreadsPerGroup;
        bool groupOk = groupSize == 0
            ? groupDim >= 1 && groupDim <= maxGroupSize
            : groupDim == groupSize;
        string group = groupOk ? "ok" : $"{groupDim}";
        Console.WriteLine($"{label} written {written}/{N} group {group}");
    }

    static void RunKernelIndex(
        AcceleratorStream stream,
        string label,
        in KernelConfig config)
    {
        using var data = stream.Allocate1D(new int[N]);
        using var info = stream.Allocate1D(new int[2]);
        Exception? error = null;
        try
        {
            stream.Launch(in config, index =>
                Kernels.NegativeKernelIndexKernel(index, data.View, info.View, N));
            stream.Synchronize();
        }
        catch (Exception e) when (
            e is ArgumentException || e is InvalidOperationException)
        {
            error = e;
        }
        Report(
            stream, label, config.GroupSize, error,
            data.GetAsArray1D(), info.GetAsArray1D());
    }

    static void RunNoIndex(
        AcceleratorStream stream,
        string label,
        in KernelConfig config)
    {
        using var data = stream.Allocate1D(new int[N]);
        using var info = stream.Allocate1D(new int[2]);
        Exception? error = null;
        try
        {
            stream.Launch(in config, _ =>
                Kernels.NegativeNoIndexKernel(data.View, info.View, N));
            stream.Synchronize();
        }
        catch (Exception e) when (
            e is ArgumentException || e is InvalidOperationException)
        {
            error = e;
        }
        Report(
            stream, label, config.GroupSize, error,
            data.GetAsArray1D(), info.GetAsArray1D());
    }

    // Launches a configuration with the given grid size and group size, which
    // the 1D constructors accept, and prints how the launch was rejected
    static void RunGrid(
        AcceleratorStream stream,
        string label,
        long gridSize,
        int groupSize)
    {
        using var data = stream.Allocate1D(new int[N]);
        using var info = stream.Allocate1D(new int[2]);
        var config = new KernelConfig(new LongIndex1D(gridSize), new Index1D(groupSize));
        try
        {
            stream.Launch(in config, index =>
                Kernels.NegativeKernelIndexKernel(index, data.View, info.View, N));
            stream.Synchronize();
            Console.WriteLine($"{label} accepted");
        }
        catch (ArgumentOutOfRangeException e)
        {
            bool namesGrid = e.Message.Contains(
                gridSize.ToString(System.Globalization.CultureInfo.InvariantCulture),
                StringComparison.Ordinal);
            Console.WriteLine(
                $"{label} rejected {e.GetType().Name} names grid {namesGrid} " +
                $"param {e.ParamName} actual {Equals(e.ActualValue, gridSize)} " +
                $"threads {info.GetAsArray1D()[0]}");
        }
    }

    // Launches the configuration that create returns, or prints how creating it
    // was rejected; the label ends with the group dimension, e.g. "2D (-1, 4)"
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
            Console.WriteLine(
                $"{label} rejected {e.GetType().Name} param {e.ParamName} " +
                $"names dim {namesDim}");
            return;
        }
        RunKernelIndex(stream, label, config);
    }

    // A configuration of whole groups for the N threads, or N threads in the
    // grid size for group sizes below one
    static KernelConfig Config(int groupSize) =>
        groupSize > 0
            ? new KernelConfig((N + groupSize - 1) / groupSize, groupSize)
            : new KernelConfig(N, groupSize);

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int max = accelerator.MaxNumThreadsPerGroup;

        // 1D group sizes around the valid range
        (string Name, int Size)[] sizes =
        [
            ("min", int.MinValue),
            ("-1", -1),
            ("0", 0),
            ("1", 1),
            ("max", max),
            ("max+1", max + 1),
        ];
        foreach (var (name, size) in sizes)
            RunKernelIndex(stream, $"kernelIndex {name}", Config(size));
        foreach (var (name, size) in sizes)
            RunNoIndex(stream, $"noIndex {name}", Config(size));

        // 2D and 3D groups with a negative component are rejected when the
        // configuration is created, whatever the product of the components
        RunCreated(stream, "2D (-1, 4)", () =>
            new KernelConfig(new Index2D(N, 1), new Index2D(-1, 4)));
        RunCreated(stream, "2D (-1, -1)", () =>
            new KernelConfig(new Index2D(N, 1), new Index2D(-1, -1)));
        RunCreated(stream, "3D (1, -1, 1)", () =>
            new KernelConfig(new Index3D(N, 1, 1), new Index3D(1, -1, 1)));
        RunCreated(stream, "3D (-1, -1, 1)", () =>
            new KernelConfig(new Index3D(N, 1, 1), new Index3D(-1, -1, 1)));
        RunCreated(stream, "3D (-1, 2, -1)", () =>
            new KernelConfig(new Index3D(N, 1, 1), new Index3D(-1, 2, -1)));
        RunCreated(stream, "long 2D (-1, -1)", () =>
            new KernelConfig(new LongIndex2D(N, 1), new Index2D(-1, -1)));
        RunCreated(stream, "long 3D (1, -1, -1)", () =>
            new KernelConfig(new LongIndex3D(N, 1, 1), new Index3D(1, -1, -1)));
        RunCreated(stream, "tuple 2D (-1, -1)", () =>
            (new Index2D(N, 1), new Index2D(-1, -1)));

        // Groups with a component of 0 have size 0 and are automatic; positive
        // groups run as their size
        RunCreated(stream, "2D (0, 4)", () =>
            new KernelConfig(new Index2D(N, 1), new Index2D(0, 4)));
        RunCreated(stream, "tuple 3D (0, 1, 1)", () =>
            (new Index3D(N, 1, 1), new Index1D(0)));
        RunCreated(stream, "2D (4, 2)", () =>
            new KernelConfig(new Index2D((N + 7) / 8, 1), new Index2D(4, 2)));

        // Negative grid sizes are rejected too, with a group size of 4 and with
        // the automatic group size
        RunGrid(stream, "grid -1", -1, 4);
        RunGrid(stream, "grid -1 auto", -1, 0);
        RunGrid(stream, "grid min", long.MinValue, 4);

        RunNoIndex(
            stream, "noIndex long -1",
            new KernelConfig(new LongIndex1D(N), new Index1D(-1)));

        // Implicitly grouped launches take no group size
        using var data = stream.Allocate1D(new int[N]);
        stream.Launch(
            (Index1D)N,
            index => Kernels.NegativeImplicitKernel(index, data.View));
        stream.Synchronize();
        int written = 0;
        foreach (int value in data.GetAsArray1D())
        {
            if (value == 1)
                ++written;
        }
        Console.WriteLine($"implicit written {written}/{N}");

        // The stream still runs launches after the rejected ones
        RunKernelIndex(stream, "kernelIndex after", Config(0));
    }
}

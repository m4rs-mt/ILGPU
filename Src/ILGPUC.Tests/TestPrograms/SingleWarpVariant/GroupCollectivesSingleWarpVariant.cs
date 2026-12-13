// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectivesSingleWarpVariant.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: GroupCollectivesSingleWarpVariant
// Explicitly grouped kernels with group all-reductions, reductions, scans,
// predicate barriers, radix sorts and broadcasts, each called in a loop, in
// groups of 1 to 32 threads, which run the single-warp variants of the kernels
// on Metal, and of 33 to 1024 threads, which run the kernels themselves. The accelerator
// loads a variant only at the first launch that runs it, and an eagerly loading
// accelerator loads the variants when it is created. The CPU has no variants.
// Expected output: the status of a variant after launches with groups of 64
// and 32 threads, one "group N: ..." line per group size with the number of
// wrong results of every kernel, the number of variants in the report of
// LoadKernels, and the status of a variant of an eagerly loading accelerator.

using System;
using System.Linq;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Kernels
{
    public const int Iterations = 4;
    public const int Count = 10;

    static int Add(int first, int second) => first + second;

    public static void AllReduceAddKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.AllReduce(x, 0, Add) % 1000 + t * 7 + i;
        output[g * Count] = x;
    }

    public static void AllReduceMinKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.AllReduce(x, int.MaxValue, XMath.Min) + (t ^ i) % 9;
        output[g * Count + 1] = x;
    }

    public static void ReduceKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        int result = 0;
        for (int i = 0; i < Iterations; ++i)
            result += Group.Reduce(x * (i + 1) + i, 0, Add);
        output[g * Count + 2] = result;
    }

    public static void InclusiveScanKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.InclusiveScan(x, 0, Add) % 1000 + (t ^ i);
        output[g * Count + 3] = x;
    }

    public static void ExclusiveScanKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.ExclusiveScan(x, int.MinValue, XMath.Max) - (t ^ i) % 5;
        output[g * Count + 4] = x;
    }

    public static void PopCountKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.BarrierPopCount(((x + t) & 3) == 0) + t * 3 + i;
        output[g * Count + 5] = x;
    }

    public static void RadixSortIntKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int x = input[g] * 40503;
        for (int i = 0; i < Iterations; ++i)
            x = Group.RadixSort<int, AscendingInt32>(x) ^ (t * i);
        output[g * Count + 6] = x;
    }

    public static void RadixSortFloatKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        float x = input[g] * 0.25f;
        for (int i = 0; i < Iterations; ++i)
            x = Group.RadixSort<float, AscendingFloat>(x) - t * i;
        output[g * Count + 7] = (int)(x * 4.0f);
    }

    public static void BroadcastKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        int n = Group.Dimension;
        int x = input[g];
        for (int i = 0; i < Iterations; ++i)
            x = Group.Broadcast(x, (i * 7 + 3) % n) + t + i;
        output[g * Count + 8] = x;
    }

    public static void BroadcastTypesKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int t = index.GroupIndex;
        int g = (int)index.GridIndex * Group.Dimension + t;
        long x = input[g] * 1000003L;
        for (int i = 0; i < Iterations; ++i)
        {
            long last = Group.Broadcast(x, Group.Dimension - 1);
            // Bytes below 128: the code of larger ones is not checked here
            byte first = Group.Broadcast((byte)((x + t) & 0x7F), 0);
            x = last * 3 - t * 5 + i + first;
        }
        output[g * Count + 9] = (int)(x ^ (x >> 32));
    }
}

static class Program
{
    static readonly string[] Names =
        ["all", "min", "reduce", "inclusive", "exclusive", "popcount", "sort", "sortf",
            "broadcast", "broadcastl"];

    static void Expect(int[] x, int kernel)
    {
        int n = x.Length;
        switch (kernel)
        {
            case 2:
            {
                int result = 0;
                for (int i = 0; i < Kernels.Iterations; ++i)
                {
                    int sum = 0;
                    foreach (int v in x) sum += v * (i + 1) + i;
                    result += sum;
                }
                x[0] = result;
                return;
            }
            case 6:
            {
                for (int t = 0; t < n; ++t) x[t] *= 40503;
                for (int i = 0; i < Kernels.Iterations; ++i)
                {
                    Array.Sort(x);
                    for (int t = 0; t < n; ++t) x[t] ^= t * i;
                }
                return;
            }
            case 7:
            {
                var f = x.Select(v => v * 0.25f).ToArray();
                for (int i = 0; i < Kernels.Iterations; ++i)
                {
                    Array.Sort(f);
                    for (int t = 0; t < n; ++t) f[t] -= t * i;
                }
                for (int t = 0; t < n; ++t) x[t] = (int)(f[t] * 4.0f);
                return;
            }
            case 8:
            {
                for (int i = 0; i < Kernels.Iterations; ++i)
                {
                    int v = x[(i * 7 + 3) % n];
                    for (int t = 0; t < n; ++t) x[t] = v + t + i;
                }
                return;
            }
            case 9:
            {
                var l = x.Select(v => v * 1000003L).ToArray();
                for (int i = 0; i < Kernels.Iterations; ++i)
                {
                    long last = l[n - 1];
                    byte first = (byte)(l[0] & 0x7F);
                    for (int t = 0; t < n; ++t) l[t] = last * 3 - t * 5 + i + first;
                }
                for (int t = 0; t < n; ++t) x[t] = (int)(l[t] ^ (l[t] >> 32));
                return;
            }
        }
        for (int i = 0; i < Kernels.Iterations; ++i)
        {
            switch (kernel)
            {
                case 0:
                {
                    int sum = 0;
                    foreach (int v in x) sum += v;
                    for (int t = 0; t < n; ++t) x[t] = sum % 1000 + t * 7 + i;
                    break;
                }
                case 1:
                {
                    int min = x.Min();
                    for (int t = 0; t < n; ++t) x[t] = min + (t ^ i) % 9;
                    break;
                }
                case 3:
                {
                    int sum = 0;
                    for (int t = 0; t < n; ++t)
                    {
                        sum += x[t];
                        x[t] = sum % 1000 + (t ^ i);
                    }
                    break;
                }
                case 4:
                {
                    int max = int.MinValue;
                    for (int t = 0; t < n; ++t)
                    {
                        int v = x[t];
                        x[t] = max - (t ^ i) % 5;
                        max = Math.Max(max, v);
                    }
                    break;
                }
                default:
                {
                    int count = 0;
                    for (int t = 0; t < n; ++t) if (((x[t] + t) & 3) == 0) ++count;
                    for (int t = 0; t < n; ++t) x[t] = count + t * 3 + i;
                    break;
                }
            }
        }
    }

    static int[] Launch(AcceleratorStream stream, int groupDim, int[] inputData)
    {
        const int GridDim = 7;
        using var input = stream.Allocate1D(inputData);
        using var output = stream.Allocate1D<int>(inputData.Length * Kernels.Count);
        var config = new KernelConfig(GridDim, groupDim);
        stream.Launch(config, index => Kernels.AllReduceAddKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.AllReduceMinKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ReduceKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.InclusiveScanKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.ExclusiveScanKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.PopCountKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.RadixSortIntKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.RadixSortFloatKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.BroadcastKernel(index, input.View, output.View));
        stream.Launch(config, index => Kernels.BroadcastTypesKernel(index, input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static void Run(AcceleratorStream stream, int requestedGroupDim)
    {
        const int GridDim = 7;
        int groupDim = Math.Min(requestedGroupDim, stream.Accelerator!.MaxNumThreadsPerGroup);
        int total = GridDim * groupDim;
        var inputData = new int[total];
        for (int i = 0; i < total; ++i)
            inputData[i] = (i * 37 + i / 7) % 101 - 50;
        var r = Launch(stream, groupDim, inputData);

        var mismatches = new int[Kernels.Count];
        for (int grid = 0; grid < GridDim; ++grid)
        {
            int start = grid * groupDim;
            for (int kernel = 0; kernel < Kernels.Count; ++kernel)
            {
                var x = inputData.AsSpan(start, groupDim).ToArray();
                Expect(x, kernel);
                for (int t = 0; t < (kernel == 2 ? 1 : groupDim); ++t)
                {
                    if (r[(start + t) * Kernels.Count + kernel] != x[t])
                        ++mismatches[kernel];
                }
            }
        }
        Console.WriteLine(
            $"group {requestedGroupDim}: " +
            string.Join(" ", Names.Select((name, i) => $"{name} {mismatches[i]}")));
    }

    static string GetVariantStatus(Accelerator accelerator) =>
        accelerator.GetKernelStatus("AllReduceAddKernel (single warp)")?.State.ToString()
            ?? "none";

    static void Main()
    {
        using (var context = Context.Create(b => b.Default()))
        {
            using var accelerator = context.GetPreferredDevice(preferCPU: false)
                .CreateAccelerator(context);
            var stream = accelerator.DefaultStream;

            Run(stream, 64);
            Console.WriteLine($"after 64 {GetVariantStatus(accelerator)}");
            Run(stream, 32);
            Console.WriteLine($"after 32 {GetVariantStatus(accelerator)}");
            foreach (int groupDim in new[] { 1, 5, 16, 31, 33, 256, 1024 })
                Run(stream, groupDim);

            var report = accelerator.LoadKernels().EnsureAllLoaded();
            Console.WriteLine(
                $"report optional {report.Kernels.Count(kernel => kernel.IsOptional)} " +
                $"loaded {report.Kernels.Count(kernel => kernel.IsOptional && kernel.IsLoaded)}");
        }

        using (var context = Context.Create(
            b => b.Default().KernelLoading(KernelLoadingMode.Eager)))
        {
            using var accelerator = context.GetPreferredDevice(preferCPU: false)
                .CreateAccelerator(context);
            Console.WriteLine($"eager {GetVariantStatus(accelerator)}");
            Run(accelerator.DefaultStream, 32);
        }
    }
}

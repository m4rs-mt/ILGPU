// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpPredicateBarrier.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpPredicateBarrier
// Checks Warp.BarrierPopCount, BarrierAnd and BarrierOr against a host reference
// for five predicate patterns and three launch sizes: four full groups, one group
// with a partial last warp, and 20 threads. The group size G and the warp size W
// are Group.Dimension and Warp.Dimension of the first thread of a 4096-thread
// launch; the groups of a launch are consecutive runs of G threads and their warps
// consecutive runs of W threads, of which only the last may be smaller.
// Also checks that global-memory exchanges between the lanes of a warp around an
// unused Warp.BarrierPopCount give the expected values, and that all three work
// when a loop runs them repeatedly. A missing fence is a memory-ordering race that
// need not show up on every device, so the barrier scopes themselves are pinned by
// the backend source tests (PredicateBarrierSourceTests); the shared-memory
// exchange of the group forms is GroupPredicateBarrierExchange.
// Every line is a mismatch count, so the output is the same for every warp size
// and group size.
// Expected output: 0 0 0 0 0 0 0 0 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void WarpPredicateBarrierKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int uniform)
    {
        bool predicate = input[index] > 0;
        int offset = index.X * 6;
        output[offset] = Warp.BarrierPopCount(predicate);
        output[offset + 1] = Warp.BarrierAnd(predicate) ? 1 : 0;
        output[offset + 2] = Warp.BarrierOr(predicate) ? 1 : 0;
        output[offset + 3] = Warp.BarrierPopCount(uniform > 0);
        output[offset + 4] = Group.Dimension;
        output[offset + 5] = Warp.Dimension;
    }

    public static void WarpPredicateBarrierExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        // Warps hold an even number of consecutive threads, so the partner is
        // another lane of the same warp.
        int partner = Math.Min(index.X ^ 1, data.IntLength - 1);
        data[index] = index.X * 3 + 1;
        Warp.BarrierPopCount(false);
        output[index] = data[partner];
    }

    public static void WarpPredicateBarrierLoopKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        // Every call site runs once per iteration. The input is loaded in the
        // loop body, which keeps the predicates out of the loop header.
        int sum = 0;
        for (int k = 0; k < 4; ++k)
        {
            int value = input[index];
            sum += Warp.BarrierPopCount(value > k);
            sum += Warp.BarrierAnd(value >= k) ? 100 : 0;
            sum += Warp.BarrierOr(value == k) ? 10000 : 0;
        }
        output[index] = sum;
    }
}

static class Program
{
    static int Pattern(int pattern, int i, int n) => pattern switch
    {
        0 => (i * 37 + 11) % 5 < 2 ? 1 : 0,
        1 => 1,
        2 => i == n / 2 ? 0 : 1,
        3 => 0,
        _ => i == n / 2 ? 1 : 0,
    };

    // The result of the loop kernel for the threads start..end-1 of one warp.
    static int LoopReference(int[] input, int start, int end)
    {
        int sum = 0;
        for (int k = 0; k < 4; ++k)
        {
            bool all = true;
            bool any = false;
            for (int i = start; i < end; ++i)
            {
                sum += input[i] > k ? 1 : 0;
                all &= input[i] >= k;
                any |= input[i] == k;
            }
            sum += (all ? 100 : 0) + (any ? 10000 : 0);
        }
        return sum;
    }

    static int[] Run(Accelerator accelerator, int[] input)
    {
        var stream = accelerator.DefaultStream;
        using var inputBuffer = stream.Allocate1D(input);
        using var outputBuffer = stream.Allocate1D(new int[input.Length * 6]);
        stream.Launch((Index1D)input.Length, index =>
            Kernels.WarpPredicateBarrierKernel(
                index, inputBuffer.View, outputBuffer.View, 1));
        stream.Synchronize();
        return outputBuffer.GetAsArray1D();
    }

    // Calls visit(start, end) for every warp of a launch of n threads.
    static void ForEachWarp(int n, int groupSize, int warpSize, Action<int, int> visit)
    {
        for (int group = 0; group < n; group += groupSize)
        {
            int groupEnd = Math.Min(group + groupSize, n);
            for (int start = group; start < groupEnd; start += warpSize)
                visit(start, Math.Min(start + warpSize, groupEnd));
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var probe = Run(accelerator, new int[4096]);
        int groupSize = probe[4];
        int warpSize = probe[5];
        int[] sizes = [4 * groupSize, groupSize * 3 / 4 + 5, 20];

        foreach (int n in sizes)
        {
            int mismatches = 0;
            for (int pattern = 0; pattern < 5; ++pattern)
            {
                var input = new int[n];
                for (int i = 0; i < n; ++i)
                    input[i] = Pattern(pattern, i, n);
                var output = Run(accelerator, input);
                ForEachWarp(n, groupSize, warpSize, (start, end) =>
                {
                    int count = 0;
                    for (int i = start; i < end; ++i)
                        count += input[i];
                    int size = end - start;
                    for (int i = start; i < end; ++i)
                    {
                        if (output[i * 6] != count ||
                            output[i * 6 + 1] != (count == size ? 1 : 0) ||
                            output[i * 6 + 2] != (count > 0 ? 1 : 0) ||
                            output[i * 6 + 3] != size ||
                            output[i * 6 + 5] != warpSize)
                        {
                            ++mismatches;
                        }
                    }
                });
            }
            Console.WriteLine(mismatches);
        }

        foreach (int n in sizes)
        {
            using var data = stream.Allocate1D(new int[n]);
            using var output = stream.Allocate1D(new int[n]);
            stream.Launch((Index1D)n, index =>
                Kernels.WarpPredicateBarrierExchangeKernel(
                    index, data.View, output.View));
            stream.Synchronize();
            var result = output.GetAsArray1D();
            int mismatches = 0;
            for (int i = 0; i < n; ++i)
            {
                int partner = Math.Min(i ^ 1, n - 1);
                if (result[i] != partner * 3 + 1)
                    ++mismatches;
            }
            Console.WriteLine(mismatches);
        }

        foreach (int n in sizes)
        {
            var input = new int[n];
            for (int i = 0; i < n; ++i)
                input[i] = (i * 7 + 3) % 6;
            using var inputBuffer = stream.Allocate1D(input);
            using var output = stream.Allocate1D(new int[n]);
            stream.Launch((Index1D)n, index =>
                Kernels.WarpPredicateBarrierLoopKernel(
                    index, inputBuffer.View, output.View));
            stream.Synchronize();
            var result = output.GetAsArray1D();
            int mismatches = 0;
            ForEachWarp(n, groupSize, warpSize, (start, end) =>
            {
                int expected = LoopReference(input, start, end);
                for (int i = start; i < end; ++i)
                {
                    if (result[i] != expected)
                        ++mismatches;
                }
            });
            Console.WriteLine(mismatches);
        }
    }
}

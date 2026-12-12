// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupPredicateBarrier.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GroupPredicateBarrier
// Checks Group.BarrierPopCount, BarrierAnd and BarrierOr against a host reference
// for five predicate patterns and three launch sizes: four full groups, one group
// with a partial last warp, and 20 threads. The group size G is the
// Group.Dimension of the first thread of a 4096-thread launch; the groups of a
// launch are consecutive runs of G threads, of which only the last may be smaller.
// Also checks that a Group.BarrierOr whose result is only added to a stored value
// orders shared memory between the warps of a group, and that all three work when
// a loop runs them repeatedly.
// Every line is a mismatch count, so the output is the same for every warp size
// and group size.
// Expected output: 0 0 0 0 0 0 0 0 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void GroupPredicateBarrierKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output,
        int uniform)
    {
        bool predicate = input[index] > 0;
        int offset = index.X * 6;
        output[offset] = Group.BarrierPopCount(predicate);
        output[offset + 1] = Group.BarrierAnd(predicate) ? 1 : 0;
        output[offset + 2] = Group.BarrierOr(predicate) ? 1 : 0;
        output[offset + 3] = Group.BarrierPopCount(uniform > 0);
        output[offset + 4] = Group.Dimension;
        output[offset + 5] = Warp.Dimension;
    }

    public static void GroupPredicateBarrierExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output,
        int groupSize)
    {
        // The partner is in another warp of the same group if the group has more
        // than one warp. Predicate barriers order shared memory on every backend,
        // as Group.Barrier does. The result of the barrier is used, so that the
        // barrier is the group all-reduce of the predicate over the warps of the
        // group, including a last warp with fewer lanes than the group has warps;
        // the predicate is false, so that it adds nothing to the stored value.
        var values = Group.GetSharedMemoryPerThread<int>();
        int start = index.X / groupSize * groupSize;
        int size = Math.Min(groupSize, output.IntLength - start);
        int local = index.X - start;
        values[local] = index.X * 3 + 1;
        bool any = Group.BarrierOr(false);
        output[index] = values[(local + Warp.Dimension) % size] + (any ? 1 : 0);
    }

    public static void GroupPredicateBarrierLoopKernel(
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
            sum += Group.BarrierPopCount(value > k);
            sum += Group.BarrierAnd(value >= k) ? 100 : 0;
            sum += Group.BarrierOr(value == k) ? 10000 : 0;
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

    // The result of the loop kernel for the threads start..end-1 of one group.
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
            Kernels.GroupPredicateBarrierKernel(
                index, inputBuffer.View, outputBuffer.View, 1));
        stream.Synchronize();
        return outputBuffer.GetAsArray1D();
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
                for (int start = 0; start < n; start += groupSize)
                {
                    int end = Math.Min(start + groupSize, n);
                    int count = 0;
                    for (int i = start; i < end; ++i)
                        count += input[i];
                    int size = end - start;
                    for (int i = start; i < end; ++i)
                    {
                        // Only the predicate barriers are checked here, so
                        // Group.Dimension may be the launched group size or the
                        // size of a partial last group.
                        int dimension = output[i * 6 + 4];
                        if (output[i * 6] != count ||
                            output[i * 6 + 1] != (count == size ? 1 : 0) ||
                            output[i * 6 + 2] != (count > 0 ? 1 : 0) ||
                            output[i * 6 + 3] != size ||
                            (dimension != size && dimension != groupSize))
                        {
                            ++mismatches;
                        }
                    }
                }
            }
            Console.WriteLine(mismatches);
        }

        foreach (int n in sizes)
        {
            using var output = stream.Allocate1D(new int[n]);
            stream.Launch((Index1D)n, index =>
                Kernels.GroupPredicateBarrierExchangeKernel(
                    index, output.View, groupSize));
            stream.Synchronize();
            var result = output.GetAsArray1D();
            int mismatches = 0;
            for (int i = 0; i < n; ++i)
            {
                int start = i / groupSize * groupSize;
                int size = Math.Min(groupSize, n - start);
                int partner = start + (i - start + warpSize) % size;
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
                Kernels.GroupPredicateBarrierLoopKernel(
                    index, inputBuffer.View, output.View));
            stream.Synchronize();
            var result = output.GetAsArray1D();
            int mismatches = 0;
            for (int start = 0; start < n; start += groupSize)
            {
                int end = Math.Min(start + groupSize, n);
                int expected = LoopReference(input, start, end);
                for (int i = start; i < end; ++i)
                {
                    if (result[i] != expected)
                        ++mismatches;
                }
            }
            Console.WriteLine(mismatches);
        }
    }
}

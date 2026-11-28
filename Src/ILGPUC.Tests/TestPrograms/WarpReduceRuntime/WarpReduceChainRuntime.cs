// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpReduceChainRuntime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpReduceChainRuntime
// Several warp reductions of 64-bit values in one block, each one reducing a value
// that is computed from the previous results and a runtime buffer. 4 threads,
// input = [1, 2, 3, 4]: the sums are 10, then 4 * 10 + 6 = 46, then
// 4 * (46 + 10) = 224, and the reduction into lane 0 of a quarter of that is 224.
// Expected output: 10 10 10 10, 46 46 46 46, 224 224 224 224 and 224, and then a
// launch of a full warp, which prints "full warp True" if every result matches the
// sums of its threads

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void WarpReduceChainKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> input,
        ArrayView1D<long, Stride1D.Dense> first,
        ArrayView1D<long, Stride1D.Dense> second,
        ArrayView1D<long, Stride1D.Dense> third,
        ArrayView1D<long, Stride1D.Dense> fourth)
    {
        long a = Warp.AllReduce(input[index], (x, y) => x + y);
        first[index] = a;
        long b = Warp.AllReduce(a + index.X, (x, y) => x + y);
        second[index] = b;
        long c = Warp.AllReduce(b + first[index], (x, y) => x + y);
        third[index] = c;
        long d = Warp.Reduce(c / 4, (x, y) => x + y);
        fourth[index] = Warp.IsFirstLane ? d : -1;
    }
}

static class Program
{
    static long[][] Run(AcceleratorStream stream, int threads)
    {
        long[] inputData = new long[threads];
        for (int i = 0; i < threads; i++)
            inputData[i] = i + 1;
        using var input = stream.Allocate1D(inputData);
        using var first = stream.Allocate1D<long>(threads);
        using var second = stream.Allocate1D<long>(threads);
        using var third = stream.Allocate1D<long>(threads);
        using var fourth = stream.Allocate1D<long>(threads);
        stream.Launch(
            (Index1D)threads,
            index => Kernels.WarpReduceChainKernel(
                index, input.View, first.View, second.View, third.View, fourth.View));
        stream.Synchronize();
        return
        [
            first.GetAsArray1D(),
            second.GetAsArray1D(),
            third.GetAsArray1D(),
            fourth.GetAsArray1D()
        ];
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // A partial warp
        var partial = Run(stream, 4);
        Console.WriteLine(string.Join(" ", partial[0]));
        Console.WriteLine(string.Join(" ", partial[1]));
        Console.WriteLine(string.Join(" ", partial[2]));
        Console.WriteLine(partial[3][0]);

        // A full warp: the sums of n threads with the inputs 1 to n
        long n = accelerator.WarpSize;
        long a = n * (n + 1) / 2;
        long b = n * a + n * (n - 1) / 2;
        long c = n * (b + a);
        long d = n * (c / 4);
        var full = Run(stream, accelerator.WarpSize);
        bool correct = true;
        for (int i = 0; i < n; i++)
        {
            correct &= full[0][i] == a && full[1][i] == b && full[2][i] == c &&
                full[3][i] == (i == 0 ? d : -1);
        }
        Console.WriteLine($"full warp {correct}");
    }
}

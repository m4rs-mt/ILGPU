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
// Expected output: 10 10 10 10, 46 46 46 46, 224 224 224 224 and 224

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
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        long[] inputData = [1, 2, 3, 4];
        using var input = stream.Allocate1D(inputData);
        using var first = stream.Allocate1D<long>(4);
        using var second = stream.Allocate1D<long>(4);
        using var third = stream.Allocate1D<long>(4);
        using var fourth = stream.Allocate1D<long>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.WarpReduceChainKernel(
                index, input.View, first.View, second.View, third.View, fourth.View));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", first.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", second.GetAsArray1D()));
        Console.WriteLine(string.Join(" ", third.GetAsArray1D()));
        Console.WriteLine(fourth.GetAsArray1D()[0]);
    }
}

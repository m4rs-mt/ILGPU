// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DoWhileLiveOutStore.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: DoWhileLiveOutStore
// Do-while self-loops whose loop-carried sum is stored through an inlined view
// indexer after the loop. The sum must be the value after the last iteration.
// Expected output:
//   29,30,31,32,33,34,35,36
//   217,218,219,220,221,222,223,224
//   29,27,31,29,33,31,35,33
//   29,41,32,34,42,49,37,44
//   1,1,1,1,1,1,1,1
//   3,12,9,0,5,14,2,10,7,11,1,8,13,29,15,6

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void SumKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> data, ArrayView1D<int, Stride1D.Dense> table, int limit)
    {
        int sum = 0;
        int k = 0;
        do
        {
            sum += table[k];
            k += 1;
        }
        while (k < limit);
        data[index] = sum + index;
    }

    public static void MulAddKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> data, ArrayView1D<int, Stride1D.Dense> table, int limit)
    {
        int sum = 1;
        int k = 0;
        do
        {
            sum = sum * 2 + table[k];
            k += 1;
        }
        while (k < limit);
        data[index] = sum + index;
    }

    public static void IndexStartKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> data, ArrayView1D<int, Stride1D.Dense> table, int limit)
    {
        int sum = 0;
        int k = index & 1;
        do
        {
            sum += table[k];
            k += 1;
        }
        while (k < limit);
        data[index] = sum + index;
    }

    public static void OffsetKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> data, ArrayView1D<int, Stride1D.Dense> table, int limit)
    {
        int sum = 0;
        int k = 0;
        do
        {
            sum += table[k + index];
            k += 1;
        }
        while (k < limit);
        data[index] = sum + index;
    }

    public static void SumIndexKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> data, ArrayView1D<int, Stride1D.Dense> table, int limit)
    {
        int sum = 0;
        int k = 0;
        do
        {
            sum += table[k];
            k += 1;
        }
        while (k < limit);
        table[sum & 15] = sum;
        data[index] = 1;
    }
}

static class Program
{
    static readonly int[] Table = [3, 12, 9, 0, 5, 14, 2, 10, 7, 11, 1, 8, 13, 4, 15, 6];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        const int N = 8;
        const int Limit = 5;

        using var data = stream.Allocate1D<int>(N);
        using var table = stream.Allocate1D(Table);

        stream.Launch((Index1D)N, index => Kernels.SumKernel(index, data.View, table.View, Limit));
        stream.Synchronize();
        Console.WriteLine(string.Join(",", data.GetAsArray1D()));

        stream.Launch((Index1D)N, index => Kernels.MulAddKernel(index, data.View, table.View, Limit));
        stream.Synchronize();
        Console.WriteLine(string.Join(",", data.GetAsArray1D()));

        stream.Launch((Index1D)N, index => Kernels.IndexStartKernel(index, data.View, table.View, Limit));
        stream.Synchronize();
        Console.WriteLine(string.Join(",", data.GetAsArray1D()));

        stream.Launch((Index1D)N, index => Kernels.OffsetKernel(index, data.View, table.View, Limit));
        stream.Synchronize();
        Console.WriteLine(string.Join(",", data.GetAsArray1D()));

        stream.Launch((Index1D)N, index => Kernels.SumIndexKernel(index, data.View, table.View, Limit));
        stream.Synchronize();
        Console.WriteLine(string.Join(",", data.GetAsArray1D()));
        Console.WriteLine(string.Join(",", table.GetAsArray1D()));
    }
}

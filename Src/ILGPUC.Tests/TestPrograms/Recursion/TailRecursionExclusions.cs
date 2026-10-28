// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: TailRecursionExclusions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: TailRecursionExclusions
// Helpers call themselves in tail position but stay recursive, as a loop would share
// the array and the delegate of all calls or cannot pass the pointer along: Arrays
// allocates an array per call, Delegates creates a delegate per call and
// PointerParameters passes a pointer. Widen takes the address of a local variable
// and widens integers, and compiles to a loop. All of them compute the same sums as
// their iterative equivalents.
// Expected output: 1 1 2 2 3 3 3 5 6 6 4 9 10 10 5 14 15 15 6 20 21 21 7 27 28 28 8
// 35 36 36 9 44

using System;
using ILGPU;
using ILGPU.Runtime;

static unsafe class Kernels
{
    static int Arrays(int n, int sum)
    {
        var array = new int[2];
        array[0] = n;
        if (n <= 0)
            return sum;
        return Arrays(n - 1, sum + array[0]);
    }

    static int Delegates(int n, int sum)
    {
        Func<int, int> next = static value => value - 1;
        if (n <= 0)
            return sum;
        return Delegates(next(n), sum + n);
    }

    static int PointerParameters(int n, int* pointer, int sum)
    {
        if (n <= 0)
            return sum + *pointer;
        return PointerParameters(n - 1, pointer, sum + 1);
    }

    static void Add(ref int value, int amount) => value += amount;

    static long Widen(int n, long sum)
    {
        int x = n;
        if (n <= 0)
            return sum;
        Add(ref x, 1);
        return Widen(n - 1, sum + x);
    }

    public static void TailRecursionExclusionsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int start = 1;
        data[index * 4] = Arrays(index + 1, 0);
        data[index * 4 + 1] = Delegates(index + 1, 0);
        data[index * 4 + 2] = PointerParameters(index + 1, &start, 0);
        data[index * 4 + 3] = (int)Widen(index + 1, 0);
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

        using var buffer = stream.Allocate1D<int>(32);
        buffer.View.MemSetToZero(stream);
        stream.Launch(
            (Index1D)8,
            index => Kernels.TailRecursionExclusionsKernel(index, buffer.View));
        stream.Synchronize();

        Console.WriteLine(string.Join(" ", buffer.GetAsArray1D()));
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PermuteAlgorithms.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: PermuteAlgorithms
// Permutes dense views of ints without a plan, strided views of ints (every second
// element of a buffer, whose other elements must stay unchanged), and dense views of a
// user struct with temporary buffers configured exactly by AddPermutationBuffer<T>, and
// checks that every result is a permutation of its input; a dense view of 1000003 ints
// once. For n = 1000, two Permute calls of the same input give different orders.
// Expected output: "n <n> dense True strided True planned True" for n in 1, 2, 7, 31,
// 1000, 100003, "n 1000003 dense True" and "calls differ True".

using System;
using ILGPU;
using ILGPU.Permutation;
using ILGPU.Random;
using ILGPU.Runtime;

public struct Item
{
    public int Id;
    public float Payload;
}

static class Program
{
    static bool IsPermutation(int[] values, int n)
    {
        if (values.Length != n)
            return false;
        var seen = new bool[n];
        foreach (int value in values)
        {
            if (value < 0 || value >= n || seen[value])
                return false;
            seen[value] = true;
        }
        return true;
    }

    static int[] CreateIdentity(int n)
    {
        var values = new int[n];
        for (int i = 0; i < n; ++i)
            values[i] = i;
        return values;
    }

    static bool RunDense(AcceleratorStream stream, int n)
    {
        using var buffer = stream.Allocate1D<int>(n);
        buffer.View.CopyFromCPU(stream, CreateIdentity(n));
        stream.Permute<int, XorShift64Star>(buffer.View);
        stream.Synchronize();
        return IsPermutation(buffer.GetAsArray1D(), n);
    }

    static bool RunStrided(AcceleratorStream stream, int n)
    {
        // The view covers every second element of the buffer; the elements between
        // them are -1 and must stay unchanged
        using var buffer = stream.Allocate1D<int>(2L * n);
        var input = new int[2 * n];
        for (int i = 0; i < n; ++i)
        {
            input[2 * i] = i;
            input[2 * i + 1] = -1;
        }
        buffer.View.CopyFromCPU(stream, input);
        var view = new ArrayView1D<int, Stride1D.General>(
            buffer.View,
            new LongIndex1D(n),
            new Stride1D.General(2));
        stream.Permute<int, Stride1D.General, XorShift128Plus>(view);
        stream.Synchronize();
        var output = buffer.GetAsArray1D();
        var permuted = new int[n];
        for (int i = 0; i < n; ++i)
        {
            if (output[2 * i + 1] != -1)
                return false;
            permuted[i] = output[2 * i];
        }
        return IsPermutation(permuted, n);
    }

    static bool RunPlanned(Accelerator accelerator, int n)
    {
        // A stream whose temporary buffers hold exactly the plan of the permutation:
        // the call throws if it needs more
        using var stream = accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
            builder.AddPermutationBuffer<Item>(n);

        var input = new Item[n];
        for (int i = 0; i < n; ++i)
            input[i] = new Item { Id = i, Payload = i * 0.5f };
        using var buffer = stream.Allocate1D<Item>(n);
        buffer.View.CopyFromCPU(stream, input);
        stream.Permute<Item, XorShift64Star>(buffer.View);
        stream.Synchronize();
        var output = buffer.GetAsArray1D();
        var ids = new int[n];
        for (int i = 0; i < n; ++i)
        {
            if (output[i].Payload != output[i].Id * 0.5f)
                return false;
            ids[i] = output[i].Id;
        }
        return IsPermutation(ids, n);
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        foreach (int n in new[] { 1, 2, 7, 31, 1000, 100_003 })
        {
            Console.WriteLine(
                $"n {n} dense {RunDense(stream, n)} " +
                $"strided {RunStrided(stream, n)} " +
                $"planned {RunPlanned(accelerator, n)}");
        }

        // More than a million elements once: a 64-bit pairs sort of this length is
        // the slowest part of the program on the CPU accelerator
        Console.WriteLine($"n 1000003 dense {RunDense(stream, 1_000_003)}");

        // Two calls (two call sites with their own kernels and their own seeds)
        // permute the same input differently
        const int length = 1000;
        using var first = stream.Allocate1D<int>(length);
        using var second = stream.Allocate1D<int>(length);
        first.View.CopyFromCPU(stream, CreateIdentity(length));
        second.View.CopyFromCPU(stream, CreateIdentity(length));
        stream.Permute<int, XorShift64Star>(first.View);
        stream.Permute<int, XorShift64Star>(second.View);
        stream.Synchronize();
        var firstOrder = first.GetAsArray1D();
        var secondOrder = second.GetAsArray1D();
        bool differ = IsPermutation(firstOrder, length) &&
            IsPermutation(secondOrder, length) &&
            !firstOrder.AsSpan().SequenceEqual(secondOrder);
        Console.WriteLine($"calls differ {differ}");
    }
}

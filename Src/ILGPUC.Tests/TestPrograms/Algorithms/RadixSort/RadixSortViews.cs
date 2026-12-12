// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortViews.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: RadixSortViews
// RadixSort on a strided view leaves the elements between its elements unchanged;
// two calls with equal closed types each sort their own view; a call on streams whose
// temporary buffers are planned with AddRadixSortBuffer sorts without memory of its
// own, while a plan one byte smaller is exhausted; an empty view is left alone, and an
// operation whose number of bits the sort does not support is rejected.
// Expected output: strided <n> mismatches 0 untouched 0 (n = 33, 1025, 100003),
// two calls mismatches 0, planned <n> mismatches 0 (n = 1, 1000, 100003),
// plan exhausted True, empty True, bits rejected True

using System;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

/// <summary>
/// A radix sort operation with 6 bits, which is not a multiple of two passes of 2 bits.
/// </summary>
readonly struct SixBits : IRadixSortOperation<int>
{
    public static int NumBits => 6;
    public static int DefaultValue => 0;
    public static int ExtractRadixBits(int value, int shift, int bitMask) =>
        (value >> shift) & bitMask;
}

static class Program
{
    static int[] Keys(int n)
    {
        var random = new System.Random(n);
        var keys = new int[n];
        for (int i = 0; i < n; ++i)
            keys[i] = i % 3 == 0 ? random.Next(-8, 8) : random.Next();
        return keys;
    }

    static int CountMismatches(int[] keys, int[] actual)
    {
        var expected = (int[])keys.Clone();
        Array.Sort(expected);
        int mismatches = 0;
        for (int i = 0; i < expected.Length; ++i)
        {
            if (expected[i] != actual[i])
                ++mismatches;
        }
        return mismatches;
    }

    static void Strided(AcceleratorStream stream, int n)
    {
        // The keys are every second element; the elements in between are -1
        var keys = Keys(n);
        var data = new int[2 * n];
        for (int i = 0; i < n; ++i)
        {
            data[2 * i] = keys[i];
            data[2 * i + 1] = -1;
        }
        using var buffer = stream.Allocate1D<int>(data.Length);
        buffer.View.CopyFromCPU(stream, data);
        var view = new ArrayView1D<int, Stride1D.General>(
            buffer.View,
            n,
            new Stride1D.General(2));
        stream.RadixSort<int, Stride1D.General, AscendingInt32>(view);
        stream.Synchronize();
        var result = buffer.GetAsArray1D();
        var sorted = new int[n];
        int untouched = 0;
        for (int i = 0; i < n; ++i)
        {
            sorted[i] = result[2 * i];
            if (result[2 * i + 1] != -1)
                ++untouched;
        }
        Console.WriteLine(
            $"strided {n} mismatches {CountMismatches(keys, sorted)} " +
            $"untouched {untouched}");
    }

    static void TwoCalls(AcceleratorStream stream)
    {
        var first = Keys(1025);
        var second = Keys(3001);
        using var firstBuffer = stream.Allocate1D<int>(first.Length);
        using var secondBuffer = stream.Allocate1D<int>(second.Length);
        firstBuffer.View.CopyFromCPU(stream, first);
        secondBuffer.View.CopyFromCPU(stream, second);
        stream.RadixSort<int, AscendingInt32>(firstBuffer.View);
        stream.RadixSort<int, AscendingInt32>(secondBuffer.View);
        stream.Synchronize();
        int mismatches =
            CountMismatches(first, firstBuffer.GetAsArray1D()) +
            CountMismatches(second, secondBuffer.GetAsArray1D());
        Console.WriteLine($"two calls mismatches {mismatches}");
    }

    static long GetPlanBytes(AcceleratorStream stream, int n)
    {
        var builder = stream.CreateAllocationBuilder();
        builder.AddRadixSortBuffer<int, RadixSortSpecializations.Specialization4>(n);
        return builder.LengthInBytes;
    }

    static void Planned(Accelerator accelerator, int n)
    {
        using var stream = accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
            builder.AddRadixSortBuffer<int, RadixSortSpecializations.Specialization4>(n);
        var keys = Keys(n);
        using var buffer = stream.Allocate1D<int>(n);
        buffer.View.CopyFromCPU(stream, keys);
        stream.RadixSort<int, AscendingInt32>(buffer.View);
        stream.Synchronize();
        Console.WriteLine(
            $"planned {n} mismatches {CountMismatches(keys, buffer.GetAsArray1D())}");
    }

    static void PlanExhausted(Accelerator accelerator)
    {
        const int n = 5000;
        using var stream = accelerator.CreateStream();
        long bytes = GetPlanBytes(stream, n);

        // AddBuffer adds the slack of one element, so the arena is one byte smaller
        using (var builder = stream.ConfigureTemporaryBuffers())
            builder.AddBuffer<byte>(bytes - 2);
        using var buffer = stream.Allocate1D<int>(n);
        bool exhausted = false;
        try
        {
            stream.RadixSort<int, AscendingInt32>(buffer.View);
        }
        catch (OutOfMemoryException)
        {
            exhausted = true;
        }
        stream.Synchronize();
        Console.WriteLine($"plan exhausted {exhausted}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        foreach (int n in new[] { 33, 1025, 100_003 })
            Strided(stream, n);
        TwoCalls(stream);
        foreach (int n in new[] { 1, 1000, 100_003 })
            Planned(accelerator, n);
        PlanExhausted(accelerator);

        using var empty = stream.Allocate1D<int>(1);
        stream.RadixSort<int, AscendingInt32>(empty.View.SubView(0, 0));
        stream.Synchronize();
        Console.WriteLine("empty True");

        bool rejected = false;
        try
        {
            stream.RadixSort<int, SixBits>(empty.View);
        }
        catch (NotSupportedException)
        {
            rejected = true;
        }
        Console.WriteLine($"bits rejected {rejected}");
    }
}

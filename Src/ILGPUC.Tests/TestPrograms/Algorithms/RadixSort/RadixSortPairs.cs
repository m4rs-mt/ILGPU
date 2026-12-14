// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortPairs.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: RadixSortPairs
// RadixSortPairs sorts keys with many duplicates ascending and descending and keeps the
// values of equal keys in their order (stable); it sorts long keys with struct values,
// keys and values on strided views, and pairs on a stream whose temporary buffers are
// planned with AddRadixSortPairsBuffer (a plan one byte smaller is exhausted). Values
// of another length and empty keys are rejected.
// Expected output: stable <n> mismatches 0 (n = 1, 33, 1025, 100003), struct values
// mismatches 0, strided mismatches 0 untouched 0, planned mismatches 0,
// plan exhausted True, lengths rejected values, empty rejected keys

using System;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

public struct Payload : IEquatable<Payload>
{
    public int A;
    public float B;
    public short C;

    public readonly bool Equals(Payload other) =>
        A == other.A && B == other.B && C == other.C;
}

static class Program
{
    /// <summary>
    /// Returns the indices of the given keys in the order of a stable sort by key.
    /// </summary>
    static int[] StableOrder<TKey>(TKey[] keys, bool descending)
        where TKey : IComparable<TKey>
    {
        var order = new int[keys.Length];
        for (int i = 0; i < order.Length; ++i)
            order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            int result = keys[a].CompareTo(keys[b]);
            if (descending)
                result = -result;
            return result != 0 ? result : a.CompareTo(b);
        });
        return order;
    }

    static int Stable(AcceleratorStream stream, int n, bool descending)
    {
        var random = new System.Random(n);
        var keys = new int[n];
        var values = new int[n];
        for (int i = 0; i < n; ++i)
        {
            keys[i] = random.Next(-8, 8);
            values[i] = i;
        }
        using var keyBuffer = stream.Allocate1D<int>(n);
        using var valueBuffer = stream.Allocate1D<int>(n);
        keyBuffer.View.CopyFromCPU(stream, keys);
        valueBuffer.View.CopyFromCPU(stream, values);
        if (descending)
        {
            stream.RadixSortPairs<int, int, DescendingInt32>(
                keyBuffer.View,
                valueBuffer.View);
        }
        else
        {
            stream.RadixSortPairs<int, int, AscendingInt32>(
                keyBuffer.View,
                valueBuffer.View);
        }
        stream.Synchronize();
        var sortedKeys = keyBuffer.GetAsArray1D();
        var sortedValues = valueBuffer.GetAsArray1D();
        var order = StableOrder(keys, descending);
        int mismatches = 0;
        for (int i = 0; i < n; ++i)
        {
            if (sortedKeys[i] != keys[order[i]] || sortedValues[i] != order[i])
                ++mismatches;
        }
        return mismatches;
    }

    static void StructValues(AcceleratorStream stream)
    {
        const int n = 5001;
        var random = new System.Random(n);
        var keys = new long[n];
        var values = new Payload[n];
        for (int i = 0; i < n; ++i)
        {
            keys[i] = i % 3 == 0
                ? random.Next(-4, 4)
                : random.NextInt64(long.MinValue, long.MaxValue);
            values[i] = new Payload { A = i, B = i * 0.5f, C = (short)(i % 100) };
        }
        using var keyBuffer = stream.Allocate1D<long>(n);
        using var valueBuffer = stream.Allocate1D<Payload>(n);
        keyBuffer.View.CopyFromCPU(stream, keys);
        valueBuffer.View.CopyFromCPU(stream, values);
        stream.RadixSortPairs<long, Payload, AscendingInt64>(
            keyBuffer.View,
            valueBuffer.View);
        stream.Synchronize();
        var sortedKeys = keyBuffer.GetAsArray1D();
        var sortedValues = valueBuffer.GetAsArray1D();
        var order = StableOrder(keys, false);
        int mismatches = 0;
        for (int i = 0; i < n; ++i)
        {
            if (sortedKeys[i] != keys[order[i]] ||
                !sortedValues[i].Equals(values[order[i]]))
            {
                ++mismatches;
            }
        }
        Console.WriteLine($"struct values mismatches {mismatches}");
    }

    static void Strided(AcceleratorStream stream)
    {
        // Keys are every second element, values every third; the others are -1
        const int n = 3001;
        var random = new System.Random(n);
        var keys = new uint[n];
        var keyData = new uint[2 * n];
        var valueData = new float[3 * n];
        Array.Fill(keyData, uint.MaxValue);
        Array.Fill(valueData, -1f);
        for (int i = 0; i < n; ++i)
        {
            keys[i] = (uint)random.Next(16);
            keyData[2 * i] = keys[i];
            valueData[3 * i] = i;
        }
        using var keyBuffer = stream.Allocate1D<uint>(keyData.Length);
        using var valueBuffer = stream.Allocate1D<float>(valueData.Length);
        keyBuffer.View.CopyFromCPU(stream, keyData);
        valueBuffer.View.CopyFromCPU(stream, valueData);
        stream.RadixSortPairs<
            uint,
            float,
            Stride1D.General,
            Stride1D.General,
            AscendingUInt32>(
            new ArrayView1D<uint, Stride1D.General>(
                keyBuffer.View,
                n,
                new Stride1D.General(2)),
            new ArrayView1D<float, Stride1D.General>(
                valueBuffer.View,
                n,
                new Stride1D.General(3)));
        stream.Synchronize();
        var sortedKeys = keyBuffer.GetAsArray1D();
        var sortedValues = valueBuffer.GetAsArray1D();
        var order = StableOrder(keys, false);
        int mismatches = 0, untouched = 0;
        for (int i = 0; i < n; ++i)
        {
            if (sortedKeys[2 * i] != keys[order[i]] || sortedValues[3 * i] != order[i])
                ++mismatches;
            if (sortedKeys[2 * i + 1] != uint.MaxValue ||
                sortedValues[3 * i + 1] != -1f ||
                sortedValues[3 * i + 2] != -1f)
            {
                ++untouched;
            }
        }
        Console.WriteLine($"strided mismatches {mismatches} untouched {untouched}");
    }

    static void Planned(Accelerator accelerator)
    {
        const int n = 100_003;
        using var stream = accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
        {
            builder.AddRadixSortPairsBuffer<
                int,
                long,
                RadixSortSpecializations.Specialization4>(n);
        }
        var random = new System.Random(n);
        var keys = new int[n];
        var values = new long[n];
        for (int i = 0; i < n; ++i)
        {
            keys[i] = random.Next();
            values[i] = i;
        }
        using var keyBuffer = stream.Allocate1D<int>(n);
        using var valueBuffer = stream.Allocate1D<long>(n);
        keyBuffer.View.CopyFromCPU(stream, keys);
        valueBuffer.View.CopyFromCPU(stream, values);
        stream.RadixSortPairs<int, long, AscendingInt32>(
            keyBuffer.View,
            valueBuffer.View);
        stream.Synchronize();
        var sortedKeys = keyBuffer.GetAsArray1D();
        var sortedValues = valueBuffer.GetAsArray1D();
        var order = StableOrder(keys, false);
        int mismatches = 0;
        for (int i = 0; i < n; ++i)
        {
            if (sortedKeys[i] != keys[order[i]] || sortedValues[i] != order[i])
                ++mismatches;
        }
        Console.WriteLine($"planned mismatches {mismatches}");

        // A plan one byte smaller: AddBuffer adds the slack of one element
        var plan = stream.CreateAllocationBuilder();
        plan.AddRadixSortPairsBuffer<
            int,
            long,
            RadixSortSpecializations.Specialization4>(n);
        using var smaller = accelerator.CreateStream();
        using (var builder = smaller.ConfigureTemporaryBuffers())
            builder.AddBuffer<byte>(plan.LengthInBytes - 2);
        bool exhausted = false;
        try
        {
            smaller.RadixSortPairs<int, long, AscendingInt32>(
                keyBuffer.View,
                valueBuffer.View);
        }
        catch (OutOfMemoryException)
        {
            exhausted = true;
        }
        smaller.Synchronize();
        Console.WriteLine($"plan exhausted {exhausted}");
    }

    static void Rejected(AcceleratorStream stream)
    {
        using var keys = stream.Allocate1D<int>(10);
        using var values = stream.Allocate1D<int>(9);
        try
        {
            stream.RadixSortPairs<int, int, AscendingInt32>(keys.View, values.View);
        }
        catch (ArgumentOutOfRangeException e)
        {
            Console.WriteLine($"lengths rejected {e.ParamName}");
        }
        try
        {
            stream.RadixSortPairs<int, int, AscendingInt32>(
                keys.View.SubView(0, 0),
                values.View.SubView(0, 0));
        }
        catch (ArgumentOutOfRangeException e)
        {
            Console.WriteLine($"empty rejected {e.ParamName}");
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        foreach (int n in new[] { 1, 33, 1025, 100_003 })
        {
            int mismatches = Stable(stream, n, false) + Stable(stream, n, true);
            Console.WriteLine($"stable {n} mismatches {mismatches}");
        }
        StructValues(stream);
        Strided(stream);
        Planned(accelerator);
        Rejected(stream);
    }
}

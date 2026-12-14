// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortKeys.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: RadixSortKeys
// Sorts keys of the types byte, short, ushort, int, uint, long, ulong and float in
// ascending and descending order with RadixSort, each order of each type a call of its
// own, for lengths that end inside a warp, inside a tile of 1024 elements and on a
// tile, and prints the mismatches against Array.Sort for each length. The keys mix
// values of the whole range with many duplicates. The longest length sorts int and
// float keys only, which keeps the program short on the CPU accelerator.
// Expected output: "n <n> mismatches 0" for n in 1, 2, 33, 1023, 1024, 1025, 100003,
// 1048579.

using System;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Program
{
    static int _mismatches;
    static string? _first;

    /// <summary>
    /// Copies the keys to the accelerator, sorts them with the given call, and counts
    /// the keys that differ from the keys sorted on the host.
    /// </summary>
    static void Check<T>(
        string label,
        AcceleratorStream stream,
        T[] keys,
        bool descending,
        Action<ArrayView<T>> sort)
        where T : unmanaged, IComparable<T>
    {
        using var buffer = stream.Allocate1D<T>(keys.Length);
        buffer.View.CopyFromCPU(stream, keys);
        sort(buffer.View);
        stream.Synchronize();
        var actual = buffer.GetAsArray1D();
        var expected = (T[])keys.Clone();
        Array.Sort(expected);
        if (descending)
            Array.Reverse(expected);
        int mismatches = 0;
        for (int i = 0; i < expected.Length; ++i)
        {
            if (!expected[i].Equals(actual[i]))
                ++mismatches;
        }
        if (mismatches > 0)
        {
            _mismatches += mismatches;
            _first ??= label;
        }
    }

    /// <summary>
    /// Returns n keys: every third key comes from a small range, so that keys repeat.
    /// </summary>
    static T[] Keys<T>(int n, System.Random random, Func<System.Random, bool, T> next)
    {
        var keys = new T[n];
        for (int i = 0; i < n; ++i)
            keys[i] = next(random, i % 3 == 0);
        return keys;
    }

    static void Run(AcceleratorStream stream, int n, bool allTypes)
    {
        _mismatches = 0;
        _first = null;
        var random = new System.Random(n);

        if (allTypes)
        {
            var bytes = Keys(n, random, (r, small) => (byte)r.Next(small ? 8 : 256));
            Check("byte asc", stream, bytes, false,
                view => stream.RadixSort<byte, AscendingUInt8>(view));
            Check("byte desc", stream, bytes, true,
                view => stream.RadixSort<byte, DescendingUInt8>(view));

            var shorts = Keys(n, random, (r, small) => (short)(small
                ? r.Next(-8, 8)
                : r.Next(short.MinValue, short.MaxValue + 1)));
            Check("short asc", stream, shorts, false,
                view => stream.RadixSort<short, AscendingInt16>(view));
            Check("short desc", stream, shorts, true,
                view => stream.RadixSort<short, DescendingInt16>(view));

            var ushorts = Keys(n, random, (r, small) =>
                (ushort)r.Next(small ? 8 : ushort.MaxValue + 1));
            Check("ushort asc", stream, ushorts, false,
                view => stream.RadixSort<ushort, AscendingUInt16>(view));
            Check("ushort desc", stream, ushorts, true,
                view => stream.RadixSort<ushort, DescendingUInt16>(view));
        }

        var ints = Keys(n, random, (r, small) =>
            small ? r.Next(-8, 8) : r.Next(int.MinValue, int.MaxValue));
        Check("int asc", stream, ints, false,
            view => stream.RadixSort<int, AscendingInt32>(view));
        Check("int desc", stream, ints, true,
            view => stream.RadixSort<int, DescendingInt32>(view));

        if (allTypes)
        {
            var uints = Keys(n, random, (r, small) =>
                (uint)(small ? r.Next(8) : r.NextInt64(0, uint.MaxValue + 1L)));
            Check("uint asc", stream, uints, false,
                view => stream.RadixSort<uint, AscendingUInt32>(view));
            Check("uint desc", stream, uints, true,
                view => stream.RadixSort<uint, DescendingUInt32>(view));

            var longs = Keys(n, random, (r, small) =>
                small ? r.Next(-8, 8) : r.NextInt64(long.MinValue, long.MaxValue));
            Check("long asc", stream, longs, false,
                view => stream.RadixSort<long, AscendingInt64>(view));
            Check("long desc", stream, longs, true,
                view => stream.RadixSort<long, DescendingInt64>(view));

            var ulongs = Keys(n, random, (r, small) =>
                small ? (ulong)r.Next(8) : (ulong)r.NextInt64() * 3UL);
            Check("ulong asc", stream, ulongs, false,
                view => stream.RadixSort<ulong, AscendingUInt64>(view));
            Check("ulong desc", stream, ulongs, true,
                view => stream.RadixSort<ulong, DescendingUInt64>(view));
        }

        var floats = Keys(n, random, (r, small) =>
            small ? r.Next(-8, 8) * 0.5f : (float)((r.NextDouble() - 0.5) * 2e6));
        Check("float asc", stream, floats, false,
            view => stream.RadixSort<float, AscendingFloat>(view));
        Check("float desc", stream, floats, true,
            view => stream.RadixSort<float, DescendingFloat>(view));

        Console.WriteLine(_first is null
            ? $"n {n} mismatches {_mismatches}"
            : $"n {n} mismatches {_mismatches} first {_first}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        foreach (int n in new[] { 1, 2, 33, 1023, 1024, 1025, 100_003 })
            Run(stream, n, allTypes: true);
        Run(stream, 1_048_579, allTypes: false);
    }
}

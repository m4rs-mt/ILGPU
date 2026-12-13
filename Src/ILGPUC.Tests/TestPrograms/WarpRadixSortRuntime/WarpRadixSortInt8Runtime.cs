// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpRadixSortInt8Runtime.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpRadixSortInt8Runtime
// Warp.RadixSort sorts 8-bit keys, signed and unsigned, in implicitly grouped launches
// of 5 and 19 threads and of one and two warps, and Warp.Shuffle reads the 8-bit
// values of other lanes. Prints the number of wrong values per kind and launch.
// Expected output: "<kind> <threads> wrong 0" in every line.

using System;
using System.Collections.Generic;
using System.Linq;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Kernels
{
    public static void AscendingInt8Kernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> input,
        ArrayView1D<sbyte, Stride1D.Dense> output) =>
        output[index] = Warp.RadixSort<sbyte, AscendingInt8>(input[index]);

    public static void AscendingUInt8Kernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> input,
        ArrayView1D<byte, Stride1D.Dense> output) =>
        output[index] = Warp.RadixSort<byte, AscendingUInt8>(input[index]);

    public static void DescendingUInt8Kernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> input,
        ArrayView1D<byte, Stride1D.Dense> output) =>
        output[index] = Warp.RadixSort<byte, DescendingUInt8>(input[index]);

    public static void ShuffleInt8Kernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> input,
        ArrayView1D<sbyte, Stride1D.Dense> output) =>
        output[index] = Warp.Shuffle(input[index], 0);
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int warpSize = accelerator.WarpSize;
        (string Name, int Threads)[] sizes =
        [
            ("5", 5), ("19", 19), ("one warp", warpSize), ("two warps", 2 * warpSize)
        ];

        foreach (var (name, threads) in sizes)
        {
            var signed = Enumerable.Range(0, threads).Select(Next).ToArray();
            var unsigned = signed.Select(value => (byte)value).ToArray();
            Report("int8 ascending", name, Check(
                warpSize, signed, AscendingInt8(stream, signed),
                warp => warp.OrderBy(x => x)));
            Report("uint8 ascending", name, Check(
                warpSize, unsigned, AscendingUInt8(stream, unsigned),
                warp => warp.OrderBy(x => x)));
            Report("uint8 descending", name, Check(
                warpSize, unsigned, DescendingUInt8(stream, unsigned),
                warp => warp.OrderByDescending(x => x)));
            Report("int8 shuffle", name, Check(
                warpSize, signed, ShuffleInt8(stream, signed),
                warp => warp.Select(_ => warp.First())));
        }
    }

    /// <summary>
    /// A scrambled 8-bit value with both signs.
    /// </summary>
    static sbyte Next(int i) => (sbyte)((i * 2654435761L) % 251 - 125);

    static void Report(string kind, string threads, int wrong) =>
        Console.WriteLine($"{kind} {threads} wrong {wrong}");

    /// <summary>
    /// Returns the number of values that differ from the expected values of the
    /// running lanes of their warp.
    /// </summary>
    static int Check<T>(
        int warpSize,
        T[] input,
        T[] values,
        Func<T[], IEnumerable<T>> expect)
        where T : unmanaged, IEquatable<T>
    {
        int wrong = 0;
        for (int start = 0; start < input.Length; start += warpSize)
        {
            var warp = input.Skip(start).Take(warpSize).ToArray();
            var expected = expect(warp).ToArray();
            for (int lane = 0; lane < warp.Length; ++lane)
            {
                if (!values[start + lane].Equals(expected[lane]))
                    ++wrong;
            }
        }
        return wrong;
    }

    static sbyte[] AscendingInt8(AcceleratorStream stream, sbyte[] data)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<sbyte>(data.Length);
        stream.Launch((Index1D)data.Length, index =>
            Kernels.AscendingInt8Kernel(index, input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static byte[] AscendingUInt8(AcceleratorStream stream, byte[] data)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<byte>(data.Length);
        stream.Launch((Index1D)data.Length, index =>
            Kernels.AscendingUInt8Kernel(index, input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static byte[] DescendingUInt8(AcceleratorStream stream, byte[] data)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<byte>(data.Length);
        stream.Launch((Index1D)data.Length, index =>
            Kernels.DescendingUInt8Kernel(index, input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }

    static sbyte[] ShuffleInt8(AcceleratorStream stream, sbyte[] data)
    {
        using var input = stream.Allocate1D(data);
        using var output = stream.Allocate1D<sbyte>(data.Length);
        stream.Launch((Index1D)data.Length, index =>
            Kernels.ShuffleInt8Kernel(index, input.View, output.View));
        stream.Synchronize();
        return output.GetAsArray1D();
    }
}

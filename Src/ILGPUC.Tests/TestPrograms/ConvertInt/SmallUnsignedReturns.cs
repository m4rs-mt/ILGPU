// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallUnsignedReturns.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SmallUnsignedReturns
// Helpers narrow ints to byte, ushort and char values and return them or store
// them to out parameters. The callers widen, shift, divide and compare the
// results, which extend with zeros. Every operation runs on edge values loaded per
// lane and passed as uniform values, and its result is compared with the host's.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Helpers
{
    public static byte ReturnByte(int x) => (byte)(x + 1);

    public static ushort ReturnUShort(int x) => (ushort)(x + 1);

    public static char ReturnChar(int x) => (char)(x + 1);

    public static void StoreByte(int x, out byte result) => result = (byte)(x + 1);

    public static void StoreUShort(int x, out ushort result) =>
        result = (ushort)(x + 1);

    public static byte LoadStoredByte(int x)
    {
        StoreByte(x, out byte result);
        return result;
    }

    public static ushort LoadStoredUShort(int x)
    {
        StoreUShort(x, out ushort result);
        return result;
    }
}

static class Ops
{
    public const int Count = 14;

    public static readonly string[] Names =
    [
        "Byte", "UShort", "Char", "ByteShr", "UShortDiv", "ByteLt", "UShortLt",
        "StoredByte", "StoredUShort", "StoredByteDiv", "LoadedByte", "LoadedUShort",
        "LoadedByteULong", "LoadedUShortFloat",
    ];

    public static long Eval(int j, int x) =>
        j switch
        {
            0 => Helpers.ReturnByte(x),
            1 => Helpers.ReturnUShort(x),
            2 => Helpers.ReturnChar(x),
            3 => Helpers.ReturnByte(x) >> 1,
            4 => Helpers.ReturnUShort(x) / 3,
            5 => Helpers.ReturnByte(x) < 100 ? 1 : 0,
            6 => Helpers.ReturnUShort(x) < 1000 ? 1 : 0,
            7 => Stored(x),
            8 => StoredUShort(x),
            9 => Stored(x) / 3,
            10 => Helpers.LoadStoredByte(x),
            11 => Helpers.LoadStoredUShort(x),
            12 => (long)(ulong)Helpers.LoadStoredByte(x),
            13 => (long)(float)Helpers.LoadStoredUShort(x),
            _ => 0,
        };

    static long Stored(int x)
    {
        Helpers.StoreByte(x, out byte result);
        return result;
    }

    static long StoredUShort(int x)
    {
        Helpers.StoreUShort(x, out ushort result);
        return result;
    }
}

static class Kernels
{
    public static void LaneKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> values,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        int x = values[index];
        int o = index * Ops.Count;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, x);
    }

    public static void UniformKernel(
        Index1D index,
        int x,
        int o,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, x);
    }
}

static class Program
{
    static int total;

    static void Verify(string label, int[] x, long[] act)
    {
        var wrong = new int[Ops.Count];
        for (int i = 0; i < x.Length; ++i)
        {
            for (int j = 0; j < Ops.Count; ++j)
            {
                long exp = Ops.Eval(j, x[i]);
                long value = act[i * Ops.Count + j];
                if (value == exp)
                    continue;
                if (wrong[j]++ < 2)
                {
                    Console.WriteLine(
                        $"FAIL {label} {Ops.Names[j]} lane {i} exp={exp} act={value}");
                }
            }
        }
        for (int j = 0; j < Ops.Count; ++j)
        {
            if (wrong[j] == 0)
                continue;
            Console.WriteLine($"SUMMARY {label} {Ops.Names[j]} {wrong[j]}/{x.Length}");
            total += wrong[j];
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        int[] x =
        [
            0, 1, 7, 97, 127, 128, 200, 255, 511, -1, 32767, 32768, 65535, -32768,
            int.MinValue, int.MaxValue,
        ];
        int n = x.Length;

        using var xb = stream.Allocate1D(x);
        using var res = stream.Allocate1D<long>(n * Ops.Count);
        stream.Launch((Index1D)n, i => Kernels.LaneKernel(i, xb.View, res.View));
        stream.Synchronize();
        Verify("lane", x, res.GetAsArray1D());

        res.MemSetToZero(stream);
        for (int k = 0; k < n; ++k)
        {
            int xk = x[k];
            int o = k * Ops.Count;
            stream.Launch(
                (Index1D)8,
                i => Kernels.UniformKernel(i, xk, o, res.View));
        }
        stream.Synchronize();
        Verify("uniform", x, res.GetAsArray1D());

        Console.WriteLine($"mismatches {total}");
    }
}

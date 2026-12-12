// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallSignedNarrowing.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SmallSignedNarrowing
// Integers of all sizes and signs are narrowed to sbyte and short (conv.i1 and
// conv.i2), also after narrowing them to byte and ushort. The narrowed values are
// compared, widened through unsigned and float types, divided, shifted, merged by
// conditionals and used as indices. Values narrowed the other way round, from
// sbyte and short to byte and ushort, are only widened. Narrowing to a signed
// type extends the value with its sign, also when the value was zero-extended
// before and when an unsigned operation follows. Every operation
// runs on all pairs of edge values, on per-lane and on uniform values, and its
// result is compared with the host's.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Ops
{
    public const int Count = 33;

    public const int Stride = 36;

    public static readonly string[] Names =
    [
        "I1Gt",
        "I1GtUn",
        "I1OvfGt",
        "I1Div",
        "I1ToFloat",
        "I1ToUInt",
        "I1ToULong",
        "I1ToUIntInt",
        "I1ShrUn",
        "I1DivUn",
        "I1Merge",
        "I1MergeWide",
        "I2Gt",
        "I2Div",
        "I2ToFloat",
        "I2ToUInt",
        "I2ToULong",
        "I2ToUIntInt",
        "I2ShrUn",
        "I2DivUn",
        "I2GtUn",
        "I2Merge",
        "I1OfU1",
        "I1OfU1Wide",
        "I1OfU1Div",
        "I2OfU2",
        "I2OfU2Wide",
        "U1OfI1Wide",
        "U2OfI2Wide",
        "I1OfU2",
        "I1OfI2",
        "I2OfI1",
        "I2OfI1Un",
        "I1Index",
        "I2Index",
        "I1OfU1Index",
    ];

    public static long Eval(int j, sbyte a, sbyte b) => j switch
    {
        0 => (sbyte)a > -100 ? 1 : 0,
        1 => (uint)(sbyte)a > 100u ? 1 : 0,
        2 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        3 => (sbyte)a / 3,
        4 => (long)(float)(sbyte)a,
        5 => (long)(uint)(sbyte)a,
        6 => (long)(ulong)(uint)(sbyte)a,
        7 => (long)(int)(uint)(sbyte)a,
        8 => (sbyte)a >>> 1,
        9 => (uint)(sbyte)a / 3u,
        10 => ((b & 1) == 0 ? (sbyte)a : (sbyte)b) < 0 ? 1 : 0,
        11 => (b & 1) == 0 ? (sbyte)a : (sbyte)b,
        12 => (short)a > -100 ? 1 : 0,
        13 => (short)a / 3,
        14 => (long)(float)(short)a,
        15 => (long)(uint)(short)a,
        16 => (long)(ulong)(uint)(short)a,
        17 => (long)(int)(uint)(short)a,
        18 => (short)a >>> 1,
        19 => (uint)(short)a / 3u,
        20 => (uint)(short)a > 100u ? 1 : 0,
        21 => ((b & 1) == 0 ? (short)a : (short)b) < 0 ? 1 : 0,
        22 => (sbyte)(byte)a < 0 ? 1 : 0,
        23 => (sbyte)(byte)a,
        24 => (sbyte)(byte)a / 3,
        25 => (short)(ushort)a < 0 ? 1 : 0,
        26 => (short)(ushort)a,
        27 => (byte)(sbyte)a,
        28 => (ushort)(short)a,
        29 => (sbyte)(ushort)a,
        30 => (sbyte)(short)a,
        31 => (short)(sbyte)a,
        32 => (uint)(short)(sbyte)a >>> 4,
        _ => 0,
    };

    public static long Eval(int j, short a, short b) => j switch
    {
        0 => (sbyte)a > -100 ? 1 : 0,
        1 => (uint)(sbyte)a > 100u ? 1 : 0,
        2 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        3 => (sbyte)a / 3,
        4 => (long)(float)(sbyte)a,
        5 => (long)(uint)(sbyte)a,
        6 => (long)(ulong)(uint)(sbyte)a,
        7 => (long)(int)(uint)(sbyte)a,
        8 => (sbyte)a >>> 1,
        9 => (uint)(sbyte)a / 3u,
        10 => ((b & 1) == 0 ? (sbyte)a : (sbyte)b) < 0 ? 1 : 0,
        11 => (b & 1) == 0 ? (sbyte)a : (sbyte)b,
        12 => (short)a > -100 ? 1 : 0,
        13 => (short)a / 3,
        14 => (long)(float)(short)a,
        15 => (long)(uint)(short)a,
        16 => (long)(ulong)(uint)(short)a,
        17 => (long)(int)(uint)(short)a,
        18 => (short)a >>> 1,
        19 => (uint)(short)a / 3u,
        20 => (uint)(short)a > 100u ? 1 : 0,
        21 => ((b & 1) == 0 ? (short)a : (short)b) < 0 ? 1 : 0,
        22 => (sbyte)(byte)a < 0 ? 1 : 0,
        23 => (sbyte)(byte)a,
        24 => (sbyte)(byte)a / 3,
        25 => (short)(ushort)a < 0 ? 1 : 0,
        26 => (short)(ushort)a,
        27 => (byte)(sbyte)a,
        28 => (ushort)(short)a,
        29 => (sbyte)(ushort)a,
        30 => (sbyte)(short)a,
        31 => (short)(sbyte)a,
        32 => (uint)(short)(sbyte)a >>> 4,
        _ => 0,
    };

    public static long Eval(int j, int a, int b) => j switch
    {
        0 => (sbyte)a > -100 ? 1 : 0,
        1 => (uint)(sbyte)a > 100u ? 1 : 0,
        2 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        3 => (sbyte)a / 3,
        4 => (long)(float)(sbyte)a,
        5 => (long)(uint)(sbyte)a,
        6 => (long)(ulong)(uint)(sbyte)a,
        7 => (long)(int)(uint)(sbyte)a,
        8 => (sbyte)a >>> 1,
        9 => (uint)(sbyte)a / 3u,
        10 => ((b & 1) == 0 ? (sbyte)a : (sbyte)b) < 0 ? 1 : 0,
        11 => (b & 1) == 0 ? (sbyte)a : (sbyte)b,
        12 => (short)a > -100 ? 1 : 0,
        13 => (short)a / 3,
        14 => (long)(float)(short)a,
        15 => (long)(uint)(short)a,
        16 => (long)(ulong)(uint)(short)a,
        17 => (long)(int)(uint)(short)a,
        18 => (short)a >>> 1,
        19 => (uint)(short)a / 3u,
        20 => (uint)(short)a > 100u ? 1 : 0,
        21 => ((b & 1) == 0 ? (short)a : (short)b) < 0 ? 1 : 0,
        22 => (sbyte)(byte)a < 0 ? 1 : 0,
        23 => (sbyte)(byte)a,
        24 => (sbyte)(byte)a / 3,
        25 => (short)(ushort)a < 0 ? 1 : 0,
        26 => (short)(ushort)a,
        27 => (byte)(sbyte)a,
        28 => (ushort)(short)a,
        29 => (sbyte)(ushort)a,
        30 => (sbyte)(short)a,
        31 => (short)(sbyte)a,
        32 => (uint)(short)(sbyte)a >>> 4,
        _ => 0,
    };

    public static long Eval(int j, long a, long b) => j switch
    {
        0 => (sbyte)a > -100 ? 1 : 0,
        1 => (uint)(sbyte)a > 100u ? 1 : 0,
        2 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        3 => (sbyte)a / 3,
        4 => (long)(float)(sbyte)a,
        5 => (long)(uint)(sbyte)a,
        6 => (long)(ulong)(uint)(sbyte)a,
        7 => (long)(int)(uint)(sbyte)a,
        8 => (sbyte)a >>> 1,
        9 => (uint)(sbyte)a / 3u,
        10 => ((b & 1) == 0 ? (sbyte)a : (sbyte)b) < 0 ? 1 : 0,
        11 => (b & 1) == 0 ? (sbyte)a : (sbyte)b,
        12 => (short)a > -100 ? 1 : 0,
        13 => (short)a / 3,
        14 => (long)(float)(short)a,
        15 => (long)(uint)(short)a,
        16 => (long)(ulong)(uint)(short)a,
        17 => (long)(int)(uint)(short)a,
        18 => (short)a >>> 1,
        19 => (uint)(short)a / 3u,
        20 => (uint)(short)a > 100u ? 1 : 0,
        21 => ((b & 1) == 0 ? (short)a : (short)b) < 0 ? 1 : 0,
        22 => (sbyte)(byte)a < 0 ? 1 : 0,
        23 => (sbyte)(byte)a,
        24 => (sbyte)(byte)a / 3,
        25 => (short)(ushort)a < 0 ? 1 : 0,
        26 => (short)(ushort)a,
        27 => (byte)(sbyte)a,
        28 => (ushort)(short)a,
        29 => (sbyte)(ushort)a,
        30 => (sbyte)(short)a,
        31 => (short)(sbyte)a,
        32 => (uint)(short)(sbyte)a >>> 4,
        _ => 0,
    };

    public static long Eval(int j, byte a, byte b) => j switch
    {
        0 => (sbyte)a > -100 ? 1 : 0,
        1 => (uint)(sbyte)a > 100u ? 1 : 0,
        2 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        3 => (sbyte)a / 3,
        4 => (long)(float)(sbyte)a,
        5 => (long)(uint)(sbyte)a,
        6 => (long)(ulong)(uint)(sbyte)a,
        7 => (long)(int)(uint)(sbyte)a,
        8 => (sbyte)a >>> 1,
        9 => (uint)(sbyte)a / 3u,
        10 => ((b & 1) == 0 ? (sbyte)a : (sbyte)b) < 0 ? 1 : 0,
        11 => (b & 1) == 0 ? (sbyte)a : (sbyte)b,
        12 => (short)a > -100 ? 1 : 0,
        13 => (short)a / 3,
        14 => (long)(float)(short)a,
        15 => (long)(uint)(short)a,
        16 => (long)(ulong)(uint)(short)a,
        17 => (long)(int)(uint)(short)a,
        18 => (short)a >>> 1,
        19 => (uint)(short)a / 3u,
        20 => (uint)(short)a > 100u ? 1 : 0,
        21 => ((b & 1) == 0 ? (short)a : (short)b) < 0 ? 1 : 0,
        22 => (sbyte)(byte)a < 0 ? 1 : 0,
        23 => (sbyte)(byte)a,
        24 => (sbyte)(byte)a / 3,
        25 => (short)(ushort)a < 0 ? 1 : 0,
        26 => (short)(ushort)a,
        27 => (byte)(sbyte)a,
        28 => (ushort)(short)a,
        29 => (sbyte)(ushort)a,
        30 => (sbyte)(short)a,
        31 => (short)(sbyte)a,
        32 => (uint)(short)(sbyte)a >>> 4,
        _ => 0,
    };

    public static long Eval(int j, ushort a, ushort b) => j switch
    {
        0 => (sbyte)a > -100 ? 1 : 0,
        1 => (uint)(sbyte)a > 100u ? 1 : 0,
        2 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        3 => (sbyte)a / 3,
        4 => (long)(float)(sbyte)a,
        5 => (long)(uint)(sbyte)a,
        6 => (long)(ulong)(uint)(sbyte)a,
        7 => (long)(int)(uint)(sbyte)a,
        8 => (sbyte)a >>> 1,
        9 => (uint)(sbyte)a / 3u,
        10 => ((b & 1) == 0 ? (sbyte)a : (sbyte)b) < 0 ? 1 : 0,
        11 => (b & 1) == 0 ? (sbyte)a : (sbyte)b,
        12 => (short)a > -100 ? 1 : 0,
        13 => (short)a / 3,
        14 => (long)(float)(short)a,
        15 => (long)(uint)(short)a,
        16 => (long)(ulong)(uint)(short)a,
        17 => (long)(int)(uint)(short)a,
        18 => (short)a >>> 1,
        19 => (uint)(short)a / 3u,
        20 => (uint)(short)a > 100u ? 1 : 0,
        21 => ((b & 1) == 0 ? (short)a : (short)b) < 0 ? 1 : 0,
        22 => (sbyte)(byte)a < 0 ? 1 : 0,
        23 => (sbyte)(byte)a,
        24 => (sbyte)(byte)a / 3,
        25 => (short)(ushort)a < 0 ? 1 : 0,
        26 => (short)(ushort)a,
        27 => (byte)(sbyte)a,
        28 => (ushort)(short)a,
        29 => (sbyte)(ushort)a,
        30 => (sbyte)(short)a,
        31 => (short)(sbyte)a,
        32 => (uint)(short)(sbyte)a >>> 4,
        _ => 0,
    };
}

static class Kernels
{
    public static void LaneSByteKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> left,
        ArrayView1D<sbyte, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        sbyte a = left[index];
        sbyte b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void UniformSByteKernel(
        Index1D index,
        sbyte a,
        sbyte b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void LaneShortKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> left,
        ArrayView1D<short, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        short a = left[index];
        short b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void UniformShortKernel(
        Index1D index,
        short a,
        short b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void LaneIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> left,
        ArrayView1D<int, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        int a = left[index];
        int b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void UniformIntKernel(
        Index1D index,
        int a,
        int b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void LaneLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> left,
        ArrayView1D<long, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        long a = left[index];
        long b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void UniformLongKernel(
        Index1D index,
        long a,
        long b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void LaneByteKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> left,
        ArrayView1D<byte, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        byte a = left[index];
        byte b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void UniformByteKernel(
        Index1D index,
        byte a,
        byte b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void LaneUShortKernel(
        Index1D index,
        ArrayView1D<ushort, Stride1D.Dense> left,
        ArrayView1D<ushort, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        ushort a = left[index];
        ushort b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }

    public static void UniformUShortKernel(
        Index1D index,
        ushort a,
        ushort b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(sbyte)a + 128];
        results[o + Ops.Count + 1] = table[(short)a + 32768];
        results[o + Ops.Count + 2] = table[(sbyte)(byte)a + 128];
    }
}

static class Program
{
    static int total;

    static long Table(long i) => i * 7L + 3;

    static (T[] Left, T[] Right) Pairs<T>(T[] values)
    {
        int n = values.Length * values.Length;
        var left = new T[n];
        var right = new T[n];
        for (int i = 0; i < n; ++i)
        {
            left[i] = values[i / values.Length];
            right[i] = values[i % values.Length];
        }
        return (left, right);
    }

    static void Verify<T>(
        string label,
        T[] left,
        T[] right,
        long[] act,
        Func<T, T, int, long> eval)
    {
        int n = left.Length;
        var wrong = new int[Ops.Stride];
        for (int i = 0; i < n; ++i)
        {
            for (int j = 0; j < Ops.Stride; ++j)
            {
                long exp = eval(left[i], right[i], j);
                long value = act[i * Ops.Stride + j];
                if (value == exp)
                    continue;
                if (wrong[j]++ < 2)
                {
                    Console.WriteLine(
                        $"FAIL {label} {Ops.Names[j]} a={left[i]} b={right[i]} " +
                        $"exp={exp} act={value}");
                }
            }
        }
        for (int j = 0; j < Ops.Stride; ++j)
        {
            if (wrong[j] == 0)
                continue;
            Console.WriteLine($"SUMMARY {label} {Ops.Names[j]} {wrong[j]}/{n}");
            total += wrong[j];
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var tableValues = new int[65536];
        for (int i = 0; i < tableValues.Length; ++i)
            tableValues[i] = (int)Table(i);
        using var table = stream.Allocate1D(tableValues);
        {
            var (l, r) = Pairs<sbyte>(
                [sbyte.MinValue, -127, -56, -1, 0, 1, 100, sbyte.MaxValue]);
            Func<sbyte, sbyte, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((sbyte)a + 128),
                    1 => Table((short)a + 32768),
                    2 => Table((sbyte)(byte)a + 128),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneSByteKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane sbyte", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                sbyte a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformSByteKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform sbyte", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<short>(
                [short.MinValue, -32767, -200, -56, -1, 0, 30000, short.MaxValue]);
            Func<short, short, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((sbyte)a + 128),
                    1 => Table((short)a + 32768),
                    2 => Table((sbyte)(byte)a + 128),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneShortKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane short", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                short a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformShortKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform short", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<int>(
                [int.MinValue, -70000, -35536, -200, -1, 0, 70000, int.MaxValue]);
            Func<int, int, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((sbyte)a + 128),
                    1 => Table((short)a + 32768),
                    2 => Table((sbyte)(byte)a + 128),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneIntKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane int", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                int a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformIntKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform int", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<long>(
                [long.MinValue, -(1L << 40) - 200, -35536, -56, -1, 0,
                (1L << 33) + 200, long.MaxValue]);
            Func<long, long, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((sbyte)a + 128),
                    1 => Table((short)a + 32768),
                    2 => Table((sbyte)(byte)a + 128),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneLongKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane long", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                long a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformLongKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform long", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<byte>(
                [0, 1, 7, 100, 127, 128, 200, byte.MaxValue]);
            Func<byte, byte, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((sbyte)a + 128),
                    1 => Table((short)a + 32768),
                    2 => Table((sbyte)(byte)a + 128),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneByteKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane byte", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                byte a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformByteKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform byte", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<ushort>(
                [0, 1, 200, 30000, 32767, 32768, 40000, ushort.MaxValue]);
            Func<ushort, ushort, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((sbyte)a + 128),
                    1 => Table((short)a + 32768),
                    2 => Table((sbyte)(byte)a + 128),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneUShortKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane ushort", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                ushort a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformUShortKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform ushort", l, r, res.GetAsArray1D(), eval);
        }
        Console.WriteLine($"mismatches {total}");
    }
}

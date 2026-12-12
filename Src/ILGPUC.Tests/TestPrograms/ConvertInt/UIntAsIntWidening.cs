// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UIntAsIntWidening.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: UIntAsIntWidening
// Integers and floats are converted to uint (conv.u4), reinterpreted as int and
// widened (conv.i8), which extends the value with its sign, while widening the
// uint (conv.u8) extends it with zeros. The widened values are also converted to
// ulong and float, divided, shifted and compared. Every operation runs on edge
// values loaded per lane and passed as uniform values, and its result is compared
// with the host's.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Ops
{
    public const int Count = 24;

    public static readonly string[] Names =
    [
        "LongToInt", "LongToUInt", "LongToIntULong", "LongToIntFloat",
        "LongToIntShr", "LongToIntDiv", "LongToIntLt", "LongToIntOfULong",
        "LongToULongUInt", "LongTrunc", "LongToIntNInt", "LongToNIntUInt",
        "ULongToInt", "ULongToUInt", "ULongToIntULong", "ULongToIntFloat",
        "ULongToIntDiv", "ULongToIntLt",
        "FloatToInt", "FloatToUInt", "FloatToIntULong", "FloatToIntShr",
        "UIntHalfToInt", "UIntToInt",
    ];

    public static long Eval(int j, long l, ulong u, float f, uint w) =>
        j switch
        {
            0 => (int)(uint)l,
            1 => (uint)l,
            2 => (long)(ulong)(int)(uint)l,
            3 => (long)(float)(int)(uint)l,
            4 => (long)(int)(uint)l >> 1,
            5 => (long)(int)(uint)l / 3,
            6 => (long)(int)(uint)l < 0 ? 1 : 0,
            7 => (int)(ulong)l,
            8 => (long)(ulong)(uint)l,
            9 => (int)l,
            10 => (nint)(int)(uint)l,
            11 => (nint)(uint)l,
            12 => (int)(uint)u,
            13 => (uint)u,
            14 => (long)(ulong)(int)(uint)u,
            15 => (long)(float)(int)(uint)u,
            16 => (long)(int)(uint)u / 3,
            17 => (long)(int)(uint)u < 0 ? 1 : 0,
            18 => (int)(uint)f,
            19 => (uint)f,
            20 => (long)(ulong)(int)(uint)f,
            21 => (long)(int)(uint)f >> 1,
            22 => (int)(uint)(w * 0.5f),
            23 => (int)w,
            _ => 0,
        };
}

static class Kernels
{
    public static void LaneKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> longs,
        ArrayView1D<ulong, Stride1D.Dense> ulongs,
        ArrayView1D<float, Stride1D.Dense> floats,
        ArrayView1D<uint, Stride1D.Dense> uints,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        long l = longs[index];
        ulong u = ulongs[index];
        float f = floats[index];
        uint w = uints[index];
        int o = index * Ops.Count;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, l, u, f, w);
    }

    public static void UniformKernel(
        Index1D index,
        long l,
        ulong u,
        float f,
        uint w,
        int o,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, l, u, f, w);
    }
}

static class Program
{
    static int total;

    static void Verify(
        string label,
        long[] l,
        ulong[] u,
        float[] f,
        uint[] w,
        long[] act)
    {
        var wrong = new int[Ops.Count];
        for (int i = 0; i < l.Length; ++i)
        {
            for (int j = 0; j < Ops.Count; ++j)
            {
                long exp = Ops.Eval(j, l[i], u[i], f[i], w[i]);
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
            Console.WriteLine($"SUMMARY {label} {Ops.Names[j]} {wrong[j]}/{l.Length}");
            total += wrong[j];
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Floats stay in the range of uint
        long[] l =
        [
            -1L, 0x1FFFFFFF0L, 7L, -2L, long.MinValue, 0x80000000L, 0x7FFFFFFFL,
            -0x80000001L,
        ];
        ulong[] u =
        [
            ulong.MaxValue, 0x80000000UL, 0xFFFFFFFF00000001UL, 0x7FFFFFFFUL, 0UL,
            1UL, 0x180000000UL, 0xFFFFFFF0UL,
        ];
        float[] f =
        [
            3e9f, 2147483648f, 4294967040f, 1.5f, 0f, 2147483520f, 4e9f, 65536.5f,
        ];
        uint[] w =
        [
            0xFFFFFFF0u, 3u, 0x80000001u, 1u, 0xFFFFFFFFu, 0x80000000u, 0x7FFFFFFFu,
            0u,
        ];
        int n = l.Length;

        using var lb = stream.Allocate1D(l);
        using var ub = stream.Allocate1D(u);
        using var fb = stream.Allocate1D(f);
        using var wb = stream.Allocate1D(w);
        using var res = stream.Allocate1D<long>(n * Ops.Count);
        stream.Launch(
            (Index1D)n,
            i => Kernels.LaneKernel(
                i, lb.View, ub.View, fb.View, wb.View, res.View));
        stream.Synchronize();
        Verify("lane", l, u, f, w, res.GetAsArray1D());

        res.MemSetToZero(stream);
        for (int k = 0; k < n; ++k)
        {
            long lk = l[k];
            ulong uk = u[k];
            float fk = f[k];
            uint wk = w[k];
            int o = k * Ops.Count;
            stream.Launch(
                (Index1D)8,
                i => Kernels.UniformKernel(i, lk, uk, fk, wk, o, res.View));
        }
        stream.Synchronize();
        Verify("uniform", l, u, f, w, res.GetAsArray1D());

        Console.WriteLine($"mismatches {total}");
    }
}

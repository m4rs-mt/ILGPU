// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PredicateOperands.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: PredicateOperands
// Conditionals whose condition and arms are compound expressions (conditionals,
// logical and bitwise operators, comparisons of comparisons, casts, negations),
// with uniform and per-lane conditions and arms. Every kernel runs for 16 pairs of
// uniform values p and q over 12 lanes and is compared with the same computation
// in .NET.
// Expected output: one line "<kernel> ok" per kernel.

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // Uniform conditional condition, per-lane arms
    public static int UniformSelectCondition(int a, int p, int q)
    {
        bool c = p > 3 ? q > 0 : q < -5;
        return c ? a + 1 : a - 1;
    }

    // Uniform conditional condition of a uniform select used twice
    public static int UniformSharedSelect(int a, int p, int q)
    {
        bool c = p > 3 ? q > 0 : q < -5;
        int v = c ? p : q;
        return v * a + v;
    }

    // Per-lane condition, uniform compound arms
    public static int PerLaneConditionUniformArms(int a, int p, int q) =>
        a > 0 ? (p > 3 ? q : -q) : p * q - 1;

    // Per-lane conditional condition of a select used twice
    public static int PerLaneSharedSelect(int a, int p, int q)
    {
        bool c = a > 0 ? q > 0 : a < -5;
        int v = c ? p + q : p - q;
        return v * v - v;
    }

    // Uniform logical condition, mixed arms
    public static int LogicCondition(int a, int p, int q)
    {
        bool c = (p > 0 && q < 0) || p == q;
        return c ? ~p : -q + a;
    }

    // Bitwise condition of uniform and per-lane comparisons
    public static int BitwiseCondition(int a, int p, int q) =>
        ((p > 0) | (q > 0)) ^ (a > 0) ? ~p : -q;

    // Comparisons of comparisons as conditions
    public static int CompareOfCompares(int a, int p, int q)
    {
        int v = (p > 0) == (q > 0) ? p ^ q : p & q;
        return (a > 0) != (p > 0) ? v : -v;
    }

    // Casts in the condition and the arms
    public static int CastArms(int a, int p, int q) =>
        (long)p * q > 10 ? (byte)(p + q + a) : (short)(q * 1000 - a);

    // Conditionals in both arms
    public static int NestedArms(int a, int p, int q) =>
        a > 0 ? (p > 0 ? 1 : 2) : (q > 0 ? (a > -5 ? 3 : 4) : 5);

    // Negated uniform conditional condition, per-lane arms
    public static int NotSelectCondition(int a, int p, int q) =>
        !(p > 3 ? q > 0 : q < -5) ? a : -a;

    // Per-lane conditional condition used once
    public static int PerLaneSelectCondition(int a, int p, int q) =>
        (p > 3 ? a > 0 : q > a) ? 7 : 8;

    // Uniform conditional condition, uniform arms, used by per-lane values
    public static int UniformSelectArms(int a, int p, int q)
    {
        int v = (p > 3 ? q > 0 : q < -5) ? (q > 0 ? p : -p) : p - q;
        return v + a * v;
    }

    // Floating-point operands
    public static int FloatOperands(int a, int p, int q) =>
        (int)((float)p / 2 > q ? (float)a * 0.5f + p : -(float)q - a);

    // 64-bit uniform select used twice
    public static int LongSharedSelect(int a, int p, int q)
    {
        long v = p > q ? (long)p << 33 : (long)q * -3;
        return (int)(v >> 32) + (int)v + a;
    }

    // Boolean select of a conditional condition
    public static int BoolSelect(int a, int p, int q)
    {
        bool b = (p > 3 ? q > 0 : q < -5) ? a > 0 : p > a;
        return b ? 1 : 0;
    }

    public static void UniformSelectConditionKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = UniformSelectCondition(a[index], p, q);

    public static void UniformSharedSelectKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = UniformSharedSelect(a[index], p, q);

    public static void PerLaneConditionUniformArmsKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = PerLaneConditionUniformArms(a[index], p, q);

    public static void PerLaneSharedSelectKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = PerLaneSharedSelect(a[index], p, q);

    public static void LogicConditionKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = LogicCondition(a[index], p, q);

    public static void BitwiseConditionKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = BitwiseCondition(a[index], p, q);

    public static void CompareOfComparesKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = CompareOfCompares(a[index], p, q);

    public static void CastArmsKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = CastArms(a[index], p, q);

    public static void NestedArmsKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = NestedArms(a[index], p, q);

    public static void NotSelectConditionKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = NotSelectCondition(a[index], p, q);

    public static void PerLaneSelectConditionKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = PerLaneSelectCondition(a[index], p, q);

    public static void UniformSelectArmsKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = UniformSelectArms(a[index], p, q);

    public static void FloatOperandsKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = FloatOperands(a[index], p, q);

    public static void LongSharedSelectKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = LongSharedSelect(a[index], p, q);

    public static void BoolSelectKernel(Index1D index, ArrayView1D<int, Stride1D.Dense> a, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = BoolSelect(a[index], p, q);

    // A view selected by a uniform conditional condition, then per lane
    public static void ViewSelectKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> a,
        ArrayView1D<int, Stride1D.Dense> b,
        ArrayView1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        var source = (p > 3 ? q > 0 : q < -5) ? a : b;
        var lane = a[index] > 1 ? source : b;
        output[index] = lane[index];
    }

    public static int ViewSelect(int a, int b, int p, int q)
    {
        bool c = p > 3 ? q > 0 : q < -5;
        return a > 1 ? (c ? a : b) : b;
    }
}

static class Program
{
    static readonly string[] Names = ["UniformSelectCondition", "UniformSharedSelect", "PerLaneConditionUniformArms", "PerLaneSharedSelect", "LogicCondition", "BitwiseCondition", "CompareOfCompares", "CastArms", "NestedArms", "NotSelectCondition", "PerLaneSelectCondition", "UniformSelectArms", "FloatOperands", "LongSharedSelect", "BoolSelect", "ViewSelect"];
    static readonly int[] Ps = [-9, 2, 4, 9];
    static readonly int[] Qs = [-9, -6, 0, 9];
    static readonly int[] Lanes = [-7, -5, -1, 0, 1, 2, 3, 6, 9, -6, 4, 5];

    static void Launch(
        AcceleratorStream stream,
        int kernel,
        MemoryBuffer1D<int, Stride1D.Dense> a,
        MemoryBuffer1D<int, Stride1D.Dense> b,
        MemoryBuffer1D<int, Stride1D.Dense> output,
        int p,
        int q)
    {
        var n = (Index1D)Lanes.Length;
        switch (kernel)
        {
            case 0:
                stream.Launch(n, index => Kernels.UniformSelectConditionKernel(index, a.View, output.View, p, q));
                break;
            case 1:
                stream.Launch(n, index => Kernels.UniformSharedSelectKernel(index, a.View, output.View, p, q));
                break;
            case 2:
                stream.Launch(n, index => Kernels.PerLaneConditionUniformArmsKernel(index, a.View, output.View, p, q));
                break;
            case 3:
                stream.Launch(n, index => Kernels.PerLaneSharedSelectKernel(index, a.View, output.View, p, q));
                break;
            case 4:
                stream.Launch(n, index => Kernels.LogicConditionKernel(index, a.View, output.View, p, q));
                break;
            case 5:
                stream.Launch(n, index => Kernels.BitwiseConditionKernel(index, a.View, output.View, p, q));
                break;
            case 6:
                stream.Launch(n, index => Kernels.CompareOfComparesKernel(index, a.View, output.View, p, q));
                break;
            case 7:
                stream.Launch(n, index => Kernels.CastArmsKernel(index, a.View, output.View, p, q));
                break;
            case 8:
                stream.Launch(n, index => Kernels.NestedArmsKernel(index, a.View, output.View, p, q));
                break;
            case 9:
                stream.Launch(n, index => Kernels.NotSelectConditionKernel(index, a.View, output.View, p, q));
                break;
            case 10:
                stream.Launch(n, index => Kernels.PerLaneSelectConditionKernel(index, a.View, output.View, p, q));
                break;
            case 11:
                stream.Launch(n, index => Kernels.UniformSelectArmsKernel(index, a.View, output.View, p, q));
                break;
            case 12:
                stream.Launch(n, index => Kernels.FloatOperandsKernel(index, a.View, output.View, p, q));
                break;
            case 13:
                stream.Launch(n, index => Kernels.LongSharedSelectKernel(index, a.View, output.View, p, q));
                break;
            case 14:
                stream.Launch(n, index => Kernels.BoolSelectKernel(index, a.View, output.View, p, q));
                break;
            default:
                stream.Launch(n, index => Kernels.ViewSelectKernel(index, a.View, b.View, output.View, p, q));
                break;
        }
        stream.Synchronize();
    }

    static int Host(int kernel, int x, int y, int p, int q) =>
        kernel switch
        {
            0 => Kernels.UniformSelectCondition(x, p, q),
            1 => Kernels.UniformSharedSelect(x, p, q),
            2 => Kernels.PerLaneConditionUniformArms(x, p, q),
            3 => Kernels.PerLaneSharedSelect(x, p, q),
            4 => Kernels.LogicCondition(x, p, q),
            5 => Kernels.BitwiseCondition(x, p, q),
            6 => Kernels.CompareOfCompares(x, p, q),
            7 => Kernels.CastArms(x, p, q),
            8 => Kernels.NestedArms(x, p, q),
            9 => Kernels.NotSelectCondition(x, p, q),
            10 => Kernels.PerLaneSelectCondition(x, p, q),
            11 => Kernels.UniformSelectArms(x, p, q),
            12 => Kernels.FloatOperands(x, p, q),
            13 => Kernels.LongSharedSelect(x, p, q),
            14 => Kernels.BoolSelect(x, p, q),
            _ => Kernels.ViewSelect(x, y, p, q),
        };

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var others = new int[Lanes.Length];
        for (int i = 0; i < others.Length; ++i)
            others[i] = 100 + i;
        using var a = stream.Allocate1D(Lanes);
        using var b = stream.Allocate1D(others);
        using var output = stream.Allocate1D<int>(Lanes.Length);

        for (int kernel = 0; kernel < Names.Length; ++kernel)
        {
            var mismatch = "ok";
            foreach (var p in Ps)
            {
                foreach (var q in Qs)
                {
                    Launch(stream, kernel, a, b, output, p, q);
                    var actual = output.GetAsArray1D();
                    for (int i = 0; i < Lanes.Length && mismatch == "ok"; ++i)
                    {
                        var expected = Host(kernel, Lanes[i], others[i], p, q);
                        if (actual[i] != expected)
                            mismatch = $"p={p} q={q} a={Lanes[i]}: {actual[i]} != {expected}";
                    }
                }
            }
            Console.WriteLine($"{Names[kernel]} {mismatch}");
        }
    }
}

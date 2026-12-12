// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedSmallIntegers.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SignedSmallIntegers
// Sign-sensitive operations on sbyte and short values, with int as a control,
// on per-lane and on uniform values. Every operation of Ops.Eval runs on all
// pairs of edge values, including MinValue, -1, 0 and MaxValue, and its result
// is compared with the host's; results the host throws for are skipped. Abs of
// the minimum value of sbyte and short wraps around, like on the host. The
// host throws for Math.Abs and XMath.Abs of int.MinValue, whose results the test
// skips.
// On CUDA the short Neg of short.MinValue is skipped: ptxas of CUDA 13.0.88
// drops the 16-bit wrap of cvt.s64.s16 of neg.s16 and returns 32768 instead
// of -32768 from correct PTX (a toolchain bug, not a compiler one).
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Ops
{
    public const int Count = 29;

    public static readonly string[] Names =
    [
        "XAbs",
        "XAbsGuarded",
        "MathAbs",
        "XMin",
        "XMax",
        "XSign",
        "XClamp",
        "XCopySign",
        "MathMin",
        "MathMax",
        "MathSign",
        "MathClamp",
        "Div",
        "Rem",
        "DivConst",
        "RemConst",
        "Shr",
        "ShrSign",
        "Less",
        "GreaterEqual",
        "GreaterConst",
        "ToLong",
        "ToFloat",
        "FromFloat",
        "NarrowAdd",
        "NarrowMul",
        "Neg",
        "Not",
        "Select",
    ];

    public static long Eval(int j, sbyte a, sbyte b) => j switch
    {
        0 => XMath.Abs(a),
        1 => a == sbyte.MinValue ? 0 : XMath.Abs(a),
        2 => Math.Abs(a),
        3 => XMath.Min(a, b),
        4 => XMath.Max(a, b),
        5 => XMath.Sign(a),
        6 => XMath.Clamp(a, XMath.Min(b, (sbyte)(b >> 1)), XMath.Max(b, (sbyte)(b >> 1))),
        7 => XMath.CopySign(a, b),
        8 => Math.Min(a, b),
        9 => Math.Max(a, b),
        10 => Math.Sign(a),
        11 => Math.Clamp(a, Math.Min(b, (sbyte)(b >> 1)), Math.Max(b, (sbyte)(b >> 1))),
        12 => (b == 0) ? 0 : a / b,
        13 => (b == 0) ? 0 : a % b,
        14 => a / -2,
        15 => a % 3,
        16 => a >> (b & 7),
        17 => a >> 7,
        18 => a < b ? 1 : 0,
        19 => a >= b ? 1 : 0,
        20 => a > (sbyte)(-2) ? 1 : 0,
        21 => (long)a,
        22 => (long)(float)a,
        23 => (sbyte)((float)a / 2.0f),
        24 => (sbyte)(a + b),
        25 => (sbyte)(a * b),
        26 => (sbyte)(-a),
        27 => (sbyte)~a,
        28 => a < b ? a : b,
        _ => 0,
    };

    public static long Eval(int j, short a, short b) => j switch
    {
        0 => XMath.Abs(a),
        1 => a == short.MinValue ? 0 : XMath.Abs(a),
        2 => Math.Abs(a),
        3 => XMath.Min(a, b),
        4 => XMath.Max(a, b),
        5 => XMath.Sign(a),
        6 => XMath.Clamp(a, XMath.Min(b, (short)(b >> 1)), XMath.Max(b, (short)(b >> 1))),
        7 => XMath.CopySign(a, b),
        8 => Math.Min(a, b),
        9 => Math.Max(a, b),
        10 => Math.Sign(a),
        11 => Math.Clamp(a, Math.Min(b, (short)(b >> 1)), Math.Max(b, (short)(b >> 1))),
        12 => (b == 0) ? 0 : a / b,
        13 => (b == 0) ? 0 : a % b,
        14 => a / -2,
        15 => a % 3,
        16 => a >> (b & 7),
        17 => a >> 15,
        18 => a < b ? 1 : 0,
        19 => a >= b ? 1 : 0,
        20 => a > (short)(-2) ? 1 : 0,
        21 => (long)a,
        22 => (long)(float)a,
        23 => (short)((float)a / 2.0f),
        24 => (short)(a + b),
        25 => (short)(a * b),
        26 => (short)(-a),
        27 => (short)~a,
        28 => a < b ? a : b,
        _ => 0,
    };

    public static long Eval(int j, int a, int b) => j switch
    {
        0 => XMath.Abs(a),
        1 => a == int.MinValue ? 0 : XMath.Abs(a),
        2 => Math.Abs(a),
        3 => XMath.Min(a, b),
        4 => XMath.Max(a, b),
        5 => XMath.Sign(a),
        6 => XMath.Clamp(a, XMath.Min(b, b >> 1), XMath.Max(b, b >> 1)),
        7 => XMath.CopySign(a, b),
        8 => Math.Min(a, b),
        9 => Math.Max(a, b),
        10 => Math.Sign(a),
        11 => Math.Clamp(a, Math.Min(b, b >> 1), Math.Max(b, b >> 1)),
        12 => (b == 0 || (a == int.MinValue && b == -1)) ? 0 : a / b,
        13 => (b == 0 || (a == int.MinValue && b == -1)) ? 0 : a % b,
        14 => a / -2,
        15 => a % 3,
        16 => a >> (b & 7),
        17 => a >> 31,
        18 => a < b ? 1 : 0,
        19 => a >= b ? 1 : 0,
        20 => a > -2 ? 1 : 0,
        21 => (long)a,
        22 => (long)(float)a,
        23 => (int)((float)a / 2.0f),
        24 => a + b,
        25 => a * b,
        26 => -a,
        27 => ~a,
        28 => a < b ? a : b,
        _ => 0,
    };
}

static class Kernels
{
    public static void LaneSByteKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> left,
        ArrayView1D<sbyte, Stride1D.Dense> right,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        sbyte a = left[index];
        sbyte b = right[index];
        for (int j = 0; j < Ops.Count; ++j)
            results[index * Ops.Count + j] = Ops.Eval(j, a, b);
    }

    public static void UniformSByteKernel(
        Index1D index,
        sbyte a,
        sbyte b,
        int offset,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[offset + j] = Ops.Eval(j, a, b);
    }

    public static void LaneShortKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> left,
        ArrayView1D<short, Stride1D.Dense> right,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        short a = left[index];
        short b = right[index];
        for (int j = 0; j < Ops.Count; ++j)
            results[index * Ops.Count + j] = Ops.Eval(j, a, b);
    }

    public static void UniformShortKernel(
        Index1D index,
        short a,
        short b,
        int offset,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[offset + j] = Ops.Eval(j, a, b);
    }

    public static void LaneIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> left,
        ArrayView1D<int, Stride1D.Dense> right,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        int a = left[index];
        int b = right[index];
        for (int j = 0; j < Ops.Count; ++j)
            results[index * Ops.Count + j] = Ops.Eval(j, a, b);
    }

    public static void UniformIntKernel(
        Index1D index,
        int a,
        int b,
        int offset,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[offset + j] = Ops.Eval(j, a, b);
    }
}

static class Program
{
    static int total;

    // Set on CUDA, see the header: the short Neg of short.MinValue is not checked
    static bool skipShortMinNeg;

    static readonly int NegIndex = Array.IndexOf(Ops.Names, "Neg");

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
        int count = Ops.Count;
        var wrong = new int[count];
        var skipped = new int[count];
        int toolchainSkips = 0;
        for (int i = 0; i < n; ++i)
        {
            for (int j = 0; j < count; ++j)
            {
                if (skipShortMinNeg && j == NegIndex &&
                    left[i] is short minValue && minValue == short.MinValue)
                {
                    ++skipped[j];
                    ++toolchainSkips;
                    continue;
                }
                long exp;
                try
                {
                    exp = eval(left[i], right[i], j);
                }
                catch (OverflowException)
                {
                    ++skipped[j];
                    continue;
                }
                if (act[i * count + j] == exp)
                    continue;
                if (wrong[j]++ < 3)
                {
                    Console.WriteLine(
                        $"FAIL {label} {Ops.Names[j]} a={left[i]} b={right[i]} " +
                        $"exp={exp} act={act[i * count + j]}");
                }
            }
        }
        if (toolchainSkips > 0)
        {
            // Not part of the checked output: records the skip, see the header
            Console.Error.WriteLine(
                $"SKIPPED {label} Neg of short.MinValue {toolchainSkips}x " +
                "(ptxas of CUDA 13.0.88 drops the 16-bit wrap)");
        }
        for (int j = 0; j < count; ++j)
        {
            if (wrong[j] == 0)
                continue;
            Console.WriteLine(
                $"SUMMARY {label} {Ops.Names[j]} {wrong[j]}/{n - skipped[j]}");
            total += wrong[j];
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        skipShortMinNeg = accelerator.AcceleratorType == AcceleratorType.Cuda;

        {
            var (sbytesL, sbytesR) = Pairs<sbyte>(
                [sbyte.MinValue, -127, -3, -1, 0, 1, 5, sbyte.MaxValue]);
            using var l = stream.Allocate1D(sbytesL);
            using var r = stream.Allocate1D(sbytesR);
            using var res = stream.Allocate1D<long>(sbytesL.Length * Ops.Count);
            stream.Launch(
                (Index1D)sbytesL.Length,
                i => Kernels.LaneSByteKernel(i, l.View, r.View, res.View));
            stream.Synchronize();
            Verify("lane sbyte", sbytesL, sbytesR, res.GetAsArray1D(),
                (a, b, j) => Ops.Eval(j, a, b));
            res.MemSetToZero(stream);
            for (int k = 0; k < sbytesL.Length; ++k)
            {
                sbyte a = sbytesL[k], b = sbytesR[k];
                int offset = k * Ops.Count;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformSByteKernel(i, a, b, offset, res.View));
            }
            stream.Synchronize();
            Verify("uniform sbyte", sbytesL, sbytesR, res.GetAsArray1D(),
                (a, b, j) => Ops.Eval(j, a, b));
        }
        {
            var (shortsL, shortsR) = Pairs<short>(
                [short.MinValue, -32767, -300, -1, 0, 1, 200, short.MaxValue]);
            using var l = stream.Allocate1D(shortsL);
            using var r = stream.Allocate1D(shortsR);
            using var res = stream.Allocate1D<long>(shortsL.Length * Ops.Count);
            stream.Launch(
                (Index1D)shortsL.Length,
                i => Kernels.LaneShortKernel(i, l.View, r.View, res.View));
            stream.Synchronize();
            Verify("lane short", shortsL, shortsR, res.GetAsArray1D(),
                (a, b, j) => Ops.Eval(j, a, b));
            res.MemSetToZero(stream);
            for (int k = 0; k < shortsL.Length; ++k)
            {
                short a = shortsL[k], b = shortsR[k];
                int offset = k * Ops.Count;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformShortKernel(i, a, b, offset, res.View));
            }
            stream.Synchronize();
            Verify("uniform short", shortsL, shortsR, res.GetAsArray1D(),
                (a, b, j) => Ops.Eval(j, a, b));
        }
        {
            var (intsL, intsR) = Pairs<int>(
                [int.MinValue, -70000, -3, -1, 0, 1, 70000, int.MaxValue]);
            using var l = stream.Allocate1D(intsL);
            using var r = stream.Allocate1D(intsR);
            using var res = stream.Allocate1D<long>(intsL.Length * Ops.Count);
            stream.Launch(
                (Index1D)intsL.Length,
                i => Kernels.LaneIntKernel(i, l.View, r.View, res.View));
            stream.Synchronize();
            Verify("lane int", intsL, intsR, res.GetAsArray1D(),
                (a, b, j) => Ops.Eval(j, a, b));
            res.MemSetToZero(stream);
            for (int k = 0; k < intsL.Length; ++k)
            {
                int a = intsL[k], b = intsR[k];
                int offset = k * Ops.Count;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformIntKernel(i, a, b, offset, res.View));
            }
            stream.Synchronize();
            Verify("uniform int", intsL, intsR, res.GetAsArray1D(),
                (a, b, j) => Ops.Eval(j, a, b));
        }
        Console.WriteLine($"mismatches {total}");
    }
}

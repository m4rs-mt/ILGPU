// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnaryOfConditional.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: UnaryOfConditional
// Negations, complements, logical negations, reciprocals, square roots and
// multiply-adds of uniform conditionals, such as -(p > 3 ? p : 7), on bool, int,
// long, sbyte, short, float and Half values, compared with the host's results
// for values of p on both sides of the condition. Every kernel computes one
// expression, so that each conditional has a single use and is emitted inline.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Ops
{
    public static int NegInt(int p) => -(p > 3 ? p : 7);
    public static int NotInt(int p) => ~(p > 3 ? p : 7);
    public static int NegLiterals(int p) => -(p > 3 ? -1 : -2);
    public static int NotBool(int p, int q, int i) =>
        !(p > 3 ? q > 0 : q < -5) ^ (i > 2) ? 1 : 0;
    public static long NegLong(long p) => -(p > 3 ? p : 7L);
    public static long NotLong(long p) => ~(p > 3 ? p : -7L);
    public static sbyte NegSByte(sbyte p) => (sbyte)-(p > 3 ? p : (sbyte)-7);
    public static short NotShort(short p) => (short)~(p > 3 ? p : (short)-7);
    public static float NegFloat(float p) => -(p > 3.0f ? p : 7.5f);
    public static float RcpFloat(float p) => XMath.Rcp(p > 3.0f ? p : 0.5f);
    public static Half NegHalf(Half p) => -(p > (Half)3 ? p : (Half)7.5f);
    public static Half SqrtHalf(Half p) => XMath.Sqrt(p > (Half)3 ? p : (Half)2.25f);
    public static float FmaFloat(float p, int i) =>
        MathF.FusedMultiplyAdd(p > 3.0f ? p : 2.0f, i, p > 5.0f ? 1.0f : 0.5f);
    public static Half FmaHalf(Half p, int i) => Half.FusedMultiplyAdd(
        p > (Half)3 ? p : (Half)2, (Half)i, p > (Half)5 ? (Half)1 : (Half)0.5f);
}

static class Kernels
{
    public static void NegIntKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, int p) =>
        output[index] = Ops.NegInt(p);

    public static void NotIntKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, int p) =>
        output[index] = Ops.NotInt(p);

    public static void NegLiteralsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, int p) =>
        output[index] = Ops.NegLiterals(p);

    public static void NotBoolKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, int p, int q) =>
        output[index] = Ops.NotBool(p, q, index.X);

    public static void NegLongKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, long p) =>
        output[index] = Ops.NegLong(p);

    public static void NotLongKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, long p) =>
        output[index] = Ops.NotLong(p);

    public static void NegSByteKernel(
        Index1D index, ArrayView1D<sbyte, Stride1D.Dense> output, sbyte p) =>
        output[index] = Ops.NegSByte(p);

    public static void NotShortKernel(
        Index1D index, ArrayView1D<short, Stride1D.Dense> output, short p) =>
        output[index] = Ops.NotShort(p);

    public static void NegFloatKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> output, float p) =>
        output[index] = Ops.NegFloat(p);

    public static void RcpFloatKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> output, float p) =>
        output[index] = Ops.RcpFloat(p);

    public static void NegHalfKernel(
        Index1D index, ArrayView1D<Half, Stride1D.Dense> output, Half p) =>
        output[index] = Ops.NegHalf(p);

    public static void SqrtHalfKernel(
        Index1D index, ArrayView1D<Half, Stride1D.Dense> output, Half p) =>
        output[index] = Ops.SqrtHalf(p);

    public static void FmaFloatKernel(
        Index1D index, ArrayView1D<float, Stride1D.Dense> output, float p) =>
        output[index] = Ops.FmaFloat(p, index.X);

    public static void FmaHalfKernel(
        Index1D index, ArrayView1D<Half, Stride1D.Dense> output, Half p) =>
        output[index] = Ops.FmaHalf(p, index.X);
}

static class Program
{
    const int Lanes = 8;
    static int total;

    static void Check<T>(string name, object p, T[] actual, T expected)
        where T : IEquatable<T>
    {
        foreach (var value in actual)
        {
            if (value.Equals(expected))
                continue;
            ++total;
            Console.WriteLine($"{name}({p}): {value}, expected {expected}");
            return;
        }
    }

    static void CheckLanes<T>(string name, object p, T[] actual, Func<int, T> expected)
        where T : IEquatable<T>
    {
        for (int i = 0; i < actual.Length; ++i)
        {
            if (actual[i].Equals(expected(i)))
                continue;
            ++total;
            Console.WriteLine($"{name}({p})[{i}]: {actual[i]}, expected {expected(i)}");
            return;
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var ints = stream.Allocate1D<int>(Lanes);
        using var longs = stream.Allocate1D<long>(Lanes);
        using var sbytes = stream.Allocate1D<sbyte>(Lanes);
        using var shorts = stream.Allocate1D<short>(Lanes);
        using var floats = stream.Allocate1D<float>(Lanes);
        using var halfs = stream.Allocate1D<Half>(Lanes);

        foreach (int p in new[] { -9, 0, 3, 4, 9 })
        {
            ints.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.NegIntKernel(i, ints.View, p));
            stream.Synchronize();
            Check("NegInt", p, ints.GetAsArray1D(), Ops.NegInt(p));
            ints.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.NotIntKernel(i, ints.View, p));
            stream.Synchronize();
            Check("NotInt", p, ints.GetAsArray1D(), Ops.NotInt(p));
            ints.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.NegLiteralsKernel(i, ints.View, p));
            stream.Synchronize();
            Check("NegLiterals", p, ints.GetAsArray1D(), Ops.NegLiterals(p));
            foreach (int q in new[] { -9, 0, 9 })
            {
                ints.MemSetToZero(stream);
                stream.Launch(
                    (Index1D)Lanes, i => Kernels.NotBoolKernel(i, ints.View, p, q));
                stream.Synchronize();
                CheckLanes($"NotBool({q})", p, ints.GetAsArray1D(),
                    i => Ops.NotBool(p, q, i));
            }
            long l = p * 0x100000000L + p;
            longs.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.NegLongKernel(i, longs.View, l));
            stream.Synchronize();
            Check("NegLong", l, longs.GetAsArray1D(), Ops.NegLong(l));
            longs.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.NotLongKernel(i, longs.View, l));
            stream.Synchronize();
            Check("NotLong", l, longs.GetAsArray1D(), Ops.NotLong(l));
            var s = (sbyte)p;
            sbytes.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.NegSByteKernel(i, sbytes.View, s));
            stream.Synchronize();
            Check("NegSByte", s, sbytes.GetAsArray1D(), Ops.NegSByte(s));
            var sh = (short)(p * 1000);
            shorts.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.NotShortKernel(i, shorts.View, sh));
            stream.Synchronize();
            Check("NotShort", sh, shorts.GetAsArray1D(), Ops.NotShort(sh));
            float f = p + 0.25f;
            floats.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.NegFloatKernel(i, floats.View, f));
            stream.Synchronize();
            Check("NegFloat", f, floats.GetAsArray1D(), Ops.NegFloat(f));
            floats.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.RcpFloatKernel(i, floats.View, f));
            stream.Synchronize();
            Check("RcpFloat", f, floats.GetAsArray1D(), Ops.RcpFloat(f));
            var h = (Half)(p + 0.5f);
            halfs.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.NegHalfKernel(i, halfs.View, h));
            stream.Synchronize();
            Check("NegHalf", h, halfs.GetAsArray1D(), Ops.NegHalf(h));
            var hp = (Half)Math.Abs(p + 0.5f);
            halfs.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.SqrtHalfKernel(i, halfs.View, hp));
            stream.Synchronize();
            Check("SqrtHalf", hp, halfs.GetAsArray1D(), Ops.SqrtHalf(hp));
            floats.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.FmaFloatKernel(i, floats.View, f));
            stream.Synchronize();
            CheckLanes("FmaFloat", f, floats.GetAsArray1D(), i => Ops.FmaFloat(f, i));
            halfs.MemSetToZero(stream);
            stream.Launch(
                (Index1D)Lanes, i => Kernels.FmaHalfKernel(i, halfs.View, h));
            stream.Synchronize();
            CheckLanes("FmaHalf", h, halfs.GetAsArray1D(), i => Ops.FmaHalf(h, i));
        }
        Console.WriteLine($"mismatches {total}");
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NestedParameterFields.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: NestedParameterFields
// Kernels read the leaf fields of struct parameters that consist of nested structures
// several levels deep, from 8 longs (64 bytes) up to 256 longs and 512 ints (2 KB), and
// write them to the output. One structure nests 8 longs, then 8 of these, then 4 of
// these; the other one is built as nested halves, 9 levels deep. The kernels also
// copy the nested structures to locals, pass them to calls and take references to
// them. The structures are filled with 0, 1, 2, ... in memory order, so that the leaf
// field at flat position p holds p. The kernels write the values that the loads of
// the leaf fields have to find.
// Expected output: one line per kernel.

using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;

struct Longs64 { public long A, B, C, D, E, F, G, H; }
struct Longs512 { public Longs64 A, B, C, D, E, F, G, H; }
struct Longs2048 { public Longs512 A, B, C, D; }

struct Ints2 { public int A, B; }
struct Ints4 { public Ints2 A, B; }
struct Ints8 { public Ints4 A, B; }
struct Ints16 { public Ints8 A, B; }
struct Ints32 { public Ints16 A, B; }
struct Ints64 { public Ints32 A, B; }
struct Ints128 { public Ints64 A, B; }
struct Ints256 { public Ints128 A, B; }
struct Ints512 { public Ints256 A, B; }

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Sum8(Longs64 v) => v.A + v.H;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Sum64(in Longs512 v) => v.B.C + v.H.H;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Increment(ref Longs64 v)
    {
        v.C += 1;
        return v.C;
    }

    public static void SmallKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs64 value) =>
        output[index] = value.A + value.D * 10 + value.H * 100 + index;

    public static void MediumKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs512 value) =>
        output[index] = value.A.A + value.C.D * 10 + value.H.H * 100 + index;

    public static void LargeKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs2048 value)
    {
        output[index * 4] = value.A.A.A + index;
        output[index * 4 + 1] = value.C.D.E;
        output[index * 4 + 2] = value.D.H.H;
        output[index * 4 + 3] = value.B.G.F + value.D.A.C;
    }

    public static void HelperKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> output, Longs2048 value)
    {
        Longs2048 local = value;
        local.C.D.E = 1000 + index;
        long a = Sum8(value.D.B);
        long b = Sum64(value.C);
        long c = Increment(ref local.C.D);
        Longs512 mid = local.C;
        output[index * 4] = a;
        output[index * 4 + 1] = b;
        output[index * 4 + 2] = c;
        output[index * 4 + 3] = mid.D.E + local.C.D.E + value.C.D.E;
    }

    public static void HalvesKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output, Ints512 value)
    {
        output[index * 4] = value.A.A.A.A.A.A.A.A.A + index;
        output[index * 4 + 1] = value.B.B.B.B.B.B.B.B.B;
        output[index * 4 + 2] = value.A.B.A.B.A.B.A.B.A;
        Ints16 inner = value.B.A.B.A.B;
        output[index * 4 + 3] = inner.A.A.A.B + inner.B.B.B.A;
    }
}

static class Program
{
    const int Count = 3;

    static T Filled<T>() where T : unmanaged
    {
        var value = default(T);
        var longs = MemoryMarshal.Cast<T, long>(MemoryMarshal.CreateSpan(ref value, 1));
        for (int i = 0; i < longs.Length; ++i)
            longs[i] = i;
        return value;
    }

    static Ints512 FilledInts()
    {
        var value = default(Ints512);
        var ints = MemoryMarshal.Cast<Ints512, int>(
            MemoryMarshal.CreateSpan(ref value, 1));
        for (int i = 0; i < ints.Length; ++i)
            ints[i] = i;
        return value;
    }

    // The flat position of a leaf field that is 3 levels below a Longs512
    static long At(int a, int b, int c) => a * 64 + b * 8 + c;

    static void Report(string name, long[] actual, long[] expected) =>
        Console.WriteLine(actual.AsSpan().SequenceEqual(expected)
            ? $"{name} ok"
            : $"{name} mismatch: {string.Join(",", actual)} " +
                $"expected {string.Join(",", expected)}");

    static long[] Expected(int values, Func<int, int, long> get)
    {
        var expected = new long[Count * values];
        for (int i = 0; i < Count; ++i)
            for (int j = 0; j < values; ++j)
                expected[i * values + j] = get(i, j);
        return expected;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var small = Filled<Longs64>();
        using (var buffer = stream.Allocate1D<long>(Count))
        {
            stream.Launch(
                (Index1D)Count,
                index => Kernels.SmallKernel(index, buffer.View, small));
            stream.Synchronize();
            Report(
                "small",
                buffer.GetAsArray1D(),
                Expected(1, (i, _) => 0 + 3 * 10 + 7 * 100 + i));
        }

        var medium = Filled<Longs512>();
        using (var buffer = stream.Allocate1D<long>(Count))
        {
            stream.Launch(
                (Index1D)Count,
                index => Kernels.MediumKernel(index, buffer.View, medium));
            stream.Synchronize();
            Report("medium", buffer.GetAsArray1D(),
                Expected(1, (i, _) => 0 + At(0, 2, 3) * 10 + At(0, 7, 7) * 100 + i));
        }

        var large = Filled<Longs2048>();
        using (var buffer = stream.Allocate1D<long>(Count * 4))
        {
            stream.Launch(
                (Index1D)Count,
                index => Kernels.LargeKernel(index, buffer.View, large));
            stream.Synchronize();
            Report("large", buffer.GetAsArray1D(), Expected(4, (i, j) => j switch
            {
                0 => At(0, 0, 0) + i,
                1 => At(2, 3, 4),
                2 => At(3, 7, 7),
                _ => At(1, 6, 5) + At(3, 0, 2),
            }));
        }

        using (var buffer = stream.Allocate1D<long>(Count * 4))
        {
            stream.Launch(
                (Index1D)Count,
                index => Kernels.HelperKernel(index, buffer.View, large));
            stream.Synchronize();
            Report("helper", buffer.GetAsArray1D(), Expected(4, (i, j) => j switch
            {
                0 => At(3, 1, 0) + At(3, 1, 7),
                1 => At(2, 1, 2) + At(2, 7, 7),
                2 => At(2, 3, 2) + 1,
                _ => 2 * (1000 + i) + At(2, 3, 4),
            }));
        }

        var halves = FilledInts();
        using (var buffer = stream.Allocate1D<int>(Count * 4))
        {
            stream.Launch(
                (Index1D)Count,
                index => Kernels.HalvesKernel(index, buffer.View, halves));
            stream.Synchronize();
            Report("halves", Array.ConvertAll(buffer.GetAsArray1D(), v => (long)v),
                Expected(4, (i, j) => j switch
                {
                    0 => 0 + i,
                    1 => 511,
                    2 => 0b010101010,
                    _ => (0b10101 * 16 + 1) + (0b10101 * 16 + 14),
                }));
        }
    }
}

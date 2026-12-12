// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicLocalOperations.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: AtomicLocalOperations
// Every atomic operation (add, exchange, compare-exchange with a matching and a
// failing comparison, min, max, and, or, xor) on a single element of local
// memory private to every thread, for 32-bit and 64-bit signed integers,
// unsigned integers, where min and max compare as unsigned, and floats. The
// int kernel adds 100 per thread to the initial value; every operation returns
// the old value, which is printed in order, followed by the final value of the
// element. A fifth kernel applies atomics to the element of local memory that a
// reference selects, and to an element that a helper method takes by reference. The
// float kernel also compares NaN and the negative zero by their bits, and a last
// kernel adds past the maximum of int and long, which wraps around.
// Expected output: per thread, the old values and the final value.

using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void IntKernel(Index1D index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var local = Group.GetLocalMemoryPerThread<int>(1);
        local[0] = 12 + 100 * index.X;
        int o = index.X * 10;
        output[o] = Atomic.Add(ref local[0], 5);
        output[o + 1] = Atomic.Exchange(ref local[0], 40);
        output[o + 2] = Atomic.CompareExchange(ref local[0], 40, 7);
        output[o + 3] = Atomic.CompareExchange(ref local[0], 99, 8);
        output[o + 4] = Atomic.Min(ref local[0], 3);
        output[o + 5] = Atomic.Max(ref local[0], 20);
        output[o + 6] = Atomic.And(ref local[0], 12);
        output[o + 7] = Atomic.Or(ref local[0], 3);
        output[o + 8] = Atomic.Xor(ref local[0], 5);
        output[o + 9] = local[0];
    }

    public static void UIntKernel(Index1D index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var local = Group.GetLocalMemoryPerThread<uint>(1);
        local[0] = 0xFFFFFFF0u;
        int o = index.X * 6;
        output[o] = Atomic.Min(ref local[0], 5u);
        output[o + 1] = Atomic.Max(ref local[0], 0x80000000u);
        output[o + 2] = Atomic.Add(ref local[0], 0x80000001u);
        output[o + 3] = Atomic.CompareExchange(ref local[0], 1u, 0xFFFFFFFFu);
        output[o + 4] = Atomic.Exchange(ref local[0], 17u);
        output[o + 5] = local[0];
    }

    public static void LongKernel(Index1D index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var local = Group.GetLocalMemoryPerThread<long>(1);
        local[0] = -5;
        int o = index.X * 8;
        output[o] = Atomic.Add(ref local[0], 1L << 40);
        output[o + 1] = Atomic.Min(ref local[0], -7L);
        output[o + 2] = Atomic.Max(ref local[0], -9L);
        output[o + 3] = Atomic.CompareExchange(ref local[0], -7L, 77L);
        output[o + 4] = Atomic.Xor(ref local[0], 255L);
        output[o + 5] = Atomic.And(ref local[0], 0xF0L);
        output[o + 6] = Atomic.Or(ref local[0], 1L << 41);
        output[o + 7] = local[0];
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long AddHundred(ref int value) => Atomic.Add(ref value, 100);

    public static void RefKernel(Index1D index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var local = Group.GetLocalMemoryPerThread<int>(4);
        local[1] = 10 + index.X;
        local[2] = 20 + index.X;
        ref int target = ref (index.X & 1) == 0 ? ref local[1] : ref local[2];
        int o = index.X * 5;
        output[o] = Atomic.Add(ref target, 100);
        output[o + 1] = local[1];
        output[o + 2] = local[2];
        output[o + 3] = AddHundred(ref local[1]);
        output[o + 4] = local[1];
    }

    public static void FloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        var local = Group.GetLocalMemoryPerThread<float>(1);
        local[0] = 1.5f;
        int o = index.X * 11;
        output[o] = Atomic.Add(ref local[0], 2.25f);
        output[o + 1] = Atomic.Exchange(ref local[0], 8.5f);
        output[o + 2] = Atomic.CompareExchange(ref local[0], 8.5f, -2f);
        output[o + 3] = Atomic.CompareExchange(ref local[0], 1f, 9f);
        output[o + 4] = Atomic.Min(ref local[0], -4f);
        output[o + 5] = Atomic.Max(ref local[0], 6f);
        output[o + 6] = local[0];

        // NaN equals itself and the negative zero differs from the zero by bits (the
        // NaN is computed, as the backends write the literal NaN differently)
        float nan = MathF.Sqrt(-1f - index.X);
        local[0] = nan;
        output[o + 7] = Atomic.CompareExchange(ref local[0], nan, 5f);
        output[o + 8] = local[0];
        local[0] = -0f;
        output[o + 9] = Atomic.CompareExchange(ref local[0], 0f, 7f);
        output[o + 10] = local[0];
    }

    public static void WrapKernel(Index1D index, ArrayView1D<long, Stride1D.Dense> output)
    {
        var ints = Group.GetLocalMemoryPerThread<int>(1);
        var longs = Group.GetLocalMemoryPerThread<long>(1);
        ints[0] = int.MaxValue - index.X;
        longs[0] = long.MaxValue - index.X;
        int o = index.X * 4;
        output[o] = Atomic.Add(ref ints[0], 2 + index.X);
        output[o + 1] = ints[0];
        output[o + 2] = Atomic.Add(ref longs[0], 2 + index.X);
        output[o + 3] = longs[0];
    }
}

static class Program
{
    const int N = 3;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using (var output = stream.Allocate1D<long>(N * 10))
        {
            stream.Launch((Index1D)N, index => Kernels.IntKernel(index, output.View));
            stream.Synchronize();
            Print("int", 10, output.GetAsArray1D());
        }
        using (var output = stream.Allocate1D<long>(N * 6))
        {
            stream.Launch((Index1D)N, index => Kernels.UIntKernel(index, output.View));
            stream.Synchronize();
            Print("uint", 6, output.GetAsArray1D());
        }
        using (var output = stream.Allocate1D<long>(N * 8))
        {
            stream.Launch((Index1D)N, index => Kernels.LongKernel(index, output.View));
            stream.Synchronize();
            Print("long", 8, output.GetAsArray1D());
        }
        using (var output = stream.Allocate1D<long>(N * 5))
        {
            stream.Launch((Index1D)N, index => Kernels.RefKernel(index, output.View));
            stream.Synchronize();
            Print("ref", 5, output.GetAsArray1D());
        }
        using (var output = stream.Allocate1D<float>(N * 11))
        {
            stream.Launch((Index1D)N, index => Kernels.FloatKernel(index, output.View));
            stream.Synchronize();
            Print("float", 11, output.GetAsArray1D());
        }
        using (var output = stream.Allocate1D<long>(N * 4))
        {
            stream.Launch((Index1D)N, index => Kernels.WrapKernel(index, output.View));
            stream.Synchronize();
            Print("wrap", 4, output.GetAsArray1D());
        }
    }

    static void Print<T>(string label, int count, T[] values)
        where T : IFormattable
    {
        for (int t = 0; t < N; ++t)
        {
            var line = new StringBuilder($"{label} {t}:");
            for (int k = 0; k < count; ++k)
            {
                line.Append(' ').Append(
                    values[t * count + k].ToString(null, CultureInfo.InvariantCulture));
            }
            Console.WriteLine(line);
        }
    }
}

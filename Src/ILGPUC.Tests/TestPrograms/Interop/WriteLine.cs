// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WriteLine.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: WriteLine
// Kernels write to the device output: integers of every type with their
// signedness, text that needs escaping, arguments out of order, output of a
// single lane and of divergent lanes in a helper, output in a loop with a
// different number of iterations in each lane, an enum value and empty text.
// The host prints the data afterwards, so the device output must appear
// before it.

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

enum Level : byte
{
    Low = 1,
    High = 200,
}

static class Kernels
{
    public static void IntegersKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = data[index];
        if (index.X == 0)
        {
            Interop.WriteLine(
                "{0} {1} {2} {3} {4} {5} {6} {7}",
                (sbyte)value,
                (byte)value,
                (short)value,
                (ushort)value,
                value,
                (uint)value,
                (long)value * 3,
                (ulong)value);
        }
        data[index] = value + 1;
    }

    public static void EscapedKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        if (index.X == 1)
        {
            Interop.Write("100% \"quoted\" {{braces}} ");
            Interop.WriteLine("{1}-{0}-{1}", index.X, data[index]);
        }
        data[index] = data[index] * 2;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Report(int lane, int value) =>
        Interop.WriteLine("lane {0} has {1}", lane, value);

    public static void DivergentKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        if (data[index] > 4)
            Report(index.X, data[index]);
    }

    public static void LoopKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        if (index.X < 2)
        {
            Interop.Write("");
            for (int k = 0; k < index.X + 2; ++k)
                Interop.WriteLine("loop {0} {1}", index.X, k);
        }
        if (index.X == 1)
            Interop.WriteLine("level {0}", (Level)(byte)(data[index] + 194));
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var buffer = stream.Allocate1D(new[] { -1, 2, 3, 4 });
        var view = buffer.View;
        stream.Launch((Index1D)4, index => Kernels.IntegersKernel(index, view));
        stream.Synchronize();
        stream.Launch((Index1D)4, index => Kernels.EscapedKernel(index, view));
        stream.Synchronize();
        stream.Launch((Index1D)4, index => Kernels.DivergentKernel(index, view));
        stream.Synchronize();
        stream.Launch((Index1D)4, index => Kernels.LoopKernel(index, view));
        stream.Synchronize();

        foreach (var v in buffer.GetAsArray1D())
            Console.WriteLine(v);
    }
}

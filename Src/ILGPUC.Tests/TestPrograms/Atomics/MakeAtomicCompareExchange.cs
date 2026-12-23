// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MakeAtomicCompareExchange.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: MakeAtomicCompareExchange
// Custom atomics built with Atomic.MakeAtomic whose compare-exchange operation is
// Atomic.CompareExchange: a method group, a lambda returning it, a lambda with a block
// body, a local function, a method of the program forwarding to it, a method group
// passed through a helper, and the unsigned and float overloads. Four threads add
// value i + 1 to slot i, which starts at 1, and 0.5 and 1.5 to two float slots, which
// start at 1.
// Expected output: 5 9 13 17 21 25 29 3 7

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int CompareExchange(ref int target, int compare, int value) =>
        Atomic.CompareExchange(ref target, compare, value);

    static int Add(ref int target, int value, CompareExchangeOperation<int> compareExchange) =>
        Atomic.MakeAtomic(ref target, value, (current, v) => current + v, compareExchange);

    public static void MakeAtomicCompareExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<uint, Stride1D.Dense> unsignedData)
    {
        static int LocalCompareExchange(ref int target, int compare, int value) =>
            Atomic.CompareExchange(ref target, compare, value);

        Atomic.MakeAtomic(
            ref data[0],
            1,
            (current, value) => current + value,
            Atomic.CompareExchange);
        Atomic.MakeAtomic(
            ref data[1],
            2,
            (current, value) => current + value,
            (ref int target, int compare, int value) =>
                Atomic.CompareExchange(ref target, compare, value));
        Atomic.MakeAtomic(
            ref data[2],
            3,
            (current, value) => current + value,
            (ref int target, int compare, int value) =>
            {
                return Atomic.CompareExchange(ref target, compare, value);
            });
        Atomic.MakeAtomic(
            ref data[3],
            4,
            (current, value) => current + value,
            LocalCompareExchange);
        Atomic.MakeAtomic(
            ref data[4],
            5,
            (current, value) => current + value,
            CompareExchange);
        Add(ref data[5], 6, Atomic.CompareExchange);
        Atomic.MakeAtomic(
            ref unsignedData[0],
            7u,
            (current, value) => current + value,
            Atomic.CompareExchange);
    }

    public static void MakeAtomicCompareExchangeFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        Atomic.MakeAtomic(
            ref data[0],
            0.5f,
            (current, value) => current + value,
            Atomic.CompareExchange);
        Atomic.MakeAtomic(
            ref data[1],
            1.5f,
            (current, value) => current + value,
            (ref float target, float compare, float value) =>
                Atomic.CompareExchange(ref target, compare, value));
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

        using var data = stream.Allocate1D(new int[] { 1, 1, 1, 1, 1, 1 });
        using var unsignedData = stream.Allocate1D(new uint[] { 1 });
        using var floats = stream.Allocate1D(new float[] { 1.0f, 1.0f });
        var view = data.View;
        var unsignedView = unsignedData.View;
        var floatView = floats.View;
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCompareExchangeKernel(index, view, unsignedView));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCompareExchangeFloatKernel(index, floatView));
        stream.Synchronize();

        foreach (var v in data.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in unsignedData.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in floats.GetAsArray1D())
            Console.WriteLine(v);
    }
}

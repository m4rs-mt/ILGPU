// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LoopExitPolarity.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: LoopExitPolarity
// Endless loops that leave through a test at their top. Compiled with optimizations,
// the loop header leaves the loop on the true edge of its branch, so the emitted loop
// must stop when the test is true.
// Expected output: one line per kernel, "Name: v0,...,v7".

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Hash(int value) => (value * 7 + 3) & 15;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsOdd(int value) => (value & 1) != 0;

    public static void PhiBreakAtTop(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int limit)
    {
        int v = data[index];
        int n = 0;
        while (true)
        {
            if (v >= limit)
                break;
            v = v * 2 + 1;
            n++;
        }
        data[index] = v * 100 + n;
    }

    public static void PhiBreakNoCounter(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int limit)
    {
        int v = data[index];
        while (true)
        {
            if (v >= limit)
                break;
            v = v * 2 + 1;
        }
        data[index] = v;
    }

    public static void GotoLoop(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int limit)
    {
        int v = data[index];
        int n = 0;
    top:
        if (v >= limit)
            goto done;
        v = v * 2 + 1;
        n++;
        goto top;
    done:
        data[index] = v * 100 + n;
    }

    public static void LoadBreakAtTop(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> table,
        int limit)
    {
        int k = data[index];
        int n = 0;
        while (true)
        {
            if (table[k & 15] >= limit)
                break;
            k += 3;
            n++;
        }
        data[index] = k * 100 + n;
    }

    public static void LoadEqualBreak(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> table)
    {
        int key = data[index];
        int k = 0;
        while (true)
        {
            if (table[k] == key)
                break;
            k++;
        }
        data[index] = k;
    }

    public static void CallBreakAtTop(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data, int limit)
    {
        int v = data[index];
        int n = 0;
        while (true)
        {
            if (Hash(v) >= limit)
                break;
            v++;
            n++;
        }
        data[index] = v * 100 + n;
    }

    public static void BoolCallBreak(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int v = data[index] + 8;
        int n = 0;
        while (true)
        {
            if (IsOdd(v))
                break;
            v >>= 1;
            n++;
        }
        data[index] = v * 100 + n;
    }
}

static class Program
{
    static void Print(string name, int[] values) =>
        Console.WriteLine(name + ": " + string.Join(",", values));

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int[] ramp = [0, 1, 2, 3, 4, 5, 6, 7];
        int[] table = [3, 12, 9, 0, 5, 14, 2, 10, 7, 11, 1, 8, 13, 4, 15, 6];

        using (var data = stream.Allocate1D(ramp))
        {
            stream.Launch((Index1D)8, index => Kernels.PhiBreakAtTop(index, data.View, 20));
            stream.Synchronize();
            Print("PhiBreakAtTop", data.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(ramp))
        {
            stream.Launch((Index1D)8, index => Kernels.PhiBreakNoCounter(index, data.View, 20));
            stream.Synchronize();
            Print("PhiBreakNoCounter", data.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(ramp))
        {
            stream.Launch((Index1D)8, index => Kernels.GotoLoop(index, data.View, 20));
            stream.Synchronize();
            Print("GotoLoop", data.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(ramp))
        using (var tab = stream.Allocate1D(table))
        {
            stream.Launch((Index1D)8, index => Kernels.LoadBreakAtTop(index, data.View, tab.View, 9));
            stream.Synchronize();
            Print("LoadBreakAtTop", data.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(new int[] { 3, 12, 9, 0, 5, 14, 2, 10 }))
        using (var tab = stream.Allocate1D(table))
        {
            stream.Launch((Index1D)8, index => Kernels.LoadEqualBreak(index, data.View, tab.View));
            stream.Synchronize();
            Print("LoadEqualBreak", data.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(ramp))
        {
            stream.Launch((Index1D)8, index => Kernels.CallBreakAtTop(index, data.View, 12));
            stream.Synchronize();
            Print("CallBreakAtTop", data.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(ramp))
        {
            stream.Launch((Index1D)8, index => Kernels.BoolCallBreak(index, data.View));
            stream.Synchronize();
            Print("BoolCallBreak", data.GetAsArray1D());
        }
    }
}

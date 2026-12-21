// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LoopHeaderEffects.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: LoopHeaderEffects
// Loops whose condition runs an atomic or a call with a side effect, and loops whose
// condition computes a value that is used after the loop. The counters start at the
// thread index, so threads 5 to 7 never run the loop body. The atomic and the call
// must run exactly once per test, including the test that leaves the loop.
// Expected output: one line per kernel, "Name: v0,...,v7".

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Bump(ref int counter)
    {
        counter += 1;
        return counter;
    }

    public static void AtomicCondition(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counters,
        ArrayView1D<int, Stride1D.Dense> data,
        int limit)
    {
        int n = 0;
        while (Atomic.Add(ref counters[index], 1) < limit)
            n++;
        data[index] = n;
    }

    public static void AtomicBreakAtTop(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counters,
        ArrayView1D<int, Stride1D.Dense> data,
        int limit)
    {
        int n = 0;
        while (true)
        {
            if (Atomic.Add(ref counters[index], 1) >= limit)
                break;
            n++;
        }
        data[index] = n;
    }

    public static void CallCondition(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counters,
        ArrayView1D<int, Stride1D.Dense> data,
        int limit)
    {
        int n = 0;
        while (Bump(ref counters[index]) <= limit)
            n++;
        data[index] = n;
    }

    public static void HeaderLoadAfterLoop(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> table)
    {
        int k = data[index];
        int n = 0;
        int t;
        while ((t = table[k & 15]) > 8)
        {
            k = t & 7;
            n++;
        }
        data[index] = t * 100 + n;
    }

    public static void HeaderBranchAfterLoop(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> table)
    {
        int k = data[index];
        int t;
        while ((t = table[k & 15]) > 8)
            k = t & 7;
        if (t > 3)
            data[index] = 1;
        else
            data[index] = 2;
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

        using (var counters = stream.Allocate1D(ramp))
        using (var data = stream.Allocate1D<int>(8))
        {
            stream.Launch((Index1D)8, index => Kernels.AtomicCondition(index, counters.View, data.View, 5));
            stream.Synchronize();
            Print("AtomicCondition", data.GetAsArray1D());
            Print("AtomicCondition.Counters", counters.GetAsArray1D());
        }

        using (var counters = stream.Allocate1D(ramp))
        using (var data = stream.Allocate1D<int>(8))
        {
            stream.Launch((Index1D)8, index => Kernels.AtomicBreakAtTop(index, counters.View, data.View, 5));
            stream.Synchronize();
            Print("AtomicBreakAtTop", data.GetAsArray1D());
            Print("AtomicBreakAtTop.Counters", counters.GetAsArray1D());
        }

        using (var counters = stream.Allocate1D(ramp))
        using (var data = stream.Allocate1D<int>(8))
        {
            stream.Launch((Index1D)8, index => Kernels.CallCondition(index, counters.View, data.View, 5));
            stream.Synchronize();
            Print("CallCondition", data.GetAsArray1D());
            Print("CallCondition.Counters", counters.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(ramp))
        using (var tab = stream.Allocate1D(table))
        {
            stream.Launch((Index1D)8, index => Kernels.HeaderLoadAfterLoop(index, data.View, tab.View));
            stream.Synchronize();
            Print("HeaderLoadAfterLoop", data.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(ramp))
        using (var tab = stream.Allocate1D(table))
        {
            stream.Launch((Index1D)8, index => Kernels.HeaderBranchAfterLoop(index, data.View, tab.View));
            stream.Synchronize();
            Print("HeaderBranchAfterLoop", data.GetAsArray1D());
        }
    }
}

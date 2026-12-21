// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LoopHeaderReads.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: LoopHeaderReads
// Loops whose condition runs a group or warp reduction, stores to memory, or reads
// a value that a call, a load or an atomic computed before the loop. Each loop
// condition must run exactly once per test, and a value from before the loop must
// not be computed again by the loop condition. The reduction kernels launch one
// whole warp (at least eight threads), so that every lane of the warp takes part
// in the collective on all backends; the lanes beyond the eighth hold zero and
// do not change the sums.
// Expected output: one line per kernel, "Name: v0,...,v7".

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Hash(int value) => (value * 7 + 3) & 15;

    public static void GroupReduceCondition(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int v = data[index];
        int n = 0;
        while (Group.AllReduce(v, 0, (a, b) => a + b) > 0)
        {
            v >>= 1;
            n++;
        }
        data[index] = n;
    }

    public static void WarpReduceCondition(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int v = data[index];
        int n = 0;
        while (Warp.AllReduce(v, (a, b) => a + b) > 0)
        {
            v >>= 1;
            n++;
        }
        data[index] = n;
    }

    public static void HeaderCallAfterLoop(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int v = data[index];
        int q;
        while ((q = Hash(v) * 2) > 12)
            v += 5;
        data[index] = q * 100 + v;
    }

    public static void LoadBeforeLoop(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int n = data[index];
        int s = 0;
        for (int i = 0; i < n; i++)
        {
            data[index] = 0;
            s += 2;
        }
        data[index] = s * 100 + n;
    }

    public static void AtomicBeforeLoop(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counters,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int m = Atomic.Exchange(ref counters[index], 0);
        int s = 0;
        for (int i = 0; i < m; i++)
            s += 3;
        data[index] = s;
    }

    public static void StoreCondition(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counters,
        ArrayView1D<int, Stride1D.Dense> data,
        int limit)
    {
        int n = 0;
        while (++counters[index] < limit)
            n++;
        data[index] = n;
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

        int lanes = Math.Max(accelerator.WarpSize, 8);
        int[] reduceInput = new int[lanes];
        new int[] { 1, 2, 3, 4, 5, 6, 7, 40 }.CopyTo(reduceInput, 0);

        using (var data = stream.Allocate1D(reduceInput))
        {
            stream.Launch((Index1D)lanes, index => Kernels.GroupReduceCondition(index, data.View));
            stream.Synchronize();
            Print("GroupReduceCondition", data.GetAsArray1D()[..8]);
        }

        using (var data = stream.Allocate1D(reduceInput))
        {
            stream.Launch((Index1D)lanes, index => Kernels.WarpReduceCondition(index, data.View));
            stream.Synchronize();
            Print("WarpReduceCondition", data.GetAsArray1D()[..8]);
        }

        using (var data = stream.Allocate1D(ramp))
        {
            stream.Launch((Index1D)8, index => Kernels.HeaderCallAfterLoop(index, data.View));
            stream.Synchronize();
            Print("HeaderCallAfterLoop", data.GetAsArray1D());
        }

        using (var data = stream.Allocate1D(ramp))
        {
            stream.Launch((Index1D)8, index => Kernels.LoadBeforeLoop(index, data.View));
            stream.Synchronize();
            Print("LoadBeforeLoop", data.GetAsArray1D());
        }

        using (var counters = stream.Allocate1D(ramp))
        using (var data = stream.Allocate1D<int>(8))
        {
            stream.Launch((Index1D)8, index => Kernels.AtomicBeforeLoop(index, counters.View, data.View));
            stream.Synchronize();
            Print("AtomicBeforeLoop", data.GetAsArray1D());
            Print("AtomicBeforeLoop.Counters", counters.GetAsArray1D());
        }

        using (var counters = stream.Allocate1D(ramp))
        using (var data = stream.Allocate1D<int>(8))
        {
            stream.Launch((Index1D)8, index => Kernels.StoreCondition(index, counters.View, data.View, 5));
            stream.Synchronize();
            Print("StoreCondition", data.GetAsArray1D());
            Print("StoreCondition.Counters", counters.GetAsArray1D());
        }
    }
}

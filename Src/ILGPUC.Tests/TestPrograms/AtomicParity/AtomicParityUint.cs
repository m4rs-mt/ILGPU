// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicParityUint.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: AtomicParityUint
// Exercises the uint atomic paths: accumulating add and min/max reduction.
// (ILGPU.Atomic exposes no uint exchange/compare-exchange overloads.)
// Expected output:
//   3600  (sum of 100, 200, .., 800)
//   100   (minimum)
//   800   (maximum)

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void AtomicParityInitUintKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> slots)
    {
        slots[0] = uint.MaxValue;
        slots[1] = 0;
    }

    public static void AtomicParityAddUintKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> data)
    {
        // Derived inside the kernel: launch-site lambdas are rewritten by the
        // Roslyn frontend and cannot capture their own index parameter.
        Atomic.Add(ref data[0], (uint)(((int)index + 1) * 100));
    }

    public static void AtomicParityMinMaxUintKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> slots)
    {
        Atomic.Min(ref slots[0], (uint)(((int)index + 1) * 100));
        Atomic.Max(ref slots[1], (uint)(((int)index + 1) * 100));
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

        // Accumulating add: 8 threads contribute 100..800 -> 3600.
        using var sum = stream.Allocate1D<uint>(1);
        sum.MemSetToZero();
        stream.Launch((Index1D)8,
            index => Kernels.AtomicParityAddUintKernel(index, sum.View));
        stream.Synchronize();
        Console.WriteLine(sum.GetAsArray1D()[0]);

        // Min/max reduction over 100..800 seeded with extreme sentinels.
        using var slots = stream.Allocate1D<uint>(2);
        stream.Launch((Index1D)1,
            index => Kernels.AtomicParityInitUintKernel(index, slots.View));
        stream.Synchronize();
        stream.Launch((Index1D)8,
            index => Kernels.AtomicParityMinMaxUintKernel(index, slots.View));
        stream.Synchronize();
        var result = slots.GetAsArray1D();
        Console.WriteLine(result[0]);
        Console.WriteLine(result[1]);
    }
}

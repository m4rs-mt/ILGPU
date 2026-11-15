// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MakeAtomicCaptureHelpers.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// disable: max_line_length
// Test program: MakeAtomicCaptureHelpers
// Custom atomics built with Atomic.MakeAtomic whose capturing operations are passed
// to helpers or created in them, are local functions, come with a capturing
// compare-exchange operation, are applied twice, are created in a branch, or work on
// floats. Four threads apply each operation to a slot that starts at 1, with k = 3.
// Expected output: 25 25 37 25 25 25 13 7

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int CompareExchange(ref int target, int compare, int value) =>
        Atomic.CompareExchange(ref target, compare, value);

    static int Apply(ref int target, int value, MakeAtomicOperation<int> operation) =>
        Atomic.MakeAtomic(ref target, value, operation, CompareExchange);

    static int ApplyNested(ref int target, int value, MakeAtomicOperation<int> operation) =>
        Apply(ref target, value, operation);

    static int AddScaled(ref int target, int value, int scale) =>
        Atomic.MakeAtomic(
            ref target,
            value,
            (current, v) => current + v * scale,
            CompareExchange);

    // Slots 0-2: 1 + 4 * (2 * 3) twice, then 1 + 4 * (2 * 3 + 3 * 1)
    public static void MakeAtomicCaptureHelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        Apply(ref data[0], 2, (current, value) => current + value * k);
        AddScaled(ref data[1], 2, k);
        int offset = 1;
        ApplyNested(
            ref data[2],
            2,
            (current, value) => current + value * k + k * offset);
    }

    // Slot 3: 1 + 4 * (2 * 3)
    public static void MakeAtomicCaptureLocalFunctionKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        int Operation(int current, int value) => current + value * k;
        Atomic.MakeAtomic(ref data[0], 2, Operation, CompareExchange);
    }

    // Slot 4: 1 + 4 * (2 * 3), with a compare-exchange operation that captures a
    // variable of another scope (and so another closure); slot 5: 1 + 4 * (2 * 3),
    // applied by two atomics that use the same delegate
    public static void MakeAtomicCaptureCompareExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        if (index >= 0)
        {
            int limit = int.MaxValue;
            Atomic.MakeAtomic(
                ref data[0],
                2,
                (current, value) => current + value * k,
                (ref int target, int compare, int value) =>
                    value <= limit
                        ? Atomic.CompareExchange(ref target, compare, value)
                        : compare);
        }

        MakeAtomicOperation<int> operation = (current, value) => current + value * k;
        Atomic.MakeAtomic(ref data[1], 1, operation, CompareExchange);
        Atomic.MakeAtomic(ref data[1], 1, operation, CompareExchange);
    }

    // Slot 6: 1 + 2 * (2 * 3), created in a branch that two threads take
    public static void MakeAtomicCaptureBranchKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int k)
    {
        if (index < 2)
        {
            int scale = k;
            Atomic.MakeAtomic(
                ref data[0],
                2,
                (current, value) => current + value * scale,
                CompareExchange);
        }
    }

    // 1 + 4 * (0.5 * 3)
    public static void MakeAtomicCaptureFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        float scale)
    {
        Atomic.MakeAtomic(
            ref data[0],
            0.5f,
            (current, value) => current + value * scale,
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

        const int k = 3;
        using var data = stream.Allocate1D(new int[] { 1, 1, 1, 1, 1, 1, 1 });
        using var floats = stream.Allocate1D(new float[] { 1.0f });
        var view = data.View;
        var helperSlots = view.SubView(0, 3);
        var localFunctionSlot = view.SubView(3, 1);
        var compareExchangeSlots = view.SubView(4, 2);
        var branchSlot = view.SubView(6, 1);
        var floatView = floats.View;
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureHelperKernel(index, helperSlots, k));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureLocalFunctionKernel(index, localFunctionSlot, k));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureCompareExchangeKernel(index, compareExchangeSlots, k));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureBranchKernel(index, branchSlot, k));
        stream.Launch((Index1D)4, index => Kernels.MakeAtomicCaptureFloatKernel(index, floatView, 3.0f));
        stream.Synchronize();

        foreach (var v in data.GetAsArray1D())
            Console.WriteLine(v);
        foreach (var v in floats.GetAsArray1D())
            Console.WriteLine(v);
    }
}

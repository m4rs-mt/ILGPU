// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReduceEmulatedCpu.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ReduceEmulatedCpu (CPU, kernels compiled for 2 SIMD lanes)
// Runs Reduce on a CPU device that emulates warps and groups of 2 threads
// (CPUDevice.Emulated(2)), far below the device-wide sizes of GPUs: the int sum,
// float Math.Max, uint xor, long Math.Min and double sum of every length match a CPU
// reference at groups of 2 threads. The line "group 2" comes from a separate
// Initialize kernel that records Group.Dimension. On this device the device-wide size
// and the kernel limit are both 2, so the program checks correctness at small groups,
// not a device-wide size above the kernel limit (ReduceKernelLimits checks that on
// Metal).
// Expected output: "group 2", then "n <n> mismatches 0" for n in 1, 31, 32, 33, 1000,
// 1048579.

using System;
using ILGPU;
using ILGPU.Initialization;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.ScanReduce;

static class Program
{
    static int _mismatches;

    static void Check(bool condition, string label)
    {
        if (condition)
            return;
        ++_mismatches;
        Console.Error.WriteLine($"mismatch: {label}");
    }

    static void Run(AcceleratorStream stream, int n)
    {
        _mismatches = 0;
        var ints = new int[n];
        var floats = new float[n];
        var uints = new uint[n];
        var longs = new long[n];
        var doubles = new double[n];
        int intSum = 0;
        float floatMax = float.MinValue;
        uint xor = 0;
        long longMin = long.MaxValue;
        double doubleSum = 0.0;
        for (int i = 0; i < n; ++i)
        {
            ints[i] = i % 11 - 5;
            intSum += ints[i];
            floats[i] = (i * 31 % 997) * 0.25f;
            floatMax = Math.Max(floatMax, floats[i]);
            uints[i] = unchecked((uint)i * 40503u + 17u);
            xor ^= uints[i];
            longs[i] = 1_000_000_000_000L - i * 3L % 1_000_003L;
            longMin = Math.Min(longMin, longs[i]);
            doubles[i] = (i % 9) * 0.5;
            doubleSum += doubles[i];
        }

        using var intBuffer = stream.Allocate1D(ints);
        using var floatBuffer = stream.Allocate1D(floats);
        using var uintBuffer = stream.Allocate1D(uints);
        using var longBuffer = stream.Allocate1D(longs);
        using var doubleBuffer = stream.Allocate1D(doubles);
        using var uintOutput = stream.Allocate1D<uint>(1);

        Check(stream.Reduce(intBuffer.View, 0, (a, b) => a + b,
            (ref int t, int v) => Atomic.Add(ref t, v)) == intSum, "int sum");
        Check(stream.Reduce(floatBuffer.View.AsGeneral(), float.MinValue,
            (a, b) => Math.Max(a, b),
            (ref float t, float v) => Atomic.Max(ref t, v)) == floatMax, "float max");
        Check(stream.Reduce(longBuffer.View, long.MaxValue, (a, b) => Math.Min(a, b),
            (ref long t, long v) => Atomic.Min(ref t, v)) == longMin, "long min");
        Check(stream.Reduce(doubleBuffer.View, 0.0, (a, b) => a + b,
            (ref double t, double v) => Atomic.Add(ref t, v)) == doubleSum, "double sum");
        stream.Reduce(uintBuffer.View, uintOutput.View, 0u, (a, b) => a ^ b,
            (ref uint t, uint v) => Atomic.Xor(ref t, v));
        stream.Synchronize();
        Check(uintOutput.GetAsArray1D()[0] == xor, "uint xor");

        Console.WriteLine($"n {n} mismatches {_mismatches}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.CPU(2));
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var groups = stream.Allocate1D<int>(1);
        stream.Initialize(groups.View, index => Group.Dimension);
        stream.Synchronize();
        Console.WriteLine($"group {groups.GetAsArray1D()[0]}");

        foreach (int n in new[] { 1, 31, 32, 33, 1000, 1_048_579 })
            Run(stream, n);
    }
}

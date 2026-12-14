// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReduceKernelLimits.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ReduceKernelLimits (Metal, with AlgorithmKernelLimits.cs)
// Every algorithm kernel of the program (the reduction kernels and their nested
// Initialize kernels) is loaded again with a limit of 96 threads per group (three
// warps), below the limit of the device: the launches of Reduce choose groups that fit
// the loaded kernels, every thread of a group reaches the group collective, and the
// int sum, float Math.Max and uint xor of every length match a CPU reference.
// Expected output: "max 96 auto 96", then "n <n> mismatches 0" for n in 1, 31, 32, 33,
// 1000, 1048579.

using System;
using System.Linq;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;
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
        int intSum = 0;
        float floatMax = float.MinValue;
        uint xor = 0;
        for (int i = 0; i < n; ++i)
        {
            ints[i] = i % 11 - 5;
            intSum += ints[i];
            floats[i] = (i * 31 % 997) * 0.25f - 50f;
            floatMax = Math.Max(floatMax, floats[i]);
            uints[i] = unchecked((uint)i * 40503u + 17u);
            xor ^= uints[i];
        }

        using var intBuffer = stream.Allocate1D(ints);
        using var floatBuffer = stream.Allocate1D(floats);
        using var uintBuffer = stream.Allocate1D(uints);
        using var uintOutput = stream.Allocate1D<uint>(1);

        Check(stream.Reduce(intBuffer.View, 0, (a, b) => a + b,
            (ref int t, int v) => Atomic.Add(ref t, v)) == intSum, "int sum");
        Check(stream.Reduce(floatBuffer.View.AsGeneral(), float.MinValue,
            (a, b) => Math.Max(a, b),
            (ref float t, float v) => Atomic.Max(ref t, v)) == floatMax, "float max");
        stream.Reduce(uintBuffer.View, uintOutput.View, 0u, (a, b) => a ^ b,
            (ref uint t, uint v) => Atomic.Xor(ref t, v));
        stream.Synchronize();
        Check(uintOutput.GetAsArray1D()[0] == xor, "uint xor");

        Console.WriteLine($"n {n} mismatches {_mismatches}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = (MetalAccelerator)context
            .GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var kernels = AlgorithmKernelLimits.Limit(accelerator, 96);
        Console.WriteLine(
            $"max {kernels.Max(k => k.MaxNumThreadsPerGroup)} " +
            $"auto {kernels.Max(k => k.AutoGroupSize)}");

        foreach (int n in new[] { 1, 31, 32, 33, 1000, 1_048_579 })
            Run(stream, n);
    }
}

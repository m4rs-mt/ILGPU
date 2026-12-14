// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReduceAlgorithms.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ReduceAlgorithms
// Runs Reduce with 32-bit types (int sum, float Math.Max, uint xor and a static method
// group of an int sum) on dense and general (strided) views, with the overloads that
// return the value and those that write into an output view, for lengths that end
// inside a warp and inside a group, without configured temporary buffers and at the
// end with temporary buffers planned with AddReduceBuffer. Every result is compared
// with a CPU reference.
// Expected output: "n <n> mismatches 0" for n in 1, 31, 32, 33, 1000, 1048579, then
// "planned mismatches 0".

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.ScanReduce;

static class Operations
{
    public static int Add(int a, int b) => a + b;
}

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
        var strided = new int[2 * n];
        var floats = new float[n];
        var uints = new uint[n];
        int intSum = 0, stridedSum = 0;
        float floatMax = float.MinValue;
        uint xor = 0;
        for (int i = 0; i < n; ++i)
        {
            ints[i] = i % 7 - 3;
            intSum += ints[i];
            strided[2 * i] = i % 5 + 1;
            strided[2 * i + 1] = 1000;
            stridedSum += strided[2 * i];
            floats[i] = (i * 37 % 1001) * 0.5f - 100f;
            floatMax = Math.Max(floatMax, floats[i]);
            uints[i] = unchecked((uint)i * 2654435761u);
            xor ^= uints[i];
        }

        using var intBuffer = stream.Allocate1D(ints);
        using var stridedBuffer = stream.Allocate1D(strided);
        using var floatBuffer = stream.Allocate1D(floats);
        using var uintBuffer = stream.Allocate1D(uints);
        using var intOutput = stream.Allocate1D<int>(2);
        using var floatOutput = stream.Allocate1D<float>(1);
        using var uintOutput = stream.Allocate1D<uint>(1);
        var stridedView = new ArrayView1D<int, Stride1D.General>(
            stridedBuffer.View,
            n,
            new Stride1D.General(2));

        // Value-returning overloads
        int sum = stream.Reduce(intBuffer.View, 0, (a, b) => a + b,
            (ref int t, int v) => Atomic.Add(ref t, v));
        Check(sum == intSum, "int sum");
        float max = stream.Reduce(floatBuffer.View, float.MinValue,
            (a, b) => Math.Max(a, b),
            (ref float t, float v) => Atomic.Max(ref t, v));
        Check(max == floatMax, "float max");
        int general = stream.Reduce(stridedView, 0, (a, b) => a + b,
            (ref int t, int v) => Atomic.Add(ref t, v));
        Check(general == stridedSum, "strided sum");

        // Overloads with an output view, which they initialize themselves
        stream.Reduce(uintBuffer.View, uintOutput.View, 0u, (a, b) => a ^ b,
            (ref uint t, uint v) => Atomic.Xor(ref t, v));
        stream.Synchronize();
        Check(uintOutput.GetAsArray1D()[0] == xor, "uint xor");

        intOutput.View.CopyFromCPU(stream, new[] { 77, 88 });
        stream.Reduce(intBuffer.View, intOutput.View, 0, Operations.Add,
            (ref int t, int v) => Atomic.Add(ref t, v));
        stream.Synchronize();
        var outputs = intOutput.GetAsArray1D();
        Check(outputs[0] == intSum && outputs[1] == 88, "method group");

        stream.Reduce(stridedView, intOutput.View, 0, (a, b) => a + b,
            (ref int t, int v) => Atomic.Add(ref t, v));
        stream.Synchronize();
        Check(intOutput.GetAsArray1D()[0] == stridedSum, "strided output");

        stream.Reduce(floatBuffer.View.AsGeneral(), floatOutput.View, float.MinValue,
            (a, b) => Math.Max(a, b),
            (ref float t, float v) => Atomic.Max(ref t, v));
        stream.Synchronize();
        Check(floatOutput.GetAsArray1D()[0] == floatMax, "general float max");

        Console.WriteLine($"n {n} mismatches {_mismatches}");
    }

    static void RunPlanned(AcceleratorStream stream)
    {
        _mismatches = 0;
        using (var builder = stream.ConfigureTemporaryBuffers())
            builder.AddReduceBuffer<int>();

        const int n = 1000;
        using var buffer = stream.Allocate1D<int>(n);
        stream.Launch(n, index => buffer.View[index] = (int)index);
        for (int i = 0; i < 3; ++i)
        {
            int sum = stream.Reduce(buffer.View, 0, (a, b) => a + b,
                (ref int t, int v) => Atomic.Add(ref t, v));
            Check(sum == n * (n - 1) / 2, "planned sum");
        }
        Console.WriteLine($"planned mismatches {_mismatches}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        foreach (int n in new[] { 1, 31, 32, 33, 1000, 1_048_579 })
            Run(stream, n);
        RunPlanned(stream);
    }
}

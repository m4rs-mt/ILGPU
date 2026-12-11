// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorHostParity.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: VectorHostParity
// Runs Lerp, Min, Max and Clamp of Vector2, Vector3 and Vector4 on the device and
// compares the results with the BCL on the host: Lerp is exact at 0 and 1 even for
// operands of very different magnitudes, and Min and Max propagate NaN and order -0
// below +0. Compared bit by bit (NaN matches any NaN).
// Expected output: one "OK <name>" line per group.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void VectorKernel(
        Index1D index,
        ArrayView1D<Vector4, Stride1D.Dense> first,
        ArrayView1D<Vector4, Stride1D.Dense> second,
        ArrayView1D<float, Stride1D.Dense> factors,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        var a4 = first[index];
        var b4 = second[index];
        float t = factors[index];
        var a3 = new Vector3(a4.X, a4.Y, a4.Z);
        var b3 = new Vector3(b4.X, b4.Y, b4.Z);
        var a2 = new Vector2(a4.X, a4.Y);
        var b2 = new Vector2(b4.X, b4.Y);

        int o = index * 36;
        var l2 = Vector2.Lerp(a2, b2, t);
        var n2 = Vector2.Min(a2, b2);
        var x2 = Vector2.Max(a2, b2);
        var c2 = Vector2.Clamp(a2, n2, x2);
        var l3 = Vector3.Lerp(a3, b3, t);
        var n3 = Vector3.Min(a3, b3);
        var x3 = Vector3.Max(a3, b3);
        var c3 = Vector3.Clamp(a3, n3, x3);
        var l4 = Vector4.Lerp(a4, b4, t);
        var n4 = Vector4.Min(a4, b4);
        var x4 = Vector4.Max(a4, b4);
        var c4 = Vector4.Clamp(a4, n4, x4);

        output[o + 0] = l2.X; output[o + 1] = l2.Y; output[o + 2] = n2.X; output[o + 3] = n2.Y;
        output[o + 4] = x2.X; output[o + 5] = x2.Y; output[o + 6] = c2.X; output[o + 7] = c2.Y;
        output[o + 8] = l3.X; output[o + 9] = l3.Y; output[o + 10] = l3.Z;
        output[o + 11] = n3.X; output[o + 12] = n3.Y; output[o + 13] = n3.Z;
        output[o + 14] = x3.X; output[o + 15] = x3.Y; output[o + 16] = x3.Z;
        output[o + 17] = c3.X; output[o + 18] = c3.Y; output[o + 19] = c3.Z;
        output[o + 20] = l4.X; output[o + 21] = l4.Y; output[o + 22] = l4.Z; output[o + 23] = l4.W;
        output[o + 24] = n4.X; output[o + 25] = n4.Y; output[o + 26] = n4.Z; output[o + 27] = n4.W;
        output[o + 28] = x4.X; output[o + 29] = x4.Y; output[o + 30] = x4.Z; output[o + 31] = x4.W;
        output[o + 32] = c4.X; output[o + 33] = c4.Y; output[o + 34] = c4.Z; output[o + 35] = c4.W;
    }
}

static class Program
{
    const int Stride = 36;

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        float nan = float.NaN;
        float[] factors = [1f, 0f, 0.37f, 1f, 0.5f, 0.5f, 1f, 0f];
        Vector4[] first =
        [
            new Vector4(1e8f, 1e8f, 1e8f, 1e8f),
            new Vector4(1e8f, -1e8f, 3f, 1e-8f),
            new Vector4(0.1f, 0.2f, 0.3f, 0.4f),
            new Vector4(-1e9f, 5e-9f, 123456f, 0.5f),
            new Vector4(nan, 1f, -0f, 2f),
            new Vector4(-0f, 0f, -0f, 0f),
            new Vector4(3f, -2f, 5f, nan),
            new Vector4(float.PositiveInfinity, float.NegativeInfinity, -0f, 1f),
        ];
        Vector4[] second =
        [
            new Vector4(1f, 2f, 3f, 4f),
            new Vector4(1f, 1f, 1f, 1f),
            new Vector4(7f, -3f, 5f, 9f),
            new Vector4(3f, -7e-9f, 1f, -0.5f),
            new Vector4(1f, nan, 0f, nan),
            new Vector4(0f, -0f, -0f, 0f),
            new Vector4(4f, -5f, 5f, 1f),
            new Vector4(1f, 2f, 0f, nan),
        ];

        using var firstBuffer = stream.Allocate1D(first);
        using var secondBuffer = stream.Allocate1D(second);
        using var factorBuffer = stream.Allocate1D(factors);
        using var outBuffer = stream.Allocate1D<float>(first.Length * Stride);
        stream.Launch(
            (Index1D)first.Length,
            index => Kernels.VectorKernel(
                index, firstBuffer.View, secondBuffer.View, factorBuffer.View, outBuffer.View));
        stream.Synchronize();
        var actual = outBuffer.GetAsArray1D();

        string[] names =
        [
            "Vector2.Lerp", "Vector2.Min", "Vector2.Max", "Vector2.Clamp",
            "Vector3.Lerp", "Vector3.Min", "Vector3.Max", "Vector3.Clamp",
            "Vector4.Lerp", "Vector4.Min", "Vector4.Max", "Vector4.Clamp",
        ];
        int[] offsets = [0, 2, 4, 6, 8, 11, 14, 17, 20, 24, 28, 32];
        int[] lengths = [2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4];
        bool[] failed = new bool[names.Length];
        for (int i = 0; i < first.Length; i++)
        {
            var a4 = first[i];
            var b4 = second[i];
            float t = factors[i];
            var a3 = new Vector3(a4.X, a4.Y, a4.Z);
            var b3 = new Vector3(b4.X, b4.Y, b4.Z);
            var a2 = new Vector2(a4.X, a4.Y);
            var b2 = new Vector2(b4.X, b4.Y);
            var n2 = Vector2.Min(a2, b2);
            var x2 = Vector2.Max(a2, b2);
            var n3 = Vector3.Min(a3, b3);
            var x3 = Vector3.Max(a3, b3);
            var n4 = Vector4.Min(a4, b4);
            var x4 = Vector4.Max(a4, b4);
            float[][] expected =
            [
                [Vector2.Lerp(a2, b2, t).X, Vector2.Lerp(a2, b2, t).Y],
                [n2.X, n2.Y],
                [x2.X, x2.Y],
                [Vector2.Clamp(a2, n2, x2).X, Vector2.Clamp(a2, n2, x2).Y],
                [Vector3.Lerp(a3, b3, t).X, Vector3.Lerp(a3, b3, t).Y, Vector3.Lerp(a3, b3, t).Z],
                [n3.X, n3.Y, n3.Z],
                [x3.X, x3.Y, x3.Z],
                [Vector3.Clamp(a3, n3, x3).X, Vector3.Clamp(a3, n3, x3).Y, Vector3.Clamp(a3, n3, x3).Z],
                [Vector4.Lerp(a4, b4, t).X, Vector4.Lerp(a4, b4, t).Y, Vector4.Lerp(a4, b4, t).Z, Vector4.Lerp(a4, b4, t).W],
                [n4.X, n4.Y, n4.Z, n4.W],
                [x4.X, x4.Y, x4.Z, x4.W],
                [Vector4.Clamp(a4, n4, x4).X, Vector4.Clamp(a4, n4, x4).Y, Vector4.Clamp(a4, n4, x4).Z, Vector4.Clamp(a4, n4, x4).W],
            ];
            for (int g = 0; g < names.Length; g++)
            {
                bool isLerp = names[g].EndsWith("Lerp");
                for (int k = 0; k < lengths[g]; k++)
                {
                    float e = expected[g][k];
                    float v = actual[i * Stride + offsets[g] + k];
                    // Lerp of general factors may differ in the last bits by a fused
                    // multiply-add; it is exact at 0 and 1
                    bool same = float.IsNaN(e) || float.IsNaN(v)
                        ? float.IsNaN(e) && float.IsNaN(v)
                        : isLerp && t != 0f && t != 1f
                            ? MathF.Abs(e - v) <= 1e-6f * MathF.Max(1f, MathF.Abs(e))
                            : BitConverter.SingleToInt32Bits(e) == BitConverter.SingleToInt32Bits(v);
                    if (same || failed[g])
                        continue;
                    failed[g] = true;
                    Console.WriteLine(
                        $"MISMATCH {names[g]}: case {i} component {k}: " +
                        $"expected {e:R} but got {v:R}");
                }
            }
        }
        for (int g = 0; g < names.Length; g++)
        {
            if (!failed[g])
                Console.WriteLine("OK " + names[g]);
        }
    }
}

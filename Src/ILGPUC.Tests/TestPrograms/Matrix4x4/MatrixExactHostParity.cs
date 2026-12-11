// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MatrixExactHostParity.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: MatrixExactHostParity
// Runs Matrix4x4.Lerp and Matrix3x2.Lerp at t = 0 and t = 1 with elements of very
// different magnitudes, and Matrix3x2.CreateRotation at multiples of a quarter turn,
// slightly off them and outside of [-pi, pi], on the device and compares the results
// with the BCL on the host bit by bit: the interpolation is exact at both ends, and the
// rotation snaps to exact values within 0.001 degrees of a quarter turn (the sine and
// cosine of other angles match to 2e-6).
// Expected output: one "OK <name>" line per group.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static Matrix4x4 Load(ArrayView1D<float, Stride1D.Dense> v, int i)
    {
        Matrix4x4 m = default;
        m.M11 = v[i + 0]; m.M12 = v[i + 1]; m.M13 = v[i + 2]; m.M14 = v[i + 3];
        m.M21 = v[i + 4]; m.M22 = v[i + 5]; m.M23 = v[i + 6]; m.M24 = v[i + 7];
        m.M31 = v[i + 8]; m.M32 = v[i + 9]; m.M33 = v[i + 10]; m.M34 = v[i + 11];
        m.M41 = v[i + 12]; m.M42 = v[i + 13]; m.M43 = v[i + 14]; m.M44 = v[i + 15];
        return m;
    }

    public static void LerpKernel(Index1D index, ArrayView1D<float, Stride1D.Dense> input, ArrayView1D<float, Stride1D.Dense> output)
    {
        // input: 16 floats of a, 16 floats of b, per case; t is 0 for even and 1 for odd cases
        int i = index * 32;
        var a = Load(input, i);
        var b = Load(input, i + 16);
        float t = (index & 1) == 0 ? 0f : 1f;
        var m = Matrix4x4.Lerp(a, b, t);
        var a2 = new Matrix3x2(input[i + 0], input[i + 1], input[i + 2], input[i + 3], input[i + 4], input[i + 5]);
        var b2 = new Matrix3x2(input[i + 16], input[i + 17], input[i + 18], input[i + 19], input[i + 20], input[i + 21]);
        var m2 = Matrix3x2.Lerp(a2, b2, t);
        int o = index * 22;
        output[o + 0] = m.M11; output[o + 1] = m.M12; output[o + 2] = m.M13; output[o + 3] = m.M14;
        output[o + 4] = m.M21; output[o + 5] = m.M22; output[o + 6] = m.M23; output[o + 7] = m.M24;
        output[o + 8] = m.M31; output[o + 9] = m.M32; output[o + 10] = m.M33; output[o + 11] = m.M34;
        output[o + 12] = m.M41; output[o + 13] = m.M42; output[o + 14] = m.M43; output[o + 15] = m.M44;
        output[o + 16] = m2.M11; output[o + 17] = m2.M12; output[o + 18] = m2.M21;
        output[o + 19] = m2.M22; output[o + 20] = m2.M31; output[o + 21] = m2.M32;
    }

    public static void RotationKernel(Index1D index, ArrayView1D<float, Stride1D.Dense> input, ArrayView1D<float, Stride1D.Dense> output)
    {
        var m = Matrix3x2.CreateRotation(input[index]);
        int o = index * 6;
        output[o + 0] = m.M11; output[o + 1] = m.M12; output[o + 2] = m.M21;
        output[o + 3] = m.M22; output[o + 4] = m.M31; output[o + 5] = m.M32;
    }
}

static class Program
{
    static bool Same(float expected, float actual) =>
        float.IsNaN(expected) && float.IsNaN(actual) ||
        BitConverter.SingleToInt32Bits(expected) == BitConverter.SingleToInt32Bits(actual);

    static float[] Row(float scaleA, float scaleB, float seed)
    {
        var values = new float[32];
        for (int k = 0; k < 16; k++)
        {
            values[k] = scaleA * (1f + k * 0.37f + seed);
            values[16 + k] = scaleB * (1f - k * 0.11f + seed);
        }
        return values;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Operands of very different magnitudes, at t = 0 (even) and t = 1 (odd)
        var rows = new[]
        {
            Row(1e8f, 1e-3f, 0f), Row(1e8f, 1e-3f, 0f),
            Row(1e-3f, 1e8f, 0.5f), Row(1e-3f, 1e8f, 0.5f),
            Row(3.7f, -1e6f, 1f), Row(3.7f, -1e6f, 1f),
            Row(-5e7f, 2.5f, 0.1f), Row(-5e7f, 2.5f, 0.1f),
        };
        var lerpInput = new float[rows.Length * 32];
        for (int r = 0; r < rows.Length; r++)
            Array.Copy(rows[r], 0, lerpInput, r * 32, 32);

        using (var input = stream.Allocate1D(lerpInput))
        using (var output = stream.Allocate1D<float>(rows.Length * 22))
        {
            stream.Launch(
                (Index1D)rows.Length,
                index => Kernels.LerpKernel(index, input.View, output.View));
            stream.Synchronize();
            var actual = output.GetAsArray1D();
            bool ok = true;
            for (int r = 0; r < rows.Length; r++)
            {
                var v = rows[r];
                var a = new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
                var b = new Matrix4x4(v[16], v[17], v[18], v[19], v[20], v[21], v[22], v[23], v[24], v[25], v[26], v[27], v[28], v[29], v[30], v[31]);
                float t = (r & 1) == 0 ? 0f : 1f;
                var m = Matrix4x4.Lerp(a, b, t);
                var m2 = Matrix3x2.Lerp(
                    new Matrix3x2(v[0], v[1], v[2], v[3], v[4], v[5]),
                    new Matrix3x2(v[16], v[17], v[18], v[19], v[20], v[21]),
                    t);
                float[] expected =
                [
                    m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                    m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44,
                    m2.M11, m2.M12, m2.M21, m2.M22, m2.M31, m2.M32,
                ];
                for (int k = 0; k < 22; k++)
                {
                    if (Same(expected[k], actual[r * 22 + k]))
                        continue;
                    Console.WriteLine($"MISMATCH Lerp: case {r} value {k}: expected {expected[k]:R} but got {actual[r * 22 + k]:R}");
                    ok = false;
                    break;
                }
            }
            if (ok)
                Console.WriteLine("OK Lerp");
        }

        float pi = MathF.PI;
        float[] angles =
        [
            0f, pi / 2f, pi, -pi / 2f, 3f * pi / 2f, 2f * pi, -pi, 4f * pi,
            pi / 2f + 1e-6f, pi / 2f - 1e-6f, pi - 1e-6f, -pi / 2f + 1e-6f, 1e-6f, -1e-6f,
            pi / 2f + 1e-3f, 1f, -2f, 7f, -4f, 100f,
        ];
        using (var input = stream.Allocate1D(angles))
        using (var output = stream.Allocate1D<float>(angles.Length * 6))
        {
            stream.Launch(
                (Index1D)angles.Length,
                index => Kernels.RotationKernel(index, input.View, output.View));
            stream.Synchronize();
            var actual = output.GetAsArray1D();
            bool ok = true;
            for (int r = 0; r < angles.Length; r++)
            {
                var m = Matrix3x2.CreateRotation(angles[r]);
                float[] expected = [m.M11, m.M12, m.M21, m.M22, m.M31, m.M32];
                // The snapped values are exact; the sine and cosine of other angles
                // may differ in the last bit between devices
                bool snapped = MathF.Abs(m.M11) == 0f || MathF.Abs(m.M11) == 1f;
                for (int k = 0; k < 6; k++)
                {
                    if (Same(expected[k], actual[r * 6 + k]) ||
                        !snapped && MathF.Abs(expected[k] - actual[r * 6 + k]) <= 2e-6f)
                    {
                        continue;
                    }
                    Console.WriteLine($"MISMATCH Rotation: angle {angles[r]:R} value {k}: expected {expected[k]:R} but got {actual[r * 6 + k]:R}");
                    ok = false;
                    break;
                }
            }
            if (ok)
                Console.WriteLine("OK Rotation");
        }
    }
}

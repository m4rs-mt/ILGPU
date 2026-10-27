// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Matrix4x4DecomposeIterativeCases.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: Matrix4x4DecomposeIterativeCases
// TryDecomposeIterative is a managed method that runs unchanged on the host and the
// device. The program decomposes rotations in every Shepperd branch, reflections,
// sheared (non-orthogonal), singular and drifted matrices, and matrices whose
// iteration budget is exhausted, and checks:
//   Parity:         the device result equals the host result, including the flag.
//   Reconstruction: for matrices with orthogonal rows, scale and rotation compose
//                   to the input (scale * rotation, the row-vector convention).
//   Rotation:       the rotation is a unit quaternion whenever the iteration has
//                   converged and the flag is set, also for sheared input.
//   Singular:       a matrix with a zero row is reported as failed.
//   NaN:            a matrix with a NaN element is reported as failed.
// Expected output: one "OK <name>" line per check.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Numerics;
using ILGPU.Runtime;

static class Kernels
{
    public static void DecomposeIterativeKernel(
        Index1D index,
        ArrayView1D<Matrix4x4, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> iterations,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        bool ok = input[index].TryDecomposeIterative(
            out var scale, out var rot, out var trans, 1e-6f, iterations[index]);
        int o = index * 11;
        output[o + 0] = ok ? 1f : 0f;
        output[o + 1] = scale.X;
        output[o + 2] = scale.Y;
        output[o + 3] = scale.Z;
        output[o + 4] = rot.X;
        output[o + 5] = rot.Y;
        output[o + 6] = rot.Z;
        output[o + 7] = rot.W;
        output[o + 8] = trans.X;
        output[o + 9] = trans.Y;
        output[o + 10] = trans.Z;
    }
}

static class Program
{
    const int Stride = 11;

    static bool Close(float expected, float actual, float tolerance) =>
        float.IsNaN(expected) || float.IsNaN(actual)
            ? float.IsNaN(expected) && float.IsNaN(actual)
            : MathF.Abs(expected - actual) <= tolerance + tolerance * MathF.Abs(expected);

    static Matrix4x4 Trs(Vector3 scale, Quaternion rotation, Vector3 translation) =>
        Matrix4x4.CreateScale(scale)
        * Matrix4x4.CreateFromQuaternion(rotation)
        * Matrix4x4.CreateTranslation(translation);

    static Quaternion Rot(Vector3 axis, float degrees) =>
        Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), degrees * MathF.PI / 180f);

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var t = new Vector3(10f, -20f, 30f);
        var shear = Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitY, 30f), t);
        shear.M13 += 1.5f;
        shear.M21 += 0.75f;
        var drifted = Trs(new Vector3(1f, 1f, 1f), Rot(new Vector3(1f, 2f, 3f), 33f), t);
        drifted.M12 += 0.01f;
        drifted.M31 -= 0.02f;
        var zeroRow = Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitZ, 40f), t);
        zeroRow.M21 = zeroRow.M22 = zeroRow.M23 = 0f;
        var nan = Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitX, 20f), t);
        nan.M23 = float.NaN;

        // The first ten matrices have orthogonal rows
        Matrix4x4[] input =
        [
            Trs(new Vector3(2f, 3f, 4f), Quaternion.Identity, t),
            Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitX, 170f), t),
            Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitY, 170f), t),
            Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitZ, 170f), t),
            Trs(new Vector3(3f, 2f, 1f), Rot(new Vector3(1f, 2f, 3f), 100f), t),
            Trs(new Vector3(1f, 5f, 2f), Rot(new Vector3(-1f, 2f, 1f), 140f), t),
            Trs(new Vector3(-2f, 3f, 4f), Rot(new Vector3(1f, 1f, 0f), 50f), t),
            Trs(new Vector3(2f, 3f, -4f), Rot(new Vector3(0f, 1f, 1f), 50f), t),
            Trs(new Vector3(2f, -5f, 1f), Rot(new Vector3(1f, 0f, 1f), 120f), t),
            Trs(new Vector3(-2f, -3f, -4f), Rot(new Vector3(1f, 1f, 1f), 75f), t),
            shear,
            drifted,
            zeroRow,
            // Budget exhausted after a single iteration
            Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitY, 30f), t),
            shear,
            nan,
        ];
        int[] iterations = [16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 1, 2, 16];
        const int Orthogonal = 10;
        const int ZeroRow = 12;
        const int Converged = 13;
        const int NaN = 15;

        using var inBuffer = stream.Allocate1D(input);
        using var iterationBuffer = stream.Allocate1D(iterations);
        using var outBuffer = stream.Allocate1D<float>(input.Length * Stride);
        stream.Launch(
            (Index1D)input.Length,
            index => Kernels.DecomposeIterativeKernel(
                index, inBuffer.View, iterationBuffer.View, outBuffer.View));
        stream.Synchronize();
        var actual = outBuffer.GetAsArray1D();

        // Parity with the host
        string? parity = null;
        for (int i = 0; i < input.Length && parity is null; i++)
        {
            bool ok = input[i].TryDecomposeIterative(
                out var s, out var r, out var tr, 1e-6f, iterations[i]);
            float[] expected = [ok ? 1f : 0f, s.X, s.Y, s.Z, r.X, r.Y, r.Z, r.W, tr.X, tr.Y, tr.Z];
            for (int k = 0; k < Stride; k++)
            {
                if (!Close(expected[k], actual[i * Stride + k], 2e-3f))
                {
                    parity = $"case {i} value {k}: expected {expected[k]:R} but got {actual[i * Stride + k]:R}";
                    break;
                }
            }
        }
        Console.WriteLine(parity is null ? "OK Parity" : "MISMATCH Parity: " + parity);

        // Reconstruction of the device result
        string? reconstruction = null;
        for (int i = 0; i < Orthogonal && reconstruction is null; i++)
        {
            int o = i * Stride;
            var composed =
                Matrix4x4.CreateScale(actual[o + 1], actual[o + 2], actual[o + 3])
                * Matrix4x4.CreateFromQuaternion(
                    new Quaternion(actual[o + 4], actual[o + 5], actual[o + 6], actual[o + 7]));
            float[] e = [
                input[i].M11, input[i].M12, input[i].M13, input[i].M21, input[i].M22,
                input[i].M23, input[i].M31, input[i].M32, input[i].M33];
            float[] v = [
                composed.M11, composed.M12, composed.M13, composed.M21, composed.M22,
                composed.M23, composed.M31, composed.M32, composed.M33];
            for (int k = 0; k < e.Length; k++)
            {
                if (actual[o] != 1f || !Close(e[k], v[k], 2e-3f))
                {
                    reconstruction = $"case {i} element {k}: expected {e[k]:R} but got {v[k]:R} (flag {actual[o]})";
                    break;
                }
            }
        }
        Console.WriteLine(reconstruction is null ? "OK Reconstruction" : "MISMATCH Reconstruction: " + reconstruction);

        // Unit rotations of the converged results, also for sheared input; the result
        // of an exhausted budget is only an approximation
        string? rotation = null;
        for (int i = 0; i < Converged && rotation is null; i++)
        {
            if (i == ZeroRow || actual[i * Stride] != 1f)
                continue;
            float length = new Quaternion(
                actual[i * Stride + 4], actual[i * Stride + 5],
                actual[i * Stride + 6], actual[i * Stride + 7]).Length();
            if (!Close(1f, length, 2e-3f))
                rotation = $"case {i}: length {length:R}";
        }
        Console.WriteLine(rotation is null ? "OK Rotation" : "MISMATCH Rotation: " + rotation);

        Console.WriteLine(
            actual[ZeroRow * Stride] == 0f ? "OK Singular" : "MISMATCH Singular: flag is set");
        Console.WriteLine(
            actual[NaN * Stride] == 0f ? "OK NaN" : "MISMATCH NaN: flag is set");
    }
}

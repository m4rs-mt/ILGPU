// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Matrix4x4HostParity.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: Matrix4x4HostParity
// Runs the System.Numerics matrix entry points that kernels compile from their ILGPU
// reimplementations on the device and compares every result, including the returned
// success flag, with the BCL on the host: Decompose (rotation in every Shepperd branch,
// all scale orders, reflections, sheared and degenerate input), Invert (regular,
// singular and tiny matrices), CreatePerspectiveFieldOfView with a finite and an
// infinite far plane, and Plane.Transform by a singular matrix.
// Expected output: one "OK <name>" line per group.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void DecomposeKernel(
        Index1D index,
        ArrayView1D<Matrix4x4, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        bool ok = Matrix4x4.Decompose(input[index], out var scale, out var rot, out var trans);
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

    public static void InvertKernel(
        Index1D index,
        ArrayView1D<Matrix4x4, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        bool ok = Matrix4x4.Invert(input[index], out var m);
        int o = index * 17;
        output[o + 0] = ok ? 1f : 0f;
        output[o + 1] = m.M11; output[o + 2] = m.M12; output[o + 3] = m.M13; output[o + 4] = m.M14;
        output[o + 5] = m.M21; output[o + 6] = m.M22; output[o + 7] = m.M23; output[o + 8] = m.M24;
        output[o + 9] = m.M31; output[o + 10] = m.M32; output[o + 11] = m.M33; output[o + 12] = m.M34;
        output[o + 13] = m.M41; output[o + 14] = m.M42; output[o + 15] = m.M43; output[o + 16] = m.M44;
    }

    public static void PerspectiveKernel(
        Index1D index,
        ArrayView1D<Vector4, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        var p = input[index];
        var m = Matrix4x4.CreatePerspectiveFieldOfView(p.X, p.Y, p.Z, p.W);
        int o = index * 16;
        output[o + 0] = m.M11; output[o + 1] = m.M12; output[o + 2] = m.M13; output[o + 3] = m.M14;
        output[o + 4] = m.M21; output[o + 5] = m.M22; output[o + 6] = m.M23; output[o + 7] = m.M24;
        output[o + 8] = m.M31; output[o + 9] = m.M32; output[o + 10] = m.M33; output[o + 11] = m.M34;
        output[o + 12] = m.M41; output[o + 13] = m.M42; output[o + 14] = m.M43; output[o + 15] = m.M44;
    }

    public static void PlaneTransformKernel(
        Index1D index,
        ArrayView1D<Matrix4x4, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output)
    {
        var plane = new Plane(new Vector4(1f, 2f, 3f, 4f));
        var t = Plane.Transform(plane, input[index]);
        int o = index * 4;
        output[o + 0] = t.Normal.X;
        output[o + 1] = t.Normal.Y;
        output[o + 2] = t.Normal.Z;
        output[o + 3] = t.D;
    }
}

static class Program
{
    static bool Close(float expected, float actual)
    {
        if (float.IsNaN(expected) || float.IsNaN(actual))
            return float.IsNaN(expected) && float.IsNaN(actual);
        if (float.IsInfinity(expected) || float.IsInfinity(actual))
            return expected == actual;
        return MathF.Abs(expected - actual) <= 2e-3f + 2e-3f * MathF.Abs(expected);
    }

    static void Verify(string name, float[] expected, float[] actual, int stride)
    {
        for (int i = 0; i < expected.Length; i++)
        {
            if (Close(expected[i], actual[i]))
                continue;
            Console.WriteLine(
                $"MISMATCH {name}: case {i / stride} value {i % stride}: " +
                $"expected {expected[i]:R} but got {actual[i]:R}");
            return;
        }
        Console.WriteLine("OK " + name);
    }

    static Matrix4x4 Trs(Vector3 scale, Quaternion rotation, Vector3 translation) =>
        Matrix4x4.CreateScale(scale)
        * Matrix4x4.CreateFromQuaternion(rotation)
        * Matrix4x4.CreateTranslation(translation);

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var t = new Vector3(10f, -20f, 30f);
        Quaternion Rot(Vector3 axis, float degrees) =>
            Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), degrees * MathF.PI / 180f);

        var shear = Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitY, 30f), t);
        shear.M13 += 1.5f;
        var zeroRow = Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitZ, 40f), t);
        zeroRow.M21 = zeroRow.M22 = zeroRow.M23 = 0f;
        var twoZeroRows = Matrix4x4.CreateScale(2f, 0f, 0f) * Matrix4x4.CreateTranslation(t);
        var onlyTranslation = Matrix4x4.CreateTranslation(t);
        onlyTranslation.M11 = onlyTranslation.M22 = onlyTranslation.M33 = 0f;

        Matrix4x4[] decompose =
        [
            Trs(new Vector3(2f, 3f, 4f), Quaternion.Identity, t),
            Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitX, 170f), t),
            Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitY, 170f), t),
            Trs(new Vector3(2f, 3f, 4f), Rot(Vector3.UnitZ, 170f), t),
            Trs(new Vector3(3f, 2f, 1f), Rot(new Vector3(1f, 2f, 3f), 100f), t),
            Trs(new Vector3(4f, 2f, 3f), Rot(Vector3.UnitY, 30f), t),
            Trs(new Vector3(2f, 4f, 3f), Rot(Vector3.UnitY, 30f), t),
            Trs(new Vector3(3f, 2f, 4f), Rot(Vector3.UnitY, 30f), t),
            Trs(new Vector3(2f, 4f, 3f), Rot(Vector3.UnitX, 60f), t),
            Trs(new Vector3(-2f, 3f, 4f), Rot(new Vector3(1f, 1f, 0f), 50f), t),
            Trs(new Vector3(2f, 3f, -4f), Rot(new Vector3(0f, 1f, 1f), 50f), t),
            Trs(new Vector3(2f, -5f, 1f), Rot(new Vector3(1f, 0f, 1f), 50f), t),
            shear,
            zeroRow,
            twoZeroRows,
            onlyTranslation,
        ];
        using (var inBuffer = stream.Allocate1D(decompose))
        using (var outBuffer = stream.Allocate1D<float>(decompose.Length * 11))
        {
            stream.Launch(
                (Index1D)decompose.Length,
                index => Kernels.DecomposeKernel(index, inBuffer.View, outBuffer.View));
            stream.Synchronize();
            Verify("Decompose", HostDecompose(decompose), outBuffer.GetAsArray1D(), 11);
        }

        // Integer entries keep every product exact, so that the determinant is exactly
        // zero with and without fused multiply-adds
        var singular = new Matrix4x4(
            1f, 2f, 3f, 4f,
            5f, 6f, 7f, 8f,
            5f, 6f, 7f, 8f,
            0f, 1f, 0f, 1f);
        Matrix4x4[] invert =
        [
            Trs(new Vector3(2f, 3f, 4f), Rot(new Vector3(1f, 2f, 3f), 70f), t),
            Matrix4x4.CreatePerspectiveFieldOfView(1f, 1.5f, 0.5f, 50f),
            Matrix4x4.Identity,
            singular,
            new Matrix4x4(),
            // The determinant 1e-33 is far above float.Epsilon, so that the matrix is invertible
            Matrix4x4.CreateScale(1e-11f),
        ];
        using var invertBuffer = stream.Allocate1D(invert);
        using (var outBuffer = stream.Allocate1D<float>(invert.Length * 17))
        {
            stream.Launch(
                (Index1D)invert.Length,
                index => Kernels.InvertKernel(index, invertBuffer.View, outBuffer.View));
            stream.Synchronize();
            Verify("Invert", HostInvert(invert), outBuffer.GetAsArray1D(), 17);
        }

        Vector4[] perspective =
        [
            new Vector4(1f, 1.5f, 0.1f, 100f),
            new Vector4(0.8f, 1f, 1f, 10f),
            new Vector4(1f, 1.5f, 0.1f, float.PositiveInfinity),
            new Vector4(0.5f, 2f, 1f, float.PositiveInfinity),
        ];
        using (var inBuffer = stream.Allocate1D(perspective))
        using (var outBuffer = stream.Allocate1D<float>(perspective.Length * 16))
        {
            stream.Launch(
                (Index1D)perspective.Length,
                index => Kernels.PerspectiveKernel(index, inBuffer.View, outBuffer.View));
            stream.Synchronize();
            Verify("Perspective", HostPerspective(perspective), outBuffer.GetAsArray1D(), 16);
        }

        using (var outBuffer = stream.Allocate1D<float>(invert.Length * 4))
        {
            stream.Launch(
                (Index1D)invert.Length,
                index => Kernels.PlaneTransformKernel(index, invertBuffer.View, outBuffer.View));
            stream.Synchronize();
            Verify("PlaneTransform", HostPlaneTransform(invert), outBuffer.GetAsArray1D(), 4);
        }
    }

    static float[] HostDecompose(Matrix4x4[] input)
    {
        var result = new float[input.Length * 11];
        for (int i = 0; i < input.Length; i++)
        {
            bool ok = Matrix4x4.Decompose(input[i], out var s, out var r, out var t);
            float[] values = [ok ? 1f : 0f, s.X, s.Y, s.Z, r.X, r.Y, r.Z, r.W, t.X, t.Y, t.Z];
            values.CopyTo(result, i * 11);
        }
        return result;
    }

    static float[] HostInvert(Matrix4x4[] input)
    {
        var result = new float[input.Length * 17];
        for (int i = 0; i < input.Length; i++)
        {
            bool ok = Matrix4x4.Invert(input[i], out var m);
            float[] values =
            [
                ok ? 1f : 0f,
                m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44,
            ];
            values.CopyTo(result, i * 17);
        }
        return result;
    }

    static float[] HostPerspective(Vector4[] input)
    {
        var result = new float[input.Length * 16];
        for (int i = 0; i < input.Length; i++)
        {
            var p = input[i];
            var m = Matrix4x4.CreatePerspectiveFieldOfView(p.X, p.Y, p.Z, p.W);
            float[] values =
            [
                m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44,
            ];
            values.CopyTo(result, i * 16);
        }
        return result;
    }

    static float[] HostPlaneTransform(Matrix4x4[] input)
    {
        var result = new float[input.Length * 4];
        for (int i = 0; i < input.Length; i++)
        {
            var t = Plane.Transform(new Plane(new Vector4(1f, 2f, 3f, 4f)), input[i]);
            float[] values = [t.Normal.X, t.Normal.Y, t.Normal.Z, t.D];
            values.CopyTo(result, i * 4);
        }
        return result;
    }
}

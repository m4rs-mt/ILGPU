// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RemapHostParity.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: RemapHostParity
// Runs the Matrix4x4, Quaternion, Matrix3x2 and Plane entry points that kernels compile
// from their ILGPU reimplementations on the device and compares the result of every
// entry point with the BCL on the host. Both sides call the same functions, which the
// host runs with System.Numerics. The operations are grouped, every group is one kernel.
// Expected output: one "OK <group>" line per group.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

// Twelve inputs of the operations: A-D and E-H are quaternions or vectors, I-K is a
// vector and L is a parameter.
struct Case
{
    public float A, B, C, D, E, F, G, H, I, J, K, L;

    public Case(params float[] v)
    {
        A = v[0]; B = v[1]; C = v[2]; D = v[3]; E = v[4]; F = v[5];
        G = v[6]; H = v[7]; I = v[8]; J = v[9]; K = v[10]; L = v[11];
    }
}

static class Ops
{
    // Results are returned in the fields of a matrix, so that all operations have
    // the same shape: the values of the operation in order, then 1 or 0 for the
    // returned flag of operations that have one in M44.
    public static Matrix4x4 Pack(float v0, float v1 = 0f, float v2 = 0f, float v3 = 0f, float v4 = 0f, float v5 = 0f)
    {
        Matrix4x4 r = default;
        r.M11 = v0; r.M12 = v1; r.M13 = v2; r.M14 = v3; r.M21 = v4; r.M22 = v5;
        return r;
    }

    public static Matrix4x4 Pack(Quaternion q) => Pack(q.X, q.Y, q.Z, q.W);

    public static Matrix4x4 Pack(Plane p) => Pack(p.Normal.X, p.Normal.Y, p.Normal.Z, p.D);

    public static Matrix4x4 Pack(Matrix3x2 m, bool ok)
    {
        Matrix4x4 r = Pack(m.M11, m.M12, m.M21, m.M22, m.M31, m.M32);
        r.M44 = ok ? 1f : 0f;
        return r;
    }

    static Quaternion Q1(Case c) => Quaternion.Normalize(new Quaternion(c.A, c.B, c.C, c.D));
    static Quaternion Q2(Case c) => Quaternion.Normalize(new Quaternion(c.E, c.F, c.G, c.H));
    static Vector3 V(Case c) => new Vector3(c.I, c.J, c.K);
    static Matrix4x4 Trs(Quaternion q, Vector3 t) =>
        Matrix4x4.CreateScale(2f, 3f, 4f) * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(t);
    static Plane P(Case c) => Plane.Normalize(new Plane(c.I, c.J, c.K, c.H));
    static Matrix3x2 M(Case c) => new Matrix3x2(c.A, c.B, c.C, c.D, c.E, c.F);
    static Matrix3x2 M2(Case c) => new Matrix3x2(c.G, c.H, c.I, c.J, c.K, c.L);

    // Matrix4x4
    public static Matrix4x4 LookAt(Case c) => Matrix4x4.CreateLookAt(V(c), new Vector3(c.A, c.B, c.C), Vector3.UnitY);
    public static Matrix4x4 YawPitchRoll(Case c) => Matrix4x4.CreateFromYawPitchRoll(c.A, c.B, c.C);
    public static Matrix4x4 AxisAngle(Case c) => Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(V(c)), c.L);
    public static Matrix4x4 FromQuaternion(Case c) => Matrix4x4.CreateFromQuaternion(Q1(c));
    public static Matrix4x4 MatrixLerp(Case c) => Matrix4x4.Lerp(Trs(Q1(c), V(c)), Trs(Q2(c), -V(c)), c.L);
    public static Matrix4x4 TransformQuaternion(Case c) => Matrix4x4.Transform(Trs(Q1(c), V(c)), Q2(c));
    public static Matrix4x4 Determinant(Case c) => Pack(Trs(Q1(c), V(c)).GetDeterminant());
    public static Matrix4x4 Rotations(Case c) => Matrix4x4.CreateRotationX(c.A) * Matrix4x4.CreateRotationY(c.B) * Matrix4x4.CreateRotationZ(c.C);
    public static Matrix4x4 MatrixMultiply(Case c) => Trs(Q1(c), V(c)) * Trs(Q2(c), -V(c));
    public static Matrix4x4 MatrixTranspose(Case c) => Matrix4x4.Transpose(Trs(Q1(c), V(c)));

    // Quaternion
    public static Matrix4x4 Slerp(Case c) => Pack(Quaternion.Slerp(Q1(c), Q2(c), c.L));
    public static Matrix4x4 QuaternionLerp(Case c) => Pack(Quaternion.Lerp(Q1(c), Q2(c), c.L));
    public static Matrix4x4 Concatenate(Case c) => Pack(Quaternion.Concatenate(Q1(c), Q2(c)));
    public static Matrix4x4 Inverse(Case c) => Pack(Quaternion.Inverse(new Quaternion(c.A, c.B, c.C, c.D)));
    public static Matrix4x4 Conjugate(Case c) => Pack(Quaternion.Conjugate(Q1(c)));
    public static Matrix4x4 QuaternionDot(Case c) => Pack(Quaternion.Dot(Q1(c), Q2(c)));
    public static Matrix4x4 QuaternionLength(Case c) => Pack(new Quaternion(c.A, c.B, c.C, c.D).Length());
    public static Matrix4x4 QuaternionMultiply(Case c) => Pack(Q1(c) * Q2(c));
    public static Matrix4x4 QuaternionDivide(Case c) => Pack(Q1(c) / Q2(c));
    public static Matrix4x4 QuaternionFromMatrix(Case c) => Pack(Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateFromQuaternion(Q1(c))));
    public static Matrix4x4 QuaternionFromYawPitchRoll(Case c) => Pack(Quaternion.CreateFromYawPitchRoll(c.A, c.B, c.C));
    public static Matrix4x4 QuaternionFromAxisAngle(Case c) => Pack(Quaternion.CreateFromAxisAngle(Vector3.Normalize(V(c)), c.L));

    // Matrix3x2
    public static Matrix4x4 Invert3x2(Case c)
    {
        bool ok = Matrix3x2.Invert(M(c), out var m);
        return Pack(m, ok);
    }
    public static Matrix4x4 Determinant3x2(Case c) => Pack(M(c).GetDeterminant());
    public static Matrix4x4 Lerp3x2(Case c) => Pack(Matrix3x2.Lerp(M(c), M2(c), 0.25f), true);
    public static Matrix4x4 Multiply3x2(Case c) => Pack(M(c) * M2(c), true);
    public static Matrix4x4 Subtract3x2(Case c) => Pack(M(c) - M2(c), true);
    public static Matrix4x4 Scale3x2(Case c) => Pack(M(c) * c.L, true);
    public static Matrix4x4 Rotation3x2(Case c) => Pack(Matrix3x2.CreateRotation(c.L), true);
    public static Matrix4x4 Create3x2(Case c) => Pack(Matrix3x2.CreateScale(c.A, c.B) * Matrix3x2.CreateTranslation(c.C, c.D), true);

    // Plane
    public static Matrix4x4 PlaneNormalize(Case c) => Pack(Plane.Normalize(new Plane(c.I, c.J, c.K, c.H)));
    public static Matrix4x4 DotCoordinate(Case c) => Pack(Plane.DotCoordinate(P(c), V(c)));
    public static Matrix4x4 DotNormal(Case c) => Pack(Plane.DotNormal(P(c), V(c)));
    public static Matrix4x4 PlaneTransformQuaternion(Case c) => Pack(Plane.Transform(P(c), Q2(c)));
    public static Matrix4x4 PlaneTransformMatrix(Case c) => Pack(Plane.Transform(P(c), Trs(Q2(c), V(c))));
    public static Matrix4x4 FromVertices(Case c) => Pack(Plane.CreateFromVertices(new Vector3(c.A, c.B, c.C), new Vector3(c.E, c.F, c.G), V(c)));
    public static Matrix4x4 PlaneDot(Case c) => Pack(Plane.Dot(P(c), new Vector4(c.E, c.F, c.G, c.H)));
}

static class Kernels
{
    static void Put(ArrayView1D<float, Stride1D.Dense> o, int at, Matrix4x4 m)
    {
        o[at + 0] = m.M11; o[at + 1] = m.M12; o[at + 2] = m.M13; o[at + 3] = m.M14;
        o[at + 4] = m.M21; o[at + 5] = m.M22; o[at + 6] = m.M23; o[at + 7] = m.M24;
        o[at + 8] = m.M31; o[at + 9] = m.M32; o[at + 10] = m.M33; o[at + 11] = m.M34;
        o[at + 12] = m.M41; o[at + 13] = m.M42; o[at + 14] = m.M43; o[at + 15] = m.M44;
    }

    public static void Matrix4x4Kernel(Index1D index, ArrayView1D<Case, Stride1D.Dense> input, ArrayView1D<float, Stride1D.Dense> output)
    {
        var c = input[index];
        int b = index * 16 * 10;
        Put(output, b + 16 * 0, Ops.LookAt(c));
        Put(output, b + 16 * 1, Ops.YawPitchRoll(c));
        Put(output, b + 16 * 2, Ops.AxisAngle(c));
        Put(output, b + 16 * 3, Ops.FromQuaternion(c));
        Put(output, b + 16 * 4, Ops.MatrixLerp(c));
        Put(output, b + 16 * 5, Ops.TransformQuaternion(c));
        Put(output, b + 16 * 6, Ops.Determinant(c));
        Put(output, b + 16 * 7, Ops.Rotations(c));
        Put(output, b + 16 * 8, Ops.MatrixMultiply(c));
        Put(output, b + 16 * 9, Ops.MatrixTranspose(c));
    }

    public static void QuaternionKernel(Index1D index, ArrayView1D<Case, Stride1D.Dense> input, ArrayView1D<float, Stride1D.Dense> output)
    {
        var c = input[index];
        int b = index * 16 * 12;
        Put(output, b + 16 * 0, Ops.Slerp(c));
        Put(output, b + 16 * 1, Ops.QuaternionLerp(c));
        Put(output, b + 16 * 2, Ops.Concatenate(c));
        Put(output, b + 16 * 3, Ops.Inverse(c));
        Put(output, b + 16 * 4, Ops.Conjugate(c));
        Put(output, b + 16 * 5, Ops.QuaternionDot(c));
        Put(output, b + 16 * 6, Ops.QuaternionLength(c));
        Put(output, b + 16 * 7, Ops.QuaternionMultiply(c));
        Put(output, b + 16 * 8, Ops.QuaternionDivide(c));
        Put(output, b + 16 * 9, Ops.QuaternionFromMatrix(c));
        Put(output, b + 16 * 10, Ops.QuaternionFromYawPitchRoll(c));
        Put(output, b + 16 * 11, Ops.QuaternionFromAxisAngle(c));
    }

    public static void Matrix3x2Kernel(Index1D index, ArrayView1D<Case, Stride1D.Dense> input, ArrayView1D<float, Stride1D.Dense> output)
    {
        var c = input[index];
        int b = index * 16 * 8;
        Put(output, b + 16 * 0, Ops.Invert3x2(c));
        Put(output, b + 16 * 1, Ops.Determinant3x2(c));
        Put(output, b + 16 * 2, Ops.Lerp3x2(c));
        Put(output, b + 16 * 3, Ops.Multiply3x2(c));
        Put(output, b + 16 * 4, Ops.Subtract3x2(c));
        Put(output, b + 16 * 5, Ops.Scale3x2(c));
        Put(output, b + 16 * 6, Ops.Rotation3x2(c));
        Put(output, b + 16 * 7, Ops.Create3x2(c));
    }

    public static void PlaneKernel(Index1D index, ArrayView1D<Case, Stride1D.Dense> input, ArrayView1D<float, Stride1D.Dense> output)
    {
        var c = input[index];
        int b = index * 16 * 7;
        Put(output, b + 16 * 0, Ops.PlaneNormalize(c));
        Put(output, b + 16 * 1, Ops.DotCoordinate(c));
        Put(output, b + 16 * 2, Ops.DotNormal(c));
        Put(output, b + 16 * 3, Ops.PlaneTransformQuaternion(c));
        Put(output, b + 16 * 4, Ops.PlaneTransformMatrix(c));
        Put(output, b + 16 * 5, Ops.FromVertices(c));
        Put(output, b + 16 * 6, Ops.PlaneDot(c));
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

    static void Verify(string group, (string Name, Func<Case, Matrix4x4> Op)[] ops, Case[] cases, float[] actual)
    {
        bool ok = true;
        for (int i = 0; i < cases.Length; i++)
        {
            for (int o = 0; o < ops.Length; o++)
            {
                var m = ops[o].Op(cases[i]);
                float[] expected =
                [
                    m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                    m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44,
                ];
                for (int v = 0; v < 16; v++)
                {
                    float got = actual[(i * ops.Length + o) * 16 + v];
                    if (Close(expected[v], got))
                        continue;
                    Console.WriteLine(
                        $"MISMATCH {group}.{ops[o].Name}: case {i} value {v}: " +
                        $"expected {expected[v]:R} but got {got:R}");
                    ok = false;
                    break;
                }
            }
        }
        if (ok)
            Console.WriteLine("OK " + group);
    }

    // Quaternion and vector inputs that are far from zero, with every branch of the
    // rotation matrix to quaternion conversion, quaternions with a negative dot
    // product and (nearly) equal quaternions for the interpolation
    static Case[] RotationCases() =>
    [
        new Case(0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 1f, 2f, 3f, 0.5f),
        new Case(0.1f, 0.2f, 0.3f, 0.9f, 0.5f, -0.2f, 0.1f, 0.7f, -3f, 1f, 2f, 0.25f),
        new Case(1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 2f, -1f, 0.5f, 1f),
        new Case(0f, 1f, 0f, 0f, 0f, 0f, 1f, 0f, 0.5f, 4f, -2f, 0f),
        new Case(0f, 0f, 1f, 0f, 1f, 1f, 0f, 0f, -1f, -1f, 3f, 0.75f),
        new Case(0.3f, -0.4f, 0.5f, 0.6f, -0.3f, 0.4f, -0.5f, -0.6f, 1f, 1f, 1f, 0.4f),
        new Case(0.3f, 0.4f, 0.5f, 0.6f, 0.3f, 0.4f, 0.5f, 0.6000001f, 2f, 3f, 1f, 0.6f),
        new Case(0.9f, 0.1f, 0.0f, 0.2f, 0.7f, 0.6f, 0.3f, 0.1f, 4f, 3f, -2f, 0.9f),
        new Case(0.2f, 0.9f, 0.1f, 0.1f, -0.4f, 0.8f, 0.2f, 0.3f, 0.3f, 2f, 5f, 0.1f),
        new Case(0.1f, 0.1f, 0.9f, 0.2f, 0.4f, 0.1f, 0.7f, -0.5f, 1f, -2f, 1f, 0.35f),
        new Case(1.2f, -0.7f, 0.4f, 0.3f, 0.2f, 0.4f, -0.8f, 0.9f, 3f, 1f, 4f, 1.5f),
        new Case(2f, 1f, 0.5f, -1f, -2f, 0.5f, 1f, 1f, 0f, 0f, 1f, 2.5f),
    ];

    static Case[] Matrix3x2Cases() =>
    [
        new Case(1f, 0f, 0f, 1f, 0f, 0f, 2f, 1f, 3f, 4f, 1f, 2f),
        new Case(2f, 1f, -1f, 3f, 4f, -2f, 0.5f, 2f, 1f, 1f, 3f, -1f),
        new Case(0.5f, 0.25f, 0.75f, 1.5f, -3f, 2f, 1f, 1f, 1f, 0f, 2f, 1f),
        // Singular: the determinant is exactly zero
        new Case(1f, 2f, 2f, 4f, 5f, 6f, 1f, 0f, 0f, 1f, 0f, 0f),
        new Case(0f, 0f, 0f, 0f, 0f, 0f, 1f, 2f, 3f, 4f, 5f, 6f),
        // Tiny: the determinant 1e-30 is far above float.Epsilon, so that the matrix is invertible
        new Case(1e-15f, 0f, 0f, 1e-15f, 3f, 4f, 1f, 2f, 3f, 4f, 5f, 6f),
        new Case(1e10f, 0f, 0f, 1e10f, 3f, 4f, 1f, 2f, 3f, 4f, 5f, 6f),
        new Case(0.3f, 1.2f, 0f, 0f, 1f, 1f, 1f, 2f, 3f, 4f, 5f, 6f),
    ];

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var rotations = RotationCases();
        var matrices = Matrix3x2Cases();
        using var rotationInput = stream.Allocate1D(rotations);
        using var matrixInput = stream.Allocate1D(matrices);

        using (var output = stream.Allocate1D<float>(rotations.Length * 10 * 16))
        {
            stream.Launch(
                (Index1D)rotations.Length,
                index => Kernels.Matrix4x4Kernel(index, rotationInput.View, output.View));
            stream.Synchronize();
            Verify("Matrix4x4", [
                ("LookAt", Ops.LookAt), ("YawPitchRoll", Ops.YawPitchRoll), ("AxisAngle", Ops.AxisAngle),
                ("FromQuaternion", Ops.FromQuaternion), ("Lerp", Ops.MatrixLerp), ("TransformQuaternion", Ops.TransformQuaternion),
                ("Determinant", Ops.Determinant), ("Rotations", Ops.Rotations), ("Multiply", Ops.MatrixMultiply),
                ("Transpose", Ops.MatrixTranspose),
            ], rotations, output.GetAsArray1D());
        }

        using (var output = stream.Allocate1D<float>(rotations.Length * 12 * 16))
        {
            stream.Launch(
                (Index1D)rotations.Length,
                index => Kernels.QuaternionKernel(index, rotationInput.View, output.View));
            stream.Synchronize();
            Verify("Quaternion", [
                ("Slerp", Ops.Slerp), ("Lerp", Ops.QuaternionLerp), ("Concatenate", Ops.Concatenate),
                ("Inverse", Ops.Inverse), ("Conjugate", Ops.Conjugate), ("Dot", Ops.QuaternionDot),
                ("Length", Ops.QuaternionLength), ("Multiply", Ops.QuaternionMultiply), ("Divide", Ops.QuaternionDivide),
                ("FromRotationMatrix", Ops.QuaternionFromMatrix), ("FromYawPitchRoll", Ops.QuaternionFromYawPitchRoll),
                ("FromAxisAngle", Ops.QuaternionFromAxisAngle),
            ], rotations, output.GetAsArray1D());
        }

        using (var output = stream.Allocate1D<float>(matrices.Length * 8 * 16))
        {
            stream.Launch(
                (Index1D)matrices.Length,
                index => Kernels.Matrix3x2Kernel(index, matrixInput.View, output.View));
            stream.Synchronize();
            Verify("Matrix3x2", [
                ("Invert", Ops.Invert3x2), ("Determinant", Ops.Determinant3x2), ("Lerp", Ops.Lerp3x2),
                ("Multiply", Ops.Multiply3x2), ("Subtract", Ops.Subtract3x2), ("Scale", Ops.Scale3x2),
                ("Rotation", Ops.Rotation3x2), ("Create", Ops.Create3x2),
            ], matrices, output.GetAsArray1D());
        }

        using (var output = stream.Allocate1D<float>(rotations.Length * 7 * 16))
        {
            stream.Launch(
                (Index1D)rotations.Length,
                index => Kernels.PlaneKernel(index, rotationInput.View, output.View));
            stream.Synchronize();
            Verify("Plane", [
                ("Normalize", Ops.PlaneNormalize), ("DotCoordinate", Ops.DotCoordinate), ("DotNormal", Ops.DotNormal),
                ("TransformQuaternion", Ops.PlaneTransformQuaternion), ("TransformMatrix", Ops.PlaneTransformMatrix),
                ("FromVertices", Ops.FromVertices), ("Dot", Ops.PlaneDot),
            ], rotations, output.GetAsArray1D());
        }
    }
}

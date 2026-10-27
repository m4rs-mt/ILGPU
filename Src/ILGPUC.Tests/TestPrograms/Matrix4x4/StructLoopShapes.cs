// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StructLoopShapes.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: StructLoopShapes
// Kernels in the shapes that the matrix and quaternion helpers of the library avoided
// before their workarounds were removed; the test pins that the compiler handles them:
// structures that are carried through loops and assigned field by field, structures
// that are assigned partially on different flow paths, a loop with several exits and
// the Higham polar iteration of Matrix4x4Extensions.TryDecomposeIterative written with
// a Matrix4x4 that is carried through the loop and breaks out of it. Every kernel is
// executed on the device and compared with the host.
// Expected output: one "OK <name>" line per shape.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

struct M3 { public float A, B, C, D, E, F; }

static class Kernels
{
    // loop-carried struct with all fields reassigned from copies
    public static float LoopCarriedStruct(float seed, int n)
    {
        M3 m = default;
        m.A = seed; m.B = 1f; m.C = 2f; m.D = 3f; m.E = 4f; m.F = 5f;
        for (int i = 0; i < n; i++)
        {
            var t = m;
            m.A = t.B * 0.5f + t.A;
            m.B = t.C + 1f;
            m.C = t.D * 0.25f;
            m.D = t.E + t.A * 0.1f;
            m.E = t.F;
            m.F = t.A - t.B;
        }
        return m.A + m.B + m.C + m.D + m.E + m.F;
    }

    // Matrix4x4 loop carried, whole value reassigned
    public static float LoopCarriedMatrix(float seed, int n)
    {
        Matrix4x4 a = Matrix4x4.CreateScale(seed + 1f, 2f, 3f);
        a.M12 = 0.5f; a.M21 = 0.25f;
        for (int i = 0; i < n; i++)
        {
            var b = a;
            a.M11 = 0.5f * (b.M11 + b.M22);
            a.M12 = 0.5f * (b.M12 + b.M21);
            a.M22 = 0.5f * (b.M22 + b.M33);
        }
        return a.M11 + a.M12 + a.M21 + a.M22 + a.M33;
    }

    // PartialStructOnFlowPaths: partially assigned struct on different flow paths
    public static float PartialStructOnFlowPaths(float seed, int n)
    {
        Quaternion r = default;
        if (seed > 1f) { r.X = seed; r.W = 1f; }
        else if (seed > 0f) { r.Y = seed; r.W = 2f; }
        else { r.Z = seed; r.W = 3f; }
        return r.X + 10f * r.Y + 100f * r.Z + 1000f * r.W;
    }

    // MultiExitLoop: multi exit loop followed by post-loop code, early out in the loop
    public static float MultiExitLoop(float seed, int n)
    {
        float x = seed; float r = -1f;
        for (int i = 0; i < n; i++)
        {
            if (x > 50f) { r = x; break; }
            x = x * 1.5f + 1f;
            if (x < -100f) { r = 0f; break; }
        }
        float post = r > 0f ? r * 2f : x;
        return post + 1f;
    }

    // PartialStructInLoop: struct phi merging partially assigned structs in a loop
    public static float PartialStructInLoop(float seed, int n)
    {
        M3 m = default;
        for (int i = 0; i < n; i++)
        {
            if ((i & 1) == 0) { m.A += seed; m.B = i; }
            else { m.C += seed * 2f; m.D = i; }
        }
        return m.A + m.B + m.C + m.D;
    }


    // PolarIteration: the original shape of the iterative decomposition
    public static float PolarIteration(float seed, int n)
    {
        Matrix4x4 a = Matrix4x4.CreateRotationZ(seed * 0.3f) * Matrix4x4.CreateScale(seed + 2f, 1.5f, 3f);
        a.M12 += 0.25f;
        bool fail = false;
        for (int iter = 0; iter < n; iter++)
        {
            float c11 = a.M22 * a.M33 - a.M23 * a.M32;
            float c12 = -(a.M21 * a.M33 - a.M23 * a.M31);
            float c13 = a.M21 * a.M32 - a.M22 * a.M31;
            float c21 = -(a.M12 * a.M33 - a.M13 * a.M32);
            float c22 = a.M11 * a.M33 - a.M13 * a.M31;
            float c23 = -(a.M11 * a.M32 - a.M12 * a.M31);
            float c31 = a.M12 * a.M23 - a.M13 * a.M22;
            float c32 = -(a.M11 * a.M23 - a.M13 * a.M21);
            float c33 = a.M11 * a.M22 - a.M12 * a.M21;
            float det = a.M11 * c11 + a.M12 * c12 + a.M13 * c13;
            if (MathF.Abs(det) < 1e-30f) { fail = true; break; }
            float inv = 1f / det;
            var next = a;
            next.M11 = 0.5f * (a.M11 + c11 * inv);
            next.M12 = 0.5f * (a.M12 + c12 * inv);
            next.M13 = 0.5f * (a.M13 + c13 * inv);
            next.M21 = 0.5f * (a.M21 + c21 * inv);
            next.M22 = 0.5f * (a.M22 + c22 * inv);
            next.M23 = 0.5f * (a.M23 + c23 * inv);
            next.M31 = 0.5f * (a.M31 + c31 * inv);
            next.M32 = 0.5f * (a.M32 + c32 * inv);
            next.M33 = 0.5f * (a.M33 + c33 * inv);
            float diff = MathF.Abs(next.M11 - a.M11) + MathF.Abs(next.M22 - a.M22) + MathF.Abs(next.M12 - a.M12);
            a = next;
            if (diff < 1e-6f) break;
        }
        if (fail) return -1f;
        var q = Quaternion.CreateFromRotationMatrix(a);
        return q.X + 10f * q.Y + 100f * q.Z + 1000f * q.W;
    }

    public static void StructLoopShapesKernel(Index1D index, ArrayView1D<float, Stride1D.Dense> seeds, ArrayView1D<float, Stride1D.Dense> data, int n)
    {
        float s = seeds[index];
        int o = index * 6;
        data[o] = LoopCarriedStruct(s, n); data[o + 1] = LoopCarriedMatrix(s, n); data[o + 2] = PartialStructOnFlowPaths(s, n);
        data[o + 3] = MultiExitLoop(s, n); data[o + 4] = PartialStructInLoop(s, n); data[o + 5] = PolarIteration(s, n);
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
        float[] seeds = [2f, 0.5f, -3f, 100f];
        var host = new float[24];
        for (int i = 0; i < 4; i++)
        {
            host[i * 6] = Kernels.LoopCarriedStruct(seeds[i], 5); host[i * 6 + 1] = Kernels.LoopCarriedMatrix(seeds[i], 5);
            host[i * 6 + 2] = Kernels.PartialStructOnFlowPaths(seeds[i], 5); host[i * 6 + 3] = Kernels.MultiExitLoop(seeds[i], 5);
            host[i * 6 + 4] = Kernels.PartialStructInLoop(seeds[i], 5); host[i * 6 + 5] = Kernels.PolarIteration(seeds[i], 5);
        }
        using var buffer = stream.Allocate1D<float>(24);
        using var seedBuffer = stream.Allocate1D<float>(4);
        seedBuffer.CopyFromCPU(stream, seeds);
        stream.Launch((Index1D)4, index => Kernels.StructLoopShapesKernel(index, seedBuffer.View, buffer.View, 5));
        stream.Synchronize();
        var dev = buffer.GetAsArray1D();
        string[] names = ["LoopCarriedStruct", "LoopCarriedMatrix", "PartialStructOnFlowPaths", "MultiExitLoop", "PartialStructInLoop", "PolarIteration"];
        for (int v = 0; v < 6; v++)
        {
            bool ok = true;
            for (int i = 0; i < 4; i++)
                ok &= MathF.Abs(host[i * 6 + v] - dev[i * 6 + v]) < 1e-3f * (1 + MathF.Abs(host[i * 6 + v]));
            Console.WriteLine((ok ? "OK " : "FAIL ") + names[v]);
        }
    }
}

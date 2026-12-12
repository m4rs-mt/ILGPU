// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Tests.Framework;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Atomic operation kernels using ILGPU.Atomic.
/// </summary>
static class AtomicKernels
{
    public static void AtomicAddKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        Atomic.Add(ref data[0], value);
    }

    public static void AtomicMaxKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        Atomic.Max(ref data[0], value);
    }

    public static void AtomicMinKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        Atomic.Min(ref data[0], value);
    }

    public static void AtomicExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        Atomic.Exchange(ref data[0], value);
    }

    /// <summary>
    /// Built-in <see cref="Atomic.Add"/> for <c>double</c>. Family B.1
    /// regression — exercises the Float64 atomic add path through the
    /// emitter on every backend that supports Float64 atomics
    /// (CPU + CUDA + ROCm; Metal/OpenCL skip via capability gate).
    /// </summary>
    [RequiresCapability(BackendCapability.Float64Atomics)]
    public static void AtomicAddDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        double value)
    {
        Atomic.Add(ref data[0], value);
    }

    /// <summary>
    /// Custom <c>double</c> atomic add via <see cref="Atomic.MakeAtomic"/>
    /// with a delegate-driven CAS loop. Family B.1 regression — exercises
    /// the three emitter defects fixed on <c>temp5</c>:
    /// self-loop classification (<c>do/while</c> vs <c>while</c>),
    /// <see cref="ILGPU.IR.Values.FloatAsIntCast"/> /
    /// <see cref="ILGPU.IR.Values.IntAsFloatCast"/> dispatch arms in
    /// <c>ExpressionEmitter</c>, and element-type-aware pointer-cast
    /// emission.
    /// </summary>
    [RequiresCapability(BackendCapability.Float64Atomics)]
    public static void AtomicMakeAtomicAddDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data,
        double value)
    {
        Atomic.MakeAtomic(
            ref data[0],
            value,
            (current, val) => current + val,
            (ref double target, double compare, double val) =>
                Atomic.CompareExchange(ref target, compare, val));
    }

    /// <summary>
    /// Atomic on shared (threadgroup) memory. Mirrors the
    /// <c>Samples/SharedMemory</c> pattern that surfaced the Metal
    /// codegen bug where <c>atomic_*_explicit</c> hard-coded a
    /// <c>(device atomic_int*)</c> cast — Metal rejects the cross
    /// address-space cast from <c>threadgroup int *</c>.
    /// </summary>
    public static void AtomicMaxOnSharedMemoryKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> source,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        var shared = Group.GetSharedMemory<int>(1);
        if (Group.IsFirstThread)
            shared[0] = 0;
        Group.Barrier();

        if (index < source.Length)
            Atomic.Max(ref shared[0], source[index]);
        Group.Barrier();

        if (Group.IsFirstThread && index < result.Length)
            result[index] = shared[0];
    }

    /// <summary>
    /// Unsigned 32-bit and float atomics: native where the target has them,
    /// compare-and-swap loops otherwise.
    /// </summary>
    public static void AtomicUnsignedFloatKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> u,
        ArrayView1D<float, Stride1D.Dense> f)
    {
        uint value = (uint)index.X;
        Atomic.Add(ref u[0], value);
        Atomic.Max(ref u[1], value);
        Atomic.Min(ref u[2], value);
        Atomic.And(ref u[3], value);
        Atomic.Or(ref u[4], value);
        Atomic.Xor(ref u[5], value);
        Atomic.Exchange(ref u[6], value);
        Atomic.CompareExchange(ref u[7], 0u, value);
        float floatValue = index.X * 0.5f;
        Atomic.Add(ref f[0], floatValue);
        f[1] = Atomic.Max(ref f[1], floatValue);
        Atomic.Min(ref f[2], floatValue);
        Atomic.Exchange(ref f[3], floatValue);
        Atomic.CompareExchange(ref f[4], 0.0f, floatValue);
    }

    /// <summary>
    /// Signed and unsigned 64-bit integer atomics.
    /// </summary>
    [RequiresCapability(BackendCapability.Int64Atomics)]
    public static void AtomicInt64Kernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> l,
        ArrayView1D<ulong, Stride1D.Dense> u)
    {
        long value = index.X;
        Atomic.Add(ref l[0], value);
        Atomic.Max(ref l[1], value);
        Atomic.Min(ref l[2], value);
        Atomic.And(ref l[3], value);
        Atomic.Or(ref l[4], value);
        Atomic.Xor(ref l[5], value);
        Atomic.Exchange(ref l[6], value);
        Atomic.CompareExchange(ref l[7], 0L, value);
        ulong unsignedValue = (ulong)index.X;
        Atomic.Add(ref u[0], unsignedValue);
        Atomic.Max(ref u[1], unsignedValue);
        Atomic.Min(ref u[2], unsignedValue);
        Atomic.And(ref u[3], unsignedValue);
        Atomic.Exchange(ref u[4], unsignedValue);
        Atomic.CompareExchange(ref u[5], 0UL, unsignedValue);
    }

    /// <summary>
    /// Float64 atomics besides add: max, min, exchange and compare-exchange.
    /// </summary>
    [RequiresCapability(BackendCapability.Float64Atomics)]
    public static void AtomicFloat64Kernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> d)
    {
        double value = index.X * 0.5;
        Atomic.Max(ref d[0], value);
        Atomic.Min(ref d[1], value);
        Atomic.Exchange(ref d[2], value);
        d[3] = Atomic.CompareExchange(ref d[4], 0.0, value);
    }

    /// <summary>
    /// Atomics on the elements of a thread-local array.
    /// </summary>
    public static void AtomicLocalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] local = new int[3];
        local[0] = 5;
        local[1] = 2;
        local[2] = 9;
        int add = Atomic.Add(ref local[0], 3);
        int exchange = Atomic.Exchange(ref local[1], 7);
        int min = Atomic.Min(ref local[0], 1);
        int max = Atomic.Max(ref local[2], 4);
        int cas = Atomic.CompareExchange(ref local[1], 7, 6);
        int failedCas = Atomic.CompareExchange(ref local[1], 7, 100);
        int offset = index * 9;
        output[offset + 0] = add;
        output[offset + 1] = exchange;
        output[offset + 2] = min;
        output[offset + 3] = max;
        output[offset + 4] = cas;
        output[offset + 5] = failedCas;
        output[offset + 6] = local[0];
        output[offset + 7] = local[1];
        output[offset + 8] = local[2];
    }

    /// <summary>
    /// An atomic on a thread-local array next to one on global memory.
    /// </summary>
    public static void AtomicLocalAndGlobalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int[] local = new int[2];
        local[0] = data[index];
        local[1] = Atomic.Add(ref local[0], 1);
        data[index] = local[0] + local[1];
        Atomic.Add(ref data[0], 1);
    }

    /// <summary>
    /// A kernel without atomics, whose source holds only the fixed atomic helpers of
    /// a backend.
    /// </summary>
    public static void NoAtomicKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] += 1;
    }

    /// <summary>
    /// A custom atomic built with <see cref="Atomic.MakeAtomic"/> whose operation
    /// captures a kernel parameter, a local, a struct and a view.
    /// </summary>
    public static void MakeAtomicCaptureKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> weights,
        int k)
    {
        int bias = index + 1;
        var scale = new CaptureScale { Factor = k, Offset = 2 };
        Atomic.MakeAtomic(
            ref data[0],
            2,
            (current, value) =>
                current + value * scale.Factor + weights[1] + bias + scale.Offset,
            (ref int target, int compare, int value) =>
                Atomic.CompareExchange(ref target, compare, value));
    }

    /// <summary>
    /// A float custom atomic built with <see cref="Atomic.MakeAtomic"/> whose
    /// capturing operation is created in a helper.
    /// </summary>
    public static void MakeAtomicCaptureFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        float scale) =>
        AddScaled(ref data[0], 0.5f, scale);

    private static float AddScaled(ref float target, float value, float scale) =>
        Atomic.MakeAtomic(
            ref target,
            value,
            (current, v) => current + v * scale,
            (ref float t, float compare, float v) =>
                Atomic.CompareExchange(ref t, compare, v));

    /// <summary>
    /// Custom atomics built with <see cref="Atomic.MakeAtomic"/> whose
    /// compare-exchange operation is <c>Atomic.CompareExchange</c>: a method group,
    /// a lambda returning it and a local function.
    /// </summary>
    public static void MakeAtomicCompareExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        static int LocalCompareExchange(ref int target, int compare, int value) =>
            Atomic.CompareExchange(ref target, compare, value);

        Atomic.MakeAtomic(
            ref data[0],
            1,
            (current, value) => current + value,
            Atomic.CompareExchange);
        Atomic.MakeAtomic(
            ref data[1],
            2,
            (current, value) => current + value,
            (ref int target, int compare, int value) =>
                Atomic.CompareExchange(ref target, compare, value));
        Atomic.MakeAtomic(
            ref data[2],
            3,
            (current, value) => current + value,
            LocalCompareExchange);
    }

    /// <summary>
    /// Float custom atomics built with <see cref="Atomic.MakeAtomic"/> whose
    /// compare-exchange operation is a method group of and a lambda returning
    /// <c>Atomic.CompareExchange</c>.
    /// </summary>
    public static void MakeAtomicCompareExchangeFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        Atomic.MakeAtomic(
            ref data[0],
            0.5f,
            (current, value) => current + value,
            Atomic.CompareExchange);
        Atomic.MakeAtomic(
            ref data[1],
            1.5f,
            (current, value) => current + value,
            (ref float target, float compare, float value) =>
                Atomic.CompareExchange(ref target, compare, value));
    }

    /// <summary>
    /// Long custom atomics built with <see cref="Atomic.MakeAtomic"/> whose
    /// compare-exchange operation is a method group of and a lambda returning
    /// <c>Atomic.CompareExchange</c>.
    /// </summary>
    [RequiresCapability(BackendCapability.Int64Atomics)]
    public static void MakeAtomicCompareExchangeInt64Kernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data)
    {
        Atomic.MakeAtomic(
            ref data[0],
            3L,
            (current, value) => current + value,
            Atomic.CompareExchange);
        Atomic.MakeAtomic(
            ref data[1],
            4L,
            (current, value) => current + value,
            (ref long target, long compare, long value) =>
                Atomic.CompareExchange(ref target, compare, value));
    }

    /// <summary>
    /// Double custom atomics built with <see cref="Atomic.MakeAtomic"/> whose
    /// compare-exchange operation is a method group of and a lambda returning
    /// <c>Atomic.CompareExchange</c>.
    /// </summary>
    [RequiresCapability(BackendCapability.Float64Atomics)]
    public static void MakeAtomicCompareExchangeFloat64Kernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> data)
    {
        Atomic.MakeAtomic(
            ref data[0],
            0.25,
            (current, value) => current + value,
            Atomic.CompareExchange);
        Atomic.MakeAtomic(
            ref data[1],
            0.75,
            (current, value) => current + value,
            (ref double target, double compare, double value) =>
                Atomic.CompareExchange(ref target, compare, value));
    }

    /// <summary>
    /// Every 32-bit signed atomic on view elements addressed by a 64-bit index that
    /// differs per thread, and by a uniform 64-bit index.
    /// </summary>
    public static void AtomicLongIndexIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> d,
        ArrayView1D<int, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        int v = index.X;
        old[i] = Atomic.Add(ref d[i], v + 1);
        old[i + n] = Atomic.Add(ref d[i + n], -(v + 1));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 2 * v - 5);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 2 * v - 5);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1 << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7 * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000 + v);
        Atomic.Add(ref d[9 * n], 1);
    }

    /// <summary>
    /// Every 32-bit unsigned atomic on view elements addressed by a 64-bit index that
    /// differs per thread, and by a uniform 64-bit index.
    /// </summary>
    public static void AtomicLongIndexUIntKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> d,
        ArrayView1D<uint, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        uint v = (uint)index.X;
        old[i] = Atomic.Add(ref d[i], v + 1u);
        old[i + n] = Atomic.Add(ref d[i + n], 0u - (v + 1u));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 0x80000000u + v);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 0x80000000u + v);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1u << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7u * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000u + v);
        Atomic.Add(ref d[9 * n], 1u);
    }

    /// <summary>
    /// Every float atomic on view elements addressed by a 64-bit index that
    /// differs per thread, and by a uniform 64-bit index.
    /// </summary>
    public static void AtomicLongIndexFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> d,
        ArrayView1D<float, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        float v = index.X;
        old[i] = Atomic.Add(ref d[i], 0.5f * (v + 1));
        old[i + n] = Atomic.Add(ref d[i + n], -0.5f * (v + 1));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 1.5f * v - 2.5f);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 1.5f * v - 2.5f);
        old[i + 4 * n] = Atomic.Exchange(ref d[i + 4 * n], 0.5f * v);
        old[i + 5 * n] = Atomic.CompareExchange(ref d[i + 5 * n], v, 1000.5f + v);
        Atomic.Add(ref d[6 * n], 0.5f);
    }

    /// <summary>
    /// Every 64-bit signed atomic on view elements addressed by a 64-bit index that
    /// differs per thread, and by a uniform 64-bit index.
    /// </summary>
    [RequiresCapability(
        BackendCapability.Int64Atomics | BackendCapability.Int64AtomicMinMax)]
    public static void AtomicLongIndexLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> d,
        ArrayView1D<long, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        long v = (long)index.X;
        old[i] = Atomic.Add(ref d[i], v + 1L);
        old[i + n] = Atomic.Add(ref d[i + n], -(v + 1L));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 2 * v - 5);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 2 * v - 5);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1L << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7L * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000L + v);
        Atomic.Add(ref d[9 * n], 1L);
    }

    /// <summary>
    /// Every 64-bit unsigned atomic on view elements addressed by a 64-bit index that
    /// differs per thread, and by a uniform 64-bit index.
    /// </summary>
    [RequiresCapability(
        BackendCapability.Int64Atomics | BackendCapability.Int64AtomicMinMax)]
    public static void AtomicLongIndexULongKernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> d,
        ArrayView1D<ulong, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        ulong v = (ulong)index.X;
        old[i] = Atomic.Add(ref d[i], v + 1UL);
        old[i + n] = Atomic.Add(ref d[i + n], 0UL - (v + 1UL));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 0x8000000000000000UL + v);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 0x8000000000000000UL + v);
        old[i + 4 * n] = Atomic.And(ref d[i + 4 * n], ~(1UL << index.X));
        old[i + 5 * n] = Atomic.Or(ref d[i + 5 * n], v);
        old[i + 6 * n] = Atomic.Xor(ref d[i + 6 * n], v);
        old[i + 7 * n] = Atomic.Exchange(ref d[i + 7 * n], 7UL * v);
        old[i + 8 * n] = Atomic.CompareExchange(ref d[i + 8 * n], v, 1000UL + v);
        Atomic.Add(ref d[9 * n], 1UL);
    }

    /// <summary>
    /// Every double atomic on view elements addressed by a 64-bit index that
    /// differs per thread, and by a uniform 64-bit index.
    /// </summary>
    [RequiresCapability(BackendCapability.Float64Atomics)]
    public static void AtomicLongIndexDoubleKernel(
        Index1D index,
        ArrayView1D<double, Stride1D.Dense> d,
        ArrayView1D<double, Stride1D.Dense> old,
        long n)
    {
        long i = index.X;
        double v = index.X;
        old[i] = Atomic.Add(ref d[i], 0.5 * (v + 1));
        old[i + n] = Atomic.Add(ref d[i + n], -0.5 * (v + 1));
        old[i + 2 * n] = Atomic.Min(ref d[i + 2 * n], 1.5 * v - 2.5);
        old[i + 3 * n] = Atomic.Max(ref d[i + 3 * n], 1.5 * v - 2.5);
        old[i + 4 * n] = Atomic.Exchange(ref d[i + 4 * n], 0.5 * v);
        old[i + 5 * n] = Atomic.CompareExchange(ref d[i + 5 * n], v, 1000.5 + v);
        Atomic.Add(ref d[6 * n], 0.5);
    }
}

/// <summary>
/// A struct captured by the operation of a custom atomic.
/// </summary>
struct CaptureScale
{
    public int Factor;
    public int Offset;
}

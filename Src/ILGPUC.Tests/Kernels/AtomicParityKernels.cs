// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AtomicParityKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Atomic-operation parity kernels for the element types the Metal backend
/// can express in MSL: <c>atomic_int</c> (int), <c>atomic_uint</c> (uint),
/// and <c>atomic&lt;float&gt;</c> (float). Covers accumulating add,
/// exchange-yielding-previous-value, compare-exchange, min/max reduction,
/// and a barrier kernel pairing shared-memory atomics with
/// <see cref="Group.Barrier"/> to smoke-test fence emission.
///
/// Boolean atomics are intentionally absent: <c>ILGPU.Atomic</c> exposes no
/// <c>bool</c> overloads, so an <c>atomic_bool</c> path cannot be spelled
/// from kernel code today.
/// </summary>
static class AtomicParityKernels
{
    /// <summary>Accumulates <paramref name="value"/> into <c>data[0]</c>.</summary>
    public static void ParityAtomicAddKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        Atomic.Add(ref data[0], value);
    }

    /// <summary>
    /// Stores <paramref name="value"/> into <c>data[0]</c>, yielding the
    /// previous contents.
    /// </summary>
    public static void ParityAtomicExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        Atomic.Exchange(ref data[0], value);
    }

    /// <summary>
    /// Compare-exchange: replaces <c>data[0]</c> with
    /// <paramref name="value"/> only while it still equals
    /// <paramref name="compare"/>.
    /// </summary>
    public static void ParityAtomicCompareExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int compare,
        int value)
    {
        Atomic.CompareExchange(ref data[0], compare, value);
    }

    /// <summary>Folds the minimum of <paramref name="value"/> into
    /// <c>data[0]</c>.</summary>
    public static void ParityAtomicMinKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        Atomic.Min(ref data[0], value);
    }

    /// <summary>Folds the maximum of <paramref name="value"/> into
    /// <c>data[0]</c>.</summary>
    public static void ParityAtomicMaxKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        int value)
    {
        Atomic.Max(ref data[0], value);
    }

    /// <summary>
    /// Shared-memory accumulation behind group barriers: every thread adds
    /// into shared storage, the barrier publishes the group subtotal, and
    /// the group's first thread folds it into the global result. Mirrors
    /// the <c>AtomicMaxOnSharedMemoryKernel</c> pattern and smoke-tests
    /// the fence/barrier emission path alongside atomics.
    /// </summary>
    public static void ParityAtomicBarrierKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        var shared = Group.GetSharedMemory<int>(1);
        if (Group.IsFirstThread)
            shared[0] = 0;
        Group.Barrier();

        Atomic.Add(ref shared[0], 1);
        Group.Barrier();

        if (Group.IsFirstThread)
            Atomic.Add(ref result[0], shared[0]);
    }

    // ------------------------------------------------------------------------
    // The uint and float kernels below are deliberately internal: kernel
    // auto-discovery (KernelRegistry) collects public static methods, and
    // the CUDA / OpenCL intrinsic emitters have no UInt32 (nor float-add)
    // atomic support, so registering them would fail backend source
    // generation on those backends. They mirror the uint/float programs
    // under TestPrograms/AtomicParity, whose execution tests gate per
    // backend. Promote these to public once the CUDA/OpenCL emitters grow
    // the matching atomic arms.
    // ------------------------------------------------------------------------

    /// <summary>Accumulates <paramref name="value"/> into <c>data[0]</c>.</summary>
    internal static void ParityAtomicAddUintKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> data,
        uint value)
    {
        Atomic.Add(ref data[0], value);
    }

    /// <summary>Folds the minimum of <paramref name="value"/> into
    /// <c>data[0]</c>.</summary>
    internal static void ParityAtomicMinUintKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> data,
        uint value)
    {
        Atomic.Min(ref data[0], value);
    }

    /// <summary>Folds the maximum of <paramref name="value"/> into
    /// <c>data[0]</c>.</summary>
    internal static void ParityAtomicMaxUintKernel(
        Index1D index,
        ArrayView1D<uint, Stride1D.Dense> data,
        uint value)
    {
        Atomic.Max(ref data[0], value);
    }

    /// <summary>Accumulates <paramref name="value"/> into <c>data[0]</c>.</summary>
    internal static void ParityAtomicAddFloatKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        float value)
    {
        Atomic.Add(ref data[0], value);
    }
}

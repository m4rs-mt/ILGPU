// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InterlockedKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Tests.Framework;
using System.Threading;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Atomic operation kernels using System.Threading.Interlocked.
/// </summary>
static class InterlockedKernels
{
    /// <summary>
    /// Interlocked.CompareExchange of 32-bit values, which takes the value
    /// before the comparand.
    /// </summary>
    public static void InterlockedCompareExchangeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> i,
        ArrayView1D<uint, Stride1D.Dense> u,
        ArrayView1D<float, Stride1D.Dense> f,
        int intValue,
        int intComparand,
        uint uintValue,
        uint uintComparand,
        float floatValue,
        float floatComparand)
    {
        i[1] = Interlocked.CompareExchange(ref i[0], intValue, intComparand);
        u[1] = Interlocked.CompareExchange(ref u[0], uintValue, uintComparand);
        f[1] = Interlocked.CompareExchange(ref f[0], floatValue, floatComparand);
    }

    /// <summary>
    /// Interlocked.CompareExchange of 64-bit values, which takes the value
    /// before the comparand.
    /// </summary>
    [RequiresCapability(BackendCapability.Int64Atomics)]
    public static void InterlockedCompareExchange64Kernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> l,
        ArrayView1D<ulong, Stride1D.Dense> u,
        ArrayView1D<double, Stride1D.Dense> d,
        long longValue,
        long longComparand,
        ulong ulongValue,
        ulong ulongComparand,
        double doubleValue,
        double doubleComparand)
    {
        l[1] = Interlocked.CompareExchange(ref l[0], longValue, longComparand);
        u[1] = Interlocked.CompareExchange(ref u[0], ulongValue, ulongComparand);
        d[1] = Interlocked.CompareExchange(ref d[0], doubleValue, doubleComparand);
    }
}

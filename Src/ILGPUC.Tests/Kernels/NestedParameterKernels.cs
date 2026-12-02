// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NestedParameterKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System.Runtime.CompilerServices;

namespace ILGPUC.Tests.Kernels;

#pragma warning disable CS0649 // Parameter structures are never assigned
/// <summary>
/// Eight longs (64 bytes).
/// </summary>
public struct NestedLongs8
{
    public long A, B, C, D, E, F, G, H;
}

/// <summary>
/// 64 longs (512 bytes) in two levels.
/// </summary>
public struct NestedLongs64
{
    public NestedLongs8 A, B, C, D, E, F, G, H;
}

/// <summary>
/// 256 longs (2 KB) in three levels.
/// </summary>
public struct NestedLongs256
{
    public NestedLongs64 A, B, C, D;
}

public struct NestedInts2 { public int A, B; }
public struct NestedInts4 { public NestedInts2 A, B; }
public struct NestedInts8 { public NestedInts4 A, B; }
public struct NestedInts16 { public NestedInts8 A, B; }
public struct NestedInts32 { public NestedInts16 A, B; }
public struct NestedInts64 { public NestedInts32 A, B; }
public struct NestedInts128 { public NestedInts64 A, B; }
public struct NestedInts256 { public NestedInts128 A, B; }

/// <summary>
/// 512 ints (2 KB) built as nine nested halves.
/// </summary>
public struct NestedInts512 { public NestedInts256 A, B; }
#pragma warning restore CS0649

/// <summary>
/// Kernel definitions for parameter structures that nest structures several
/// levels deep, whose leaf fields the kernels load through chains of fields.
/// </summary>
static class NestedParameterKernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Sum(in NestedLongs64 value) => value.B.C + value.H.H;

    public static void Levels2Kernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        NestedLongs64 value) =>
        data[index] = value.A.A + value.H.H;

    public static void Levels3Kernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        NestedLongs256 value) =>
        data[index] = value.A.A.A + value.D.H.H;

    public static void Levels3StoreKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        NestedLongs256 value)
    {
        var local = value;
        local.C.D.E = index;
        NestedLongs64 inner = local.C;
        data[index] = inner.D.E + Sum(value.B) + local.A.B.C;
    }

    public static void Halves9Kernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        NestedInts512 value) =>
        data[index] =
            value.A.A.A.A.A.A.A.A.A + value.B.B.B.B.B.B.B.B.B +
            value.A.B.A.B.A.B.A.B.A;
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WideViewHolderKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using System;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// A view next to the Int128 value it stores.
/// </summary>
public struct Int128ViewHolder
{
    public ArrayView<Int128> Values;
    public Int128 Value;
}

/// <summary>
/// A UInt128 value in front of the view it stores into.
/// </summary>
public struct UInt128ViewHolder
{
    public UInt128 Value;
    public ArrayView<UInt128> Values;
}

/// <summary>
/// A view and an Int128 value behind a byte, which the 16-byte alignment of
/// Int128 places further behind the byte than the alignment of its halves.
/// </summary>
public struct PaddedInt128ViewHolder
{
    public ArrayView<Int128> Values;
    public byte Tag;
    public Int128 Value;
}

/// <summary>
/// A structure holding a view and an Int128 value, nested in another structure.
/// </summary>
public struct NestedInt128ViewHolder
{
    public int Shift;
    public Int128ViewHolder Inner;
}

/// <summary>
/// Kernels that store Int128 and UInt128 fields of structure parameters holding
/// views into these views, whose types the address-space inference and the
/// lowering of views rebuild. The stored values must keep the 16-byte alignment
/// of the element types of the views.
/// </summary>
static class WideViewHolderKernels
{
    public static void Int128ViewHolderKernel(
        Index1D index,
        Int128ViewHolder holder,
        ArrayView<Int128> loaded)
    {
        loaded[index] = holder.Values[index];
        holder.Values[index] = holder.Value;
    }

    public static void UInt128ViewHolderKernel(Index1D index, UInt128ViewHolder holder) =>
        holder.Values[index] = holder.Value;

    public static void PaddedInt128ViewHolderKernel(
        Index1D index,
        PaddedInt128ViewHolder holder,
        ArrayView<int> tags)
    {
        holder.Values[index] = holder.Value;
        tags[index] = holder.Tag;
    }

    public static void NestedInt128ViewHolderKernel(
        Index1D index,
        NestedInt128ViewHolder holder) =>
        holder.Inner.Values[index + holder.Shift] = holder.Inner.Value;
}

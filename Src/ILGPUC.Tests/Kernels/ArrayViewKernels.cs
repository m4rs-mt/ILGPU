// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayViewKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for ArrayView operation tests.
/// </summary>
static class ArrayViewKernels
{
    /// <summary>
    /// Store view.Length into result.
    /// </summary>
    public static void LengthKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> result)
    {
        result[index] = data.Length;
    }

    /// <summary>
    /// Store 1 if view.IsValid, else 0.
    /// </summary>
    public static void IsValidKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        result[index] = data.IsValid ? 1 : 0;
    }

    /// <summary>
    /// Read from source, write to target.
    /// </summary>
    public static void LoadStoreKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> source,
        ArrayView1D<int, Stride1D.Dense> target)
    {
        target[index] = source[index];
    }

    /// <summary>
    /// Create SubView and read from it.
    /// </summary>
    public static void SubViewKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> result,
        int offset)
    {
        var sub = data.SubView(offset, data.IntLength - offset);
        if (index.X < sub.IntLength)
            result[index] = sub[index];
        else
            result[index] = -1;
    }

    /// <summary>
    /// Stores the length of the empty view, whose single use is emitted
    /// inline.
    /// </summary>
    public static void EmptyViewIntLengthKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> result)
    {
        result[index] = ArrayView<int>.Empty.IntLength;
    }

    /// <summary>
    /// Stores the members of the empty view, a constant view without
    /// elements.
    /// </summary>
    public static void EmptyViewMembersKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> result)
    {
        var view = ArrayView<int>.Empty;
        result[index * 7 + 0] = view.IntLength;
        result[index * 7 + 1] = view.Length;
        result[index * 7 + 2] = view.LengthInBytes;
        result[index * 7 + 3] = view.Extent.X;
        result[index * 7 + 4] = view.IsValid ? 1 : 0;
        result[index * 7 + 5] = view.SubView(0, 0).Length;
        result[index * 7 + 6] = view.Cast<long>().Length;
    }

    /// <summary>
    /// Stores the members of a default view.
    /// </summary>
    public static void DefaultViewMembersKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> result)
    {
        ArrayView<int> view = default;
        result[index * 7 + 0] = view.IntLength;
        result[index * 7 + 1] = view.Length;
        result[index * 7 + 2] = view.LengthInBytes;
        result[index * 7 + 3] = view.Extent.X;
        result[index * 7 + 4] = view.IsValid ? 1 : 0;
        result[index * 7 + 5] = view.SubView(0, 0).Length;
        result[index * 7 + 6] = view.Cast<long>().Length;
    }

    /// <summary>
    /// Reads an element of the empty view behind a length check, which keeps
    /// an element access on the null view in the generated code.
    /// </summary>
    public static void EmptyViewElementKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> result)
    {
        var view = ArrayView<long>.Empty;
        if (view.Length > index)
            result[index] = view[index];
        else
            result[index] = 7;
    }

    /// <summary>
    /// Splits a view of ints at its first element whose address is aligned to 16
    /// bytes, stores the lengths of both parts and stores through the main part.
    /// </summary>
    public static void AlignToKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> result)
    {
        var (prefix, main) = data.BaseView.SubView(1, 8).AlignTo(16);
        result[index * 2] = prefix.Length;
        result[index * 2 + 1] = main.Length;
        if (index == 0 && main.Length > 0)
            main[0] = 1;
    }

    /// <summary>
    /// Splits a view with AlignTo16 and writes through both views of the split.
    /// </summary>
    public static void AlignTo16Kernel(
        Index1D index,
        ArrayView<int> data,
        ArrayView<long> lengths)
    {
        var (prefix, main) = data.AlignTo16();
        if (index < prefix.Length)
            prefix[index] = index;
        else if (index < data.Length)
            main[index - prefix.Length] = index;
        if (index == 0)
            lengths[0] = prefix.Length;
    }

    /// <summary>
    /// Splits a view with an alignment that is not constant.
    /// </summary>
    public static void AlignToDynamicAlignmentKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        int alignment)
    {
        var (prefix, main) = data.AlignTo(alignment);
        if (index < main.Length)
            main[index] = prefix.Length;
    }

    /// <summary>
    /// Writes through a view marked as aligned to 16 bytes.
    /// </summary>
    public static void AsAligned16Kernel(
        Index1D index,
        ArrayView<int> data)
    {
        var aligned = data.AsAligned16();
        if (index < aligned.Length)
            aligned[index] = index;
    }

    /// <summary>
    /// Writes through a view marked as aligned to an alignment that is not
    /// constant.
    /// </summary>
    public static void AsAlignedKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> data,
        int alignment)
    {
        var aligned = data.AsAligned(alignment);
        if (index < aligned.Length)
            aligned[index] = index;
    }
}

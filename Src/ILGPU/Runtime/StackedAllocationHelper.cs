// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StackedAllocationHelper.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace ILGPU.Runtime;

/// <summary>
/// Simplifies the subsequent splitting of a temporary memory view
/// into smaller chunks.
/// </summary>
public record struct StackedAllocationHelper(ArrayView<byte> DataView)
{
    #region Properties

    /// <summary>
    /// Returns the total number of allocated bytes.
    /// </summary>
    public long Allocated { get; private set; }

    #endregion

    #region Methods

    /// <summary>
    /// Allocates several elements of type <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The element type to allocate.</typeparam>
    /// <param name="length">The number of elements to allocate.</param>
    /// <returns>The allocated array view.</returns>
    /// <remarks>
    /// A zero-length allocation returns an empty view and does not change
    /// <see cref="Allocated"/>, even if all bytes of <see cref="DataView"/> have been
    /// allocated.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ArrayView<T> Allocate<T>(long length) where T : unmanaged
    {
        // A zero-length allocation occupies no bytes
        if (length == 0)
            return ArrayView<T>.Empty;

        // Align the next free byte to the element size, which yields the offset of
        // the new view
        var sizeOfAllocateT = Interop.SizeOf<T>();
        long newOffset = Interop.Align(Allocated, sizeOfAllocateT);

        // Compute the sub view length
        long subLength = length * sizeOfAllocateT;
        Trace.Assert(newOffset + subLength <= DataView.Length);

        // Determine view and update internal allocation information
        var tempView = DataView.SubView(newOffset, subLength);
        Allocated = newOffset + subLength;
        return tempView.Cast<T>();
    }

    #endregion
}

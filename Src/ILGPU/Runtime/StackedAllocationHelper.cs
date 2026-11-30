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
    /// <para>
    /// Inside kernels, each view starts at an address that is aligned to the largest
    /// power of two that divides the size of <typeparamref name="T"/>, even if
    /// <see cref="DataView"/> itself starts at an unaligned address. On the host, a
    /// view can only start at a multiple of the size of its element type in its
    /// buffer, so each view starts at the next such offset. Both agree if the buffer
    /// of <see cref="DataView"/> starts at an address that is a multiple of the size
    /// of <typeparamref name="T"/>.
    /// </para>
    /// <para>
    /// The padding in front of a view is part of <see cref="Allocated"/>, so
    /// <see cref="DataView"/> needs up to <c>sizeof(T) - 1</c> bytes per allocation
    /// in addition to the size of the views. Inside kernels, an element size that is
    /// not a power of two needs up to <c>sizeof(T) + a - 2</c> bytes, where
    /// <c>a</c> is the largest power of two that divides it. As the padding depends
    /// on the address of <see cref="DataView"/>, a layout that fits one view can be
    /// too large for another view of the same length.
    /// </para>
    /// <para>
    /// If the padded allocation does not fit into the remaining bytes of
    /// <see cref="DataView"/>, this method returns an empty view and does not change
    /// <see cref="Allocated"/>, both on the host and inside kernels. Later
    /// allocations are checked the same way, so no returned view extends past the end
    /// of <see cref="DataView"/>. Check the length of the returned view if the
    /// layout might not fit.
    /// </para>
    /// <para>
    /// A zero-length allocation returns an empty view and does not change
    /// <see cref="Allocated"/>, even if all bytes of <see cref="DataView"/> have been
    /// allocated.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ArrayView<T> Allocate<T>(long length) where T : unmanaged
    {
        // A zero-length allocation occupies no bytes
        if (length == 0)
            return ArrayView<T>.Empty;

        // Find the start of the new view
        var sizeOfAllocateT = Interop.SizeOf<T>();
        long newOffset = AlignOffset(DataView, Allocated, sizeOfAllocateT);

        // Return an empty view if the allocation does not fit behind its padding
        // (the comparison does not multiply, as a huge length could overflow)
        if (length < 0 || length > (DataView.Length - newOffset) / sizeOfAllocateT)
            return ArrayView<T>.Empty;
        long subLength = length * sizeOfAllocateT;

        // Determine view and update internal allocation information
        var tempView = DataView.SubView(newOffset, subLength);
        Allocated = newOffset + subLength;
        return tempView.Cast<T>();
    }

    /// <summary>
    /// Returns the first offset in the given view at or after the given offset at
    /// which a host view of elements of the given size can start: the offset of the
    /// view in its buffer plus the returned offset is a multiple of the element size.
    /// Kernels use <see cref="KernelImplementations.AlignOffset"/> instead.
    /// </summary>
    /// <param name="dataView">The view to allocate from.</param>
    /// <param name="offset">The first free offset in bytes.</param>
    /// <param name="elementSize">The element size in bytes.</param>
    /// <returns>The aligned offset in bytes.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long AlignOffset(
        ArrayView<byte> dataView,
        long offset,
        int elementSize) =>
        Interop.Align(dataView.Index + offset, elementSize) - dataView.Index;

    #endregion

    #region Kernel Implementations

    /// <summary>
    /// The kernel implementation of <see cref="AlignOffset"/>. The kernel compiler
    /// remaps the host method to this method, as kernel views start at addresses.
    /// </summary>
    internal static class KernelImplementations
    {
        /// <summary>
        /// Returns the first offset in the given view at or after the given offset
        /// whose address is aligned to the largest power of two that divides the
        /// given element size.
        /// </summary>
        /// <param name="dataView">The view to allocate from.</param>
        /// <param name="offset">The first free offset in bytes.</param>
        /// <param name="elementSize">The element size in bytes.</param>
        /// <returns>The aligned offset in bytes.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static long AlignOffset(
            ArrayView<byte> dataView,
            long offset,
            int elementSize)
        {
            // Element sizes that are not a power of two are aligned to the element
            // size relative to the start of the view first, as their address
            // alignment is only the largest power of two dividing the size
            int alignment = elementSize & -elementSize;
            long newOffset = alignment == elementSize
                ? offset
                : Interop.Align(offset, elementSize);
            if (newOffset >= dataView.Length)
                return newOffset;

            // Skip the bytes up to the next aligned address, since the start of the
            // view does not need to be aligned
            var (padding, _) = dataView.SubView(newOffset).AlignTo(alignment);
            return newOffset + padding.Length;
        }
    }

    #endregion
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2017-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayView.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Intrinsic;
using ILGPU.Resources;
using ILGPU.Runtime;
using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace ILGPU;

/// <summary>
/// An abstract untyped basic array view.
/// </summary>
public interface IArrayView
{
    /// <summary>
    /// Returns the underlying managed buffer.
    /// </summary>
    /// <remarks>This property is not supported on accelerators.</remarks>
    MemoryBuffer Buffer { get; }

    /// <summary>
    /// Returns true if this view points to a valid location.
    /// </summary>
    bool IsValid { get; }

    /// <summary>
    /// Returns the length of this array view.
    /// </summary>
    long Length { get; }

    /// <summary>
    /// Returns the element size.
    /// </summary>
    int ElementSize { get; }

    /// <summary>
    /// Returns the length of this array view in bytes.
    /// </summary>
    long LengthInBytes { get; }
}

/// <summary>
/// Represents a contiguous array view.
/// </summary>
public interface IContiguousArrayView : IArrayView
{
    /// <summary>
    /// Returns the index pointing into the parent buffer.
    /// </summary>
    /// <remarks>This property is not supported on accelerators.</remarks>
    long Index { get; }

    /// <summary>
    /// Returns the index in bytes of the given view.
    /// </summary>
    /// <returns>The index in bytes of the given view.</returns>
    /// <remarks>This property is not supported on accelerators.</remarks>
    long IndexInBytes { get; }

    /// <summary>
    /// Returns the raw array view pointing to this view.
    /// </summary>
    /// <returns>The raw array view.</returns>
    /// <remarks>This method is not supported on accelerators.</remarks>
    ArrayView<byte> AsRawArrayView();
}

/// <summary>
/// An abstract typed array view used for generic constraints.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
public interface IArrayView<T> : IArrayView
    where T : unmanaged
{ }

/// <summary>
/// Represents a contiguous array view.
/// </summary>
public interface IContiguousArrayView<T> : IArrayView<T>, IContiguousArrayView
    where T : unmanaged
{ }

/// <summary>
/// An array view that uses an n-Dimensional stride.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
/// <typeparam name="TStrideIndex">The underlying stride dimension index.</typeparam>
/// <typeparam name="TStride">The stride type.</typeparam>
public interface IStridedArrayView<T, TStrideIndex, TStride> : IArrayView<T>
    where T : unmanaged
    where TStrideIndex : struct, IGenericIndex<TStrideIndex>
    where TStride : struct, IStride<TStrideIndex>
{
    /// <summary>
    /// Returns the current stride.
    /// </summary>
    TStride Stride { get; }
}

/// <summary>
/// Represents an abstract array view.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
/// <typeparam name="TIndex">The index type.</typeparam>
public interface IArrayView<T, TIndex> : IArrayView
    where T : unmanaged
    where TIndex : struct, IGenericIndex<TIndex>
{
    /// <summary>
    /// Returns the extent of this view.
    /// </summary>
    TIndex Extent { get; }

    /// <summary>
    /// Access the element at the given index.
    /// </summary>
    /// <param name="index">The element index.</param>
    /// <returns>The element at the given index.</returns>
    ref T this[TIndex index] { get; }
}

/// <summary>
/// Represents an abstract array view.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
/// <typeparam name="TIndex">The 32-bit index type.</typeparam>
/// <typeparam name="TLongIndex">The 64-bit index type.</typeparam>
/// <typeparam name="TStride">The stride type.</typeparam>
public interface IArrayView<T, TIndex, TLongIndex, TStride> :
    IArrayView<T, TLongIndex>,
    IStridedArrayView<T, TIndex, TStride>
    where T : unmanaged
    where TIndex : struct, IIntIndex<TIndex, TLongIndex>
    where TLongIndex : struct, ILongIndex<TLongIndex, TIndex>
    where TStride : struct, IStride<TIndex>
{
    /// <summary>
    /// Returns the 32-bit length of this array view.
    /// </summary>
    int IntLength { get; }

    /// <summary>
    /// Returns the 32-bit extent of this view.
    /// </summary>
    TIndex IntExtent { get; }

    /// <summary>
    /// Access the element at the given index.
    /// </summary>
    /// <param name="index">The element index.</param>
    /// <returns>The element at the given index.</returns>
    ref T this[TIndex index] { get; }
}

/// <summary>
/// Represents a generic view to a contiguous chunk of memory.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
[DebuggerTypeProxy(typeof(DebugArrayView<>))]
[DebuggerDisplay("Extent = {Extent}, Length = {Length}")]
public readonly struct ArrayView<T> :
    IArrayView<T, Index1D, LongIndex1D, Stride1D.Dense>,
    IContiguousArrayView<T>
    where T : unmanaged
{
    #region Static

    /// <summary>
    /// Represents the native size of a single element.
    /// </summary>
    public static readonly int ElementSize = Interop.SizeOf<T>();

    /// <summary>
    /// Represents an empty view that is not valid and has a length of 0 elements.
    /// </summary>
    public static readonly ArrayView<T> Empty;

    #endregion

    #region Instance

    /// <summary>
    /// Constructs a new array view.
    /// </summary>
    /// <param name="source">The source.</param>
    /// <param name="index">The base index.</param>
    /// <param name="length">The extent (number of elements).</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="index"/> or <paramref name="length"/> is negative.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [NotInsideKernel]
    public ArrayView(MemoryBuffer source, long index, long length)
    {
        if (index < 0L)
        {
            throw ArgumentChecks.OutOfRange(
                nameof(index),
                index,
                RuntimeErrorMessages.ArgumentNegative);
        }
        if (length < 0L)
        {
            throw ArgumentChecks.OutOfRange(
                nameof(length),
                length,
                RuntimeErrorMessages.ArgumentNegative);
        }

        Buffer = source;
        Index = index;
        Length = length;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Returns the associated buffer.
    /// </summary>
    /// <remarks>This property is not supported on accelerators.</remarks>
    internal MemoryBuffer Buffer { [NotInsideKernel] get; }

    /// <summary>
    /// A private interface implementation of the <see cref="Buffer"/> property.
    /// </summary>
    /// <remarks>This property is not supported on accelerators.</remarks>
    readonly MemoryBuffer IArrayView.Buffer => Buffer;

    /// <summary>
    /// Returns the index of this view.
    /// </summary>
    internal long Index { get; }

    /// <summary>
    /// Returns the index pointing into the parent buffer.
    /// </summary>
    /// <remarks>This property is not supported on accelerators.</remarks>
    readonly long IContiguousArrayView.Index
    {
        [NotInsideKernel]
        get => Index;
    }

    /// <summary>
    /// Returns the index in bytes of the given view.
    /// </summary>
    /// <returns>The index in bytes of the given view.</returns>
    /// <remarks>This property is not supported on accelerators.</remarks>
    readonly long IContiguousArrayView.IndexInBytes
    {
        [NotInsideKernel]
        get => GetIndexInBytes();
    }

    /// <summary>
    /// Returns the statically known element size.
    /// </summary>
    readonly int IArrayView.ElementSize => ElementSize;

    /// <summary>
    /// Returns true if this view points to a valid location.
    /// </summary>
    public bool IsValid
    {
        [ViewIntrinsic]
        get => Buffer != null && Length > 0;
    }

    /// <summary>
    /// Ensures that the current view is valid CPU buffer.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void EnsureCPUBuffer() =>
        Trace.Assert(
            Buffer.AcceleratorType == AcceleratorType.CPU,
            "Cannot access a non-CPU buffer directly");

    /// <summary>
    /// Returns the extent of this view.
    /// </summary>
    public LongIndex1D Extent
    {
        [ViewIntrinsic]
        get => new(Length);
    }

    /// <summary>
    /// Returns the dense stride of this view.
    /// </summary>
    public Stride1D.Dense Stride
    {
        [ViewIntrinsic]
        get => new();
    }

    /// <summary>
    /// Returns the extent of this view.
    /// </summary>
    public Index1D IntExtent
    {
        [ViewIntrinsic]
        get => Extent.ToIntIndex();
    }

    /// <summary>
    /// Returns the length of this array view.
    /// </summary>
    public long Length
    {
        [ViewIntrinsic]
        get;
    }

    /// <summary>
    /// Returns the length of this array view.
    /// </summary>
    public int IntLength
    {
        [ViewIntrinsic]
        get
        {
            IndexTypeExtensions.AssertIntIndexRange(Length);
            return (int)Length;
        }
    }

    /// <summary>
    /// Returns the length of this array view in bytes.
    /// </summary>
    public long LengthInBytes
    {
        [ViewIntrinsic]
        get => Length * ElementSize;
    }

    /// <summary>
    /// Access the element at the given index.
    /// </summary>
    /// <param name="index">The element index.</param>
    /// <returns>The element at the given index.</returns>
    /// <exception cref="IndexOutOfRangeException">
    /// Thrown on the host if <paramref name="index"/> is out of the range of this view.
    /// </exception>
    public unsafe ref T this[Index1D index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [ViewIntrinsic]
        get => ref this[(long)index.X];
    }

    /// <summary>
    /// Access the element at the given index.
    /// </summary>
    /// <param name="index">The element index.</param>
    /// <returns>The element at the given index.</returns>
    /// <exception cref="IndexOutOfRangeException">
    /// Thrown on the host if <paramref name="index"/> is out of the range of this view.
    /// </exception>
    public unsafe ref T this[LongIndex1D index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [ViewIntrinsic]
        get => ref this[index.X];
    }

    /// <summary>
    /// Access the element at the given index.
    /// </summary>
    /// <param name="index">The element index.</param>
    /// <returns>The element at the given index.</returns>
    /// <exception cref="IndexOutOfRangeException">
    /// Thrown on the host if <paramref name="index"/> is out of the range of this view.
    /// </exception>
    public unsafe ref T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [ViewIntrinsic]
        get => ref this[(long)index];
    }

    /// <summary>
    /// Access the element at the given index.
    /// </summary>
    /// <param name="index">The element index.</param>
    /// <returns>The element at the given index.</returns>
    /// <exception cref="IndexOutOfRangeException">
    /// Thrown on the host if <paramref name="index"/> is out of the range of this view.
    /// </exception>
    public unsafe ref T this[long index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        [ViewIntrinsic]
        [SuppressMessage(
            "Design",
            "CA1065:Do not raise exceptions in unexpected locations",
            Justification = "Host indexers throw the exception that arrays throw")]
        get
        {
            if ((ulong)index >= (ulong)Length)
                throw ArgumentChecks.IndexOutOfRange(index, Length);
            EnsureCPUBuffer();
            ref var ptr = ref LoadEffectiveAddress(index);
            return ref Unsafe.As<byte, T>(ref ptr);
        }
    }

    #endregion

    #region Methods

    /// <summary>
    /// Returns the index in bytes of the given view.
    /// </summary>
    /// <returns>The index in bytes of the given view.</returns>
    /// <remarks>This method is not supported on accelerators.</remarks>
    [NotInsideKernel]
    internal long GetIndexInBytes() => Index * ElementSize;

    /// <summary>
    /// Converts the given generic array view into a raw view of bytes.
    /// </summary>
    /// <returns>The raw array view.</returns>
    /// <remarks>This method is not supported on accelerators.</remarks>
    [NotInsideKernel]
    ArrayView<byte> IContiguousArrayView.AsRawArrayView() =>
        new(Buffer, GetIndexInBytes(), LengthInBytes);

    /// <summary>
    /// Computes the number of unaligned elements in this view while taking the given
    /// alignment into account. The alignment is the one of the address kernels see
    /// (<see cref="MemoryBuffer.DeviceAddress"/>), which is not the native pointer
    /// on Metal and OpenCL.
    /// </summary>
    /// <param name="alignmentInBytes">The alignment in bytes.</param>
    /// <returns>The number of unaligned elements to skip.</returns>
    /// <exception cref="NotSupportedException">
    /// The device address of the buffer is not known for the given alignment.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private long ComputeNumUnalignedElementsToSkip(int alignmentInBytes)
    {
        int maxAlignment = Buffer.MaxDeviceAlignmentInBytes;
        if (alignmentInBytes > maxAlignment)
        {
            throw new NotSupportedException(string.Format(
                RuntimeErrorMessages.NotSupportedHostViewAlignment,
                alignmentInBytes,
                maxAlignment));
        }
        long alignmentOffset = Interop.ComputeAlignmentOffset(
            Buffer.DeviceAddress + GetIndexInBytes(),
            alignmentInBytes);
        return XMath.Min(alignmentOffset / Interop.SizeOf<T>(), Length);
    }

    /// <summary>
    /// Aligns the current array view to the given alignment in bytes and returns a
    /// view spanning the initial unaligned parts of the current view and another
    /// view (main) spanning the remaining aligned elements of the current view.
    /// </summary>
    /// <param name="alignmentInBytes">The basic alignment in bytes.</param>
    /// <returns>
    /// The prefix and main views pointing to non-aligned and aligned sub-views of
    /// this view.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [ViewIntrinsic]
    internal (ArrayView<T> Prefix, ArrayView<T> Main) AlignToInternal(
        int alignmentInBytes)
    {
        long elementsToSkip = ComputeNumUnalignedElementsToSkip(alignmentInBytes);
        return (
            new ArrayView<T>(Buffer, Index, elementsToSkip),
            new ArrayView<T>(Buffer, Index + elementsToSkip, Length - elementsToSkip));
    }

    /// <summary>
    /// Performs an assertion check to verify the alignment of the given array view.
    /// </summary>
    /// <returns>The given input view.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [ViewIntrinsic]
    internal ArrayView<T> AsAlignedInternal(int alignmentInBytes)
    {
        Trace.Assert(
            ComputeNumUnalignedElementsToSkip(alignmentInBytes) == 0,
            RuntimeErrorMessages.InvalidlyAssumedPointerOrViewAlignment);
        return this;
    }

    /// <summary>
    /// Loads the effective address of the current view.
    /// </summary>
    /// <param name="index">The relative element index.</param>
    /// <returns>The effective address.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal unsafe ref byte LoadEffectiveAddress(long index) =>
        ref Interop.ComputeEffectiveAddress(
            ref Unsafe.AsRef<byte>(Buffer.NativePtr.ToPointer()),
            Index + index,
            ElementSize);

    /// <summary>
    /// Loads the effective address of the current view.
    /// </summary>
    /// <param name="index">The relative element index.</param>
    /// <returns>The effective address.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal unsafe IntPtr LoadEffectiveAddressAsPtr(long index) =>
        new(Unsafe.AsPointer(ref LoadEffectiveAddress(index)));

    /// <summary>
    /// Loads the effective address of the current view.
    /// </summary>
    /// <returns>The effective address.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal unsafe ref byte LoadEffectiveAddress() =>
        ref LoadEffectiveAddress(0L);

    /// <summary>
    /// Loads the effective address of the current view.
    /// </summary>
    /// <returns>The effective address.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal unsafe IntPtr LoadEffectiveAddressAsPtr() =>
        LoadEffectiveAddressAsPtr(0L);

    /// <summary>
    /// Returns a sub view of the current view starting at the given offset.
    /// </summary>
    /// <param name="index">The starting offset.</param>
    /// <returns>The new sub view.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="index"/> is out of range. Kernels compiled for
    /// accelerators do not check the range, since the compiler lowers this method
    /// to an intrinsic; the CPU accelerator calls this method and throws as well.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ArrayView<T> SubView(long index)
    {
        if (!(index >= 0 && index < Length || index == 0 && Length < 1))
        {
            throw ArgumentChecks.OutOfRange(
                nameof(index),
                index,
                RuntimeErrorMessages.SubViewOutOfRange);
        }
        return SubView(index, Length - index);
    }

    /// <summary>
    /// Returns a sub view of the current view starting at the given offset.
    /// </summary>
    /// <param name="index">The starting offset.</param>
    /// <param name="subViewLength">The extent of the new sub view.</param>
    /// <returns>The new sub view.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="index"/> or <paramref name="subViewLength"/> is
    /// out of range. Kernels compiled for accelerators do not check the range, since
    /// the compiler lowers this method to an intrinsic; the CPU accelerator calls
    /// this method and throws as well.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [ViewIntrinsic]
    public ArrayView<T> SubView(int index, int subViewLength) =>
        SubView((long)index, subViewLength);

    /// <summary>
    /// Returns a sub view of the current view starting at the given offset.
    /// </summary>
    /// <param name="index">The starting offset.</param>
    /// <param name="subViewLength">The extent of the new sub view.</param>
    /// <returns>The new sub view.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown if <paramref name="index"/> or <paramref name="subViewLength"/> is
    /// out of range. Kernels compiled for accelerators do not check the range, since
    /// the compiler lowers this method to an intrinsic; the CPU accelerator calls
    /// this method and throws as well.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [ViewIntrinsic]
    public ArrayView<T> SubView(long index, long subViewLength)
    {
        if (!(index >= 0 && index < Length || index == 0 && Length < 1))
        {
            throw ArgumentChecks.OutOfRange(
                nameof(index),
                index,
                RuntimeErrorMessages.SubViewOutOfRange);
        }
        // Compare against the remaining length to avoid overflowing index + length;
        // index <= Length holds at this point.
        if (subViewLength < 0 || subViewLength > Length - index)
        {
            throw ArgumentChecks.OutOfRange(
                nameof(subViewLength),
                subViewLength,
                RuntimeErrorMessages.SubViewOutOfRange);
        }
        index += Index;
        return new ArrayView<T>(Buffer, index, subViewLength);
    }

    /// <summary>
    /// Casts the current array view into another array-view type.
    /// </summary>
    /// <typeparam name="TOther">The target type.</typeparam>
    /// <returns>The casted array view.</returns>
    /// <remarks>
    /// The start of a view that is not empty must be a multiple of the size of
    /// <typeparamref name="TOther"/> in bytes. The host asserts this; kernels do not
    /// check it.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [ViewIntrinsic]
    public readonly ArrayView<TOther> Cast<TOther>()
        where TOther : unmanaged
    {
        // An empty view holds no bytes, so its start does not have to be aligned
        Trace.Assert(
            Length == 0 || Index * ElementSize % ArrayView<TOther>.ElementSize == 0,
            RuntimeErrorMessages.NotSupportedUnalignedViewCast);
        var castContext = StrideExtensions.CreateCastContext(
            ElementSize,
            ArrayView<TOther>.ElementSize);
        long newExtent = castContext.ComputeNewExtent(Extent);
        long newIndex = castContext.ComputeNewExtent(Index);
        return new ArrayView<TOther>(Buffer, newIndex, newExtent);
    }

    #endregion

    #region Object

    /// <summary>
    /// Returns the string representation of this view.
    /// </summary>
    /// <returns>The string representation of this view.</returns>
    /// <remarks>This method is not supported on accelerators.</remarks>
    [NotInsideKernel]
    public readonly override string ToString() => $"{Index} [{Length}]";

    #endregion

    #region Operators

    /// <summary>
    /// Converts the given specialized array view into a corresponding generic view.
    /// </summary>
    /// <returns>The corresponding generic view.</returns>
    public static implicit operator ArrayView1D<T, Stride1D.Dense>(ArrayView<T> view) =>
        new(view, view.Extent, default);

    /// <summary>
    /// Converts the given specialized array view into a corresponding generic view.
    /// </summary>
    /// <returns>The corresponding generic view.</returns>
    public static implicit operator ArrayView<T>(ArrayView1D<T, Stride1D.Dense> view) =>
        view.BaseView.SubView(0, view.Length);

    #endregion
}

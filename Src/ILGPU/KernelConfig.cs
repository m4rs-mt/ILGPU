// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2020-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelConfig.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ILGPU;

/// <summary>
/// A single kernel configuration for an explicitly grouped kernel in int32 space.
/// </summary>
/// <remarks>
/// A group size of 0 lets the accelerator choose the group size: the grid size
/// is then the number of threads to launch, rounded up to whole groups. Negative
/// group sizes and negative grid sizes are invalid, and launches with them throw
/// an <see cref="ArgumentOutOfRangeException"/> for the parameter kernelConfig on
/// every accelerator, whose actual value is the offending size.
/// <para>
/// The constructors taking 2D or 3D group dimensions store the group as its size.
/// They throw an <see cref="ArgumentOutOfRangeException"/> if a group component is
/// negative, or if the group size (the product of the components) exceeds
/// <see cref="int.MaxValue"/>. A group with a component of 0 has size 0, so it lets
/// the accelerator choose the group size, and its other components are not used.
/// </para>
/// <para>
/// The constructors taking 2D or 3D grid dimensions store the grid as its size.
/// They throw an <see cref="ArgumentOutOfRangeException"/> if a grid component is
/// negative, even if the product of the components is positive.
/// </para>
/// </remarks>
/// <param name="Dimension">The overall kernel dimension.</param>
/// <param name="SharedMemoryBytes">
/// The optional number of bytes to dynamically allocate in shared memory.
/// </param>
[Serializable]
[StructLayout(LayoutKind.Sequential)]
public readonly record struct KernelConfig(
    KernelSize Dimension,
    int SharedMemoryBytes = 0)
{
    #region Instance

    /// <summary>
    /// Constructs a new kernel configuration.
    /// </summary>
    /// <param name="gridDim">The grid dimension to use.</param>
    /// <param name="groupDim">The group dimension to use.</param>
    /// <param name="sharedMemoryBytes">
    /// The dynamic shared memory configuration.
    /// </param>
    public KernelConfig(
        Index1D gridDim,
        Index1D groupDim,
        int sharedMemoryBytes = 0)
        : this(new(gridDim, groupDim), sharedMemoryBytes)
    { }

    /// <summary>
    /// Constructs a new kernel configuration.
    /// </summary>
    /// <param name="gridDim">The grid dimension to use.</param>
    /// <param name="groupDim">The group dimension to use.</param>
    /// <param name="sharedMemoryBytes">
    /// The dynamic shared memory configuration.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case a component of <paramref name="gridDim"/> or <paramref name="groupDim"/>
    /// is negative, or the size of <paramref name="groupDim"/> exceeds
    /// <see cref="int.MaxValue"/>.
    /// </exception>
    public KernelConfig(
        Index2D gridDim,
        Index2D groupDim,
        int sharedMemoryBytes = 0)
        : this(GetGridSize(gridDim), GetGroupSize(groupDim), sharedMemoryBytes)
    { }

    /// <summary>
    /// Constructs a new kernel configuration.
    /// </summary>
    /// <param name="gridDim">The grid dimension to use.</param>
    /// <param name="groupDim">The group dimension to use.</param>
    /// <param name="sharedMemoryBytes">
    /// The dynamic shared memory configuration.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case a component of <paramref name="gridDim"/> or <paramref name="groupDim"/>
    /// is negative, or the size of <paramref name="groupDim"/> exceeds
    /// <see cref="int.MaxValue"/>.
    /// </exception>
    public KernelConfig(
        Index3D gridDim,
        Index3D groupDim,
        int sharedMemoryBytes = 0)
        : this(GetGridSize(gridDim), GetGroupSize(groupDim), sharedMemoryBytes)
    { }

    /// <summary>
    /// Constructs a new kernel configuration.
    /// </summary>
    /// <param name="gridDim">The grid dimension to use.</param>
    /// <param name="groupDim">The group dimension to use.</param>
    /// <param name="sharedMemoryBytes">
    /// The dynamic shared memory configuration.
    /// </param>
    public KernelConfig(
        LongIndex1D gridDim,
        Index1D groupDim,
        int sharedMemoryBytes = 0)
        : this(new(gridDim, groupDim), sharedMemoryBytes)
    { }

    /// <summary>
    /// Constructs a new kernel configuration.
    /// </summary>
    /// <param name="gridDim">The grid dimension to use.</param>
    /// <param name="groupDim">The group dimension to use.</param>
    /// <param name="sharedMemoryBytes">
    /// The dynamic shared memory configuration.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case a component of <paramref name="gridDim"/> or <paramref name="groupDim"/>
    /// is negative, or the size of <paramref name="groupDim"/> exceeds
    /// <see cref="int.MaxValue"/>.
    /// </exception>
    public KernelConfig(
        LongIndex2D gridDim,
        Index2D groupDim,
        int sharedMemoryBytes = 0)
        : this(GetGridSize(gridDim), GetGroupSize(groupDim), sharedMemoryBytes)
    { }

    /// <summary>
    /// Constructs a new kernel configuration.
    /// </summary>
    /// <param name="gridDim">The grid dimension to use.</param>
    /// <param name="groupDim">The group dimension to use.</param>
    /// <param name="sharedMemoryBytes">
    /// The dynamic shared memory configuration.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case a component of <paramref name="gridDim"/> or <paramref name="groupDim"/>
    /// is negative, or the size of <paramref name="groupDim"/> exceeds
    /// <see cref="int.MaxValue"/>.
    /// </exception>
    public KernelConfig(
        LongIndex3D gridDim,
        Index3D groupDim,
        int sharedMemoryBytes = 0)
        : this(GetGridSize(gridDim), GetGroupSize(groupDim), sharedMemoryBytes)
    { }

    /// <summary>
    /// Returns the size of the given grid dimension.
    /// </summary>
    /// <param name="gridDim">The grid dimension.</param>
    /// <returns>The grid size.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case a component of <paramref name="gridDim"/> is negative.
    /// </exception>
    private static long GetGridSize(LongIndex2D gridDim)
    {
        if (gridDim.X < 0 || gridDim.Y < 0)
            throw NegativeGridDimension(gridDim);
        return gridDim.Size;
    }

    /// <summary>
    /// Returns the size of the given grid dimension.
    /// </summary>
    /// <param name="gridDim">The grid dimension.</param>
    /// <returns>The grid size.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case a component of <paramref name="gridDim"/> is negative.
    /// </exception>
    private static long GetGridSize(LongIndex3D gridDim)
    {
        if (gridDim.X < 0 || gridDim.Y < 0 || gridDim.Z < 0)
            throw NegativeGridDimension(gridDim);
        return gridDim.Size;
    }

    /// <summary>
    /// Creates the exception for a grid dimension with a negative component.
    /// </summary>
    /// <param name="gridDim">The grid dimension.</param>
    /// <returns>The exception to throw.</returns>
    private static ArgumentOutOfRangeException NegativeGridDimension(
        object gridDim) =>
        new(
            nameof(gridDim),
            gridDim,
            string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.InvalidKernelConfigNegativeGridDimension,
                gridDim));

    /// <summary>
    /// Returns the size of the given group dimension.
    /// </summary>
    /// <param name="groupDim">The group dimension.</param>
    /// <returns>The group size.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case a component of <paramref name="groupDim"/> is negative, or the group
    /// size exceeds <see cref="int.MaxValue"/>.
    /// </exception>
    private static int GetGroupSize(Index2D groupDim)
    {
        if (groupDim.X < 0 || groupDim.Y < 0)
            throw NegativeGroupDimension(groupDim);
        return ToGroupSize((long)groupDim.X * groupDim.Y, groupDim);
    }

    /// <summary>
    /// Returns the size of the given group dimension.
    /// </summary>
    /// <param name="groupDim">The group dimension.</param>
    /// <returns>The group size.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case a component of <paramref name="groupDim"/> is negative, or the group
    /// size exceeds <see cref="int.MaxValue"/>.
    /// </exception>
    private static int GetGroupSize(Index3D groupDim)
    {
        if (groupDim.X < 0 || groupDim.Y < 0 || groupDim.Z < 0)
            throw NegativeGroupDimension(groupDim);
        // X * Y fits into a long, but its product with Z may not
        long size = (long)groupDim.X * groupDim.Y;
        if (size > int.MaxValue && groupDim.Z > 0)
            throw GroupDimensionTooLarge(groupDim);
        return ToGroupSize(size * groupDim.Z, groupDim);
    }

    /// <summary>
    /// Returns the given size of a group dimension as a group size.
    /// </summary>
    /// <param name="size">The size of the group dimension.</param>
    /// <param name="groupDim">The group dimension.</param>
    /// <returns>The group size.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case <paramref name="size"/> exceeds <see cref="int.MaxValue"/>.
    /// </exception>
    private static int ToGroupSize(long size, object groupDim) =>
        size <= int.MaxValue ? (int)size : throw GroupDimensionTooLarge(groupDim);

    /// <summary>
    /// Creates the exception for a group dimension with a negative component.
    /// </summary>
    /// <param name="groupDim">The group dimension.</param>
    /// <returns>The exception to throw.</returns>
    private static ArgumentOutOfRangeException NegativeGroupDimension(
        object groupDim) =>
        new(
            nameof(groupDim),
            groupDim,
            string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.InvalidKernelConfigNegativeGroupDimension,
                groupDim));

    /// <summary>
    /// Creates the exception for a group dimension whose size exceeds
    /// <see cref="int.MaxValue"/>.
    /// </summary>
    /// <param name="groupDim">The group dimension.</param>
    /// <returns>The exception to throw.</returns>
    private static ArgumentOutOfRangeException GroupDimensionTooLarge(
        object groupDim) =>
        new(
            nameof(groupDim),
            groupDim,
            string.Format(
                CultureInfo.CurrentCulture,
                RuntimeErrorMessages.InvalidKernelConfigGroupDimensionTooLarge,
                groupDim,
                int.MaxValue));

    #endregion

    #region Properties

    /// <summary>
    /// Returns the global grid dimension.
    /// </summary>
    public long GridSize => Dimension.GridSize;

    /// <summary>
    /// Returns the global group dimension of each group.
    /// </summary>
    public int GroupSize => Dimension.GroupSize;

    /// <summary>
    /// Returns true if the group size is 0, which lets the accelerator choose the
    /// group size.
    /// </summary>
    public bool NeedsAutomaticGrouping => GroupSize == 0;

    /// <summary>
    /// Returns true if the current configuration uses dynamic shared memory.
    /// </summary>
    public bool UsesSharedMemory => SharedMemoryBytes > 0;

    /// <summary>
    /// Returns true if this configuration is a valid launch configuration: a
    /// positive grid size and a group size that is positive, or 0 for automatic
    /// grouping.
    /// </summary>
    public bool IsValid => Bitwise.And(GridSize > 0, GroupSize >= 0);

    /// <summary>
    /// Returns the total launch size in terms of number of threads.
    /// </summary>
    public long NumThreads => Dimension.NumThreads;

    #endregion

    #region Methods

    /// <summary>
    /// Creates a configuration that launches the given number of threads and lets
    /// the accelerator choose the group size: its group size is 0 and its grid size
    /// is the number of threads, which the launch rounds up to whole groups.
    /// </summary>
    /// <param name="numDataElements">
    /// The number of threads to launch, one per data element to process.
    /// </param>
    /// <returns>The kernel configuration with an automatic group size.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// In case <paramref name="numDataElements"/> is less than 1.
    /// </exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static KernelConfig ForThreads(long numDataElements) =>
        numDataElements < 1
        ? throw new ArgumentOutOfRangeException(nameof(numDataElements))
        : new(new KernelSize(numDataElements, 0));

    /// <summary>
    /// Specializes grid launch size.
    /// </summary>
    /// <param name="gridSize">Updated grid size information.</param>
    /// <returns>Specialized launch dimensions for actual kernel dispatch.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public KernelConfig WithGridSize(long gridSize) =>
        this with { Dimension = Dimension with { GridSize = gridSize } };

    /// <summary>
    /// Specializes group launch size.
    /// </summary>
    /// <param name="groupSize">Updated group size information.</param>
    /// <returns>Specialized launch dimensions for actual kernel dispatch.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public KernelConfig WithGroupSize(int groupSize) =>
        this with { Dimension = Dimension with { GroupSize = groupSize } };

    /// <summary>
    /// Specializes launch dimensions: a configuration with group size 0 gets the
    /// given group size, with its grid size rounded up to whole groups; other
    /// configurations are returned unchanged.
    /// </summary>
    /// <param name="autoGroupSize">Automatic group size information.</param>
    /// <returns>Specialized launch dimensions for actual kernel dispatch.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public KernelConfig WithAutoGroupSize(int autoGroupSize)
    {
        var dimension = NeedsAutomaticGrouping
            ? new(XMath.DivRoundUp(GridSize, autoGroupSize), autoGroupSize)
            : Dimension;
        return new(dimension, SharedMemoryBytes);
    }

    /// <summary>
    /// Specifies shared memory to be used on top of statically allocated shared memory.
    /// </summary>
    /// <param name="bytesInSharedMemory">The number of bytes to allocate.</param>
    /// <returns>The updated kernel configuration.</returns>
    /// <remarks>
    /// <paramref name="bytesInSharedMemory"/> can be less or equal to zero. In this case
    /// the amount of shared memory will not be changed.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public KernelConfig WithSharedMemory(int bytesInSharedMemory)
    {
        bytesInSharedMemory = Math.Max(bytesInSharedMemory, 0);
        return new(Dimension, SharedMemoryBytes + bytesInSharedMemory);
    }

    /// <summary>
    /// Specifies shared memory to be used on top of statically allocated shared memory.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="length">The number of elements to allocate.</param>
    /// <returns>The updated kernel configuration.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public KernelConfig WithSharedMemory<T>(int length) where T : unmanaged =>
        WithSharedMemory(Interop.SizeOf<T>() * length);

    /// <summary>
    /// Implements a specialized hash code version for kernel configs.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public override int GetHashCode() =>
        HashCode.Combine(Dimension.GetHashCode(), SharedMemoryBytes);

    /// <summary>
    /// Converts the current instance into a dimension tuple.
    /// </summary>
    /// <returns>A dimension tuple representing this kernel configuration.</returns>
    public (LongIndex1D, LongIndex1D) ToDimensions() => (GridSize, GroupSize);

    /// <summary>
    /// Converts the current instance into a value tuple.
    /// </summary>
    /// <returns>A value tuple representing this kernel configuration.</returns>
    public (LongIndex1D, LongIndex1D, int) ToValueTuple() =>
        (GridSize, GroupSize, SharedMemoryBytes);

    /// <summary>
    /// Deconstructs the current instance into a dimension tuple.
    /// </summary>
    /// <param name="gridDim">The grid dimension.</param>
    /// <param name="groupDim">The group dimension.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Deconstruct(out LongIndex1D gridDim, out LongIndex1D groupDim)
    {
        gridDim = GridSize;
        groupDim = GroupSize;
    }

    /// <summary>
    /// Deconstructs the current instance into a value tuple.
    /// </summary>
    /// <param name="gridDim">The grid dimension.</param>
    /// <param name="groupDim">The group dimension.</param>
    /// <param name="sharedMemoryBytes">
    /// Bytes explicitly allocated in shared memory
    /// .</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Deconstruct(
        out LongIndex1D gridDim,
        out LongIndex1D groupDim,
        out int sharedMemoryBytes)
    {
        gridDim = GridSize;
        groupDim = GroupSize;
        sharedMemoryBytes = SharedMemoryBytes;
    }

    #endregion

    #region Operators

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((Index1D, Index1D) dimensions) =>
        new(dimensions.Item1, dimensions.Item2);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((Index3D, Index1D) dimensions) =>
        new(dimensions.Item1, new Index3D(dimensions.Item2, 1, 1));

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((Index3D, Index2D) dimensions) =>
        new(dimensions.Item1, new Index3D(dimensions.Item2, 1));

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((Index2D, Index2D) dimensions) =>
        new(dimensions.Item1, dimensions.Item2);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((Index3D, Index3D) dimensions) =>
        new(dimensions.Item1, dimensions.Item2);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig(
        (Index1D, Index1D, int) dimensions) =>
        new(dimensions.Item1, dimensions.Item2, dimensions.Item3);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig(
        (Index2D, Index2D, int) dimensions) =>
        new(dimensions.Item1, dimensions.Item2, dimensions.Item3);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig(
        (Index3D, Index3D, int) dimensions) =>
        new(dimensions.Item1, dimensions.Item2, dimensions.Item3);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((LongIndex1D, Index1D) dimensions) =>
        new(dimensions.Item1, dimensions.Item2);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((LongIndex3D, Index1D) dimensions) =>
        new(dimensions.Item1, new Index3D((int)dimensions.Item2, 1, 1));

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((LongIndex3D, Index2D) dimensions) =>
        new(dimensions.Item1, new Index3D(dimensions.Item2, 1));

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((LongIndex2D, Index2D) dimensions) =>
        new(dimensions.Item1, dimensions.Item2);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig((LongIndex3D, Index3D) dimensions) =>
        new(dimensions.Item1, dimensions.Item2);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig(
        (LongIndex1D, Index1D, int) dimensions) =>
        new(dimensions.Item1, dimensions.Item2, dimensions.Item3);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig(
        (LongIndex2D, Index2D, int) dimensions) =>
        new(dimensions.Item1, dimensions.Item2, dimensions.Item3);

    /// <summary>
    /// Converts the given dimension tuple into an equivalent kernel configuration.
    /// </summary>
    /// <param name="dimensions">The kernel dimensions.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator KernelConfig(
        (LongIndex3D, Index3D, int) dimensions) =>
        new(dimensions.Item1, dimensions.Item2, dimensions.Item3);

    /// <summary>
    /// Converts the given kernel configuration into an equivalent dimension tuple.
    /// </summary>
    /// <param name="config">The kernel configuration to convert.</param>
    public static implicit operator (LongIndex1D, LongIndex1D)(KernelConfig config) =>
        config.ToDimensions();

    /// <summary>
    /// Converts the given kernel configuration into an equivalent value tuple.
    /// </summary>
    /// <param name="config">The kernel configuration to convert.</param>
    public static implicit operator (LongIndex1D, LongIndex1D, int)(
        KernelConfig config) =>
        config.ToValueTuple();

    #endregion
}

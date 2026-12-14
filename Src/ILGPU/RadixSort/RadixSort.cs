// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSort.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration;
using ILGPU.CodeGeneration.Algorithms;
using ILGPU.Runtime;
using System;
using System.Runtime.CompilerServices;

namespace ILGPU.RadixSort;

/// <summary>
/// Implements radix sort extensions for accelerators.
/// </summary>
/// <remarks>
/// The sort is a stable least-significant-digit radix sort over tiles of 1024
/// elements, whose launches choose the group sizes of its kernels. Without configured
/// temporary buffers (<see cref="AcceleratorStream.ConfigureTemporaryBuffers"/>), a
/// call allocates its own temporary memory and completes synchronously; plan the
/// buffers with <see cref="AddRadixSortBuffer{T, TSpecialization}"/> or
/// <see cref="AddRadixSortPairsBuffer{TKey, TValue, TSpecialization}"/> to keep the
/// calls asynchronous.
/// </remarks>
public static class RadixSorter
{
    #region Memory Buffers

    /// <summary>
    /// Adds the temporary buffers of a radix sort of the given number of elements
    /// of the given size: exactly what the sort allocates.
    /// </summary>
    /// <typeparam name="TSpecialization">The specialization to use.</typeparam>
    /// <param name="allocationBuilder">The current allocation builder.</param>
    /// <param name="elementSize">The size of a single element.</param>
    /// <param name="length">The data length.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="elementSize"/> is less than 1, or <paramref name="length"/> is
    /// less than 1 or greater than <see cref="uint.MaxValue"/>.
    /// </exception>
    [NotInsideKernel]
    public static void AddRadixSortBuffer<TSpecialization>(
        this AllocationBuilder allocationBuilder,
        int elementSize,
        long length)
        where TSpecialization : struct, IRadixSortSpecialization
    {
        if (elementSize < 1)
            throw new ArgumentOutOfRangeException(nameof(elementSize));
        if (length < 1 || length > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(length));

        // The temporary elements of every other pass
        allocationBuilder.AddBuffer(elementSize, length);

        // The counters and offsets of the buckets of all tiles
        int numCounters = RadixSortKernels.GetNumCounters<TSpecialization>(
            RadixSortKernels.GetNumTiles(length));
        allocationBuilder.AddBuffer<uint>(numCounters * 2L);

        // The segment sums of the counter scan
        allocationBuilder.AddBuffer<uint>(
            AlgorithmSupport.GetDefaultNumGroups(allocationBuilder.Stream, numCounters));
    }

    /// <summary>
    /// Adds the temporary buffers of a radix sort of the given number of elements:
    /// exactly what the sort allocates.
    /// </summary>
    /// <typeparam name="T">The element type to sort.</typeparam>
    /// <typeparam name="TSpecialization">The specialization to use.</typeparam>
    /// <param name="allocationBuilder">The current allocation builder.</param>
    /// <param name="length">The data length.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is less than 1 or greater than
    /// <see cref="uint.MaxValue"/>.
    /// </exception>
    [NotInsideKernel]
    public static void AddRadixSortBuffer<T, TSpecialization>(
        this AllocationBuilder allocationBuilder,
        long length)
        where T : unmanaged
        where TSpecialization : struct, IRadixSortSpecialization =>
        allocationBuilder.AddRadixSortBuffer<TSpecialization>(
            Interop.SizeOf<T>(),
            length);

    /// <summary>
    /// Adds the temporary buffers of a radix sort of the given number of key-value
    /// pairs: the gathered pairs and the buffers of their radix sort, exactly what
    /// the sort allocates.
    /// </summary>
    /// <typeparam name="TKey">The element key type to sort.</typeparam>
    /// <typeparam name="TValue">The element value type to sort.</typeparam>
    /// <typeparam name="TSpecialization">The specialization to use.</typeparam>
    /// <param name="allocationBuilder">The current allocation builder.</param>
    /// <param name="length">The data length.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="length"/> is less than 1 or greater than
    /// <see cref="uint.MaxValue"/>.
    /// </exception>
    [NotInsideKernel]
    public static void AddRadixSortPairsBuffer<TKey, TValue, TSpecialization>(
        this AllocationBuilder allocationBuilder,
        long length)
        where TKey : unmanaged
        where TValue : unmanaged
        where TSpecialization : struct, IRadixSortSpecialization
    {
        if (length < 1 || length > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(length));

        // The gathered pairs, which the call holds while their radix sort allocates
        // its own buffers
        int elementSize = Interop.SizeOf<(TKey, TValue)>();
        allocationBuilder.AddBuffer(elementSize, length);
        allocationBuilder.AddRadixSortBuffer<TSpecialization>(elementSize, length);
    }

    #endregion

    #region Radix Sort

    /// <summary>
    /// Sorts all values in the given view using the radix sort algorithm. The sort
    /// is stable.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TRadixSortOperation">
    /// The type of the radix-sort operation.
    /// </typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="view">The view to sort.</param>
    /// <remarks>
    /// Without configured temporary buffers the call allocates its own temporary
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The view is longer than <see cref="uint.MaxValue"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The number of bits of the operation is not a positive multiple of two passes
    /// of the specialization.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void RadixSort<T, TRadixSortOperation>(
        this AcceleratorStream stream,
        ArrayView<T> view)
        where T : unmanaged
        where TRadixSortOperation : struct, IRadixSortOperation<T>
    {
        AlgorithmSupport.ThrowNotCompiled("RadixSorter.RadixSort");
        SortCore<
            T,
            Stride1D.Dense,
            TRadixSortOperation,
            RadixSortSpecializations.Specialization4>(stream, view.AsDense());
    }

    /// <summary>
    /// Sorts all values in the given view using the radix sort algorithm. The sort
    /// is stable.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TRadixSortOperation">
    /// The type of the radix-sort operation.
    /// </typeparam>
    /// <typeparam name="TSpecialization">
    /// The specialization type to be used for unrolling and bit increments.
    /// </typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="view">The view to sort.</param>
    /// <remarks>
    /// Without configured temporary buffers the call allocates its own temporary
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The view is longer than <see cref="uint.MaxValue"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The number of bits of the operation is not a positive multiple of two passes
    /// of the specialization.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void RadixSort<T, TRadixSortOperation, TSpecialization>(
        this AcceleratorStream stream,
        ArrayView<T> view)
        where T : unmanaged
        where TRadixSortOperation : struct, IRadixSortOperation<T>
        where TSpecialization : struct, IRadixSortSpecialization
    {
        AlgorithmSupport.ThrowNotCompiled("RadixSorter.RadixSort");
        SortCore<T, Stride1D.Dense, TRadixSortOperation, TSpecialization>(
            stream,
            view.AsDense());
    }

    /// <summary>
    /// Sorts all values in the given view using the radix sort algorithm. The sort
    /// is stable.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The view stride.</typeparam>
    /// <typeparam name="TRadixSortOperation">
    /// The type of the radix-sort operation.
    /// </typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="view">The view to sort.</param>
    /// <remarks>
    /// Without configured temporary buffers the call allocates its own temporary
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The view is longer than <see cref="uint.MaxValue"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The number of bits of the operation is not a positive multiple of two passes
    /// of the specialization.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void RadixSort<T, TStride, TRadixSortOperation>(
        this AcceleratorStream stream,
        ArrayView1D<T, TStride> view)
        where T : unmanaged
        where TStride : struct, IStride1D
        where TRadixSortOperation : struct, IRadixSortOperation<T>
    {
        AlgorithmSupport.ThrowNotCompiled("RadixSorter.RadixSort");
        SortCore<
            T,
            TStride,
            TRadixSortOperation,
            RadixSortSpecializations.Specialization4>(stream, view);
    }

    /// <summary>
    /// Sorts all values in the given view using the radix sort algorithm. The sort
    /// is stable.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The view stride.</typeparam>
    /// <typeparam name="TRadixSortOperation">
    /// The type of the radix-sort operation.
    /// </typeparam>
    /// <typeparam name="TSpecialization">
    /// The specialization type to be used for unrolling and bit increments.
    /// </typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="view">The view to sort.</param>
    /// <remarks>
    /// Without configured temporary buffers the call allocates its own temporary
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The view is longer than <see cref="uint.MaxValue"/>.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The number of bits of the operation is not a positive multiple of two passes
    /// of the specialization.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void RadixSort<T, TStride, TRadixSortOperation, TSpecialization>(
        this AcceleratorStream stream,
        ArrayView1D<T, TStride> view)
        where T : unmanaged
        where TStride : struct, IStride1D
        where TRadixSortOperation : struct, IRadixSortOperation<T>
        where TSpecialization : struct, IRadixSortSpecialization
    {
        AlgorithmSupport.ThrowNotCompiled("RadixSorter.RadixSort");
        SortCore<T, TStride, TRadixSortOperation, TSpecialization>(stream, view);
    }

    /// <summary>
    /// Checks the arguments of a radix sort and sorts the given view: every pair of
    /// passes moves the elements from the view to a temporary buffer and back, so
    /// that the sorted elements end in the view.
    /// </summary>
    private static void SortCore<T, TStride, TRadixSortOperation, TSpecialization>(
        AcceleratorStream stream,
        ArrayView1D<T, TStride> view)
        where T : unmanaged
        where TStride : struct, IStride1D
        where TRadixSortOperation : struct, IRadixSortOperation<T>
        where TSpecialization : struct, IRadixSortSpecialization
    {
        long length = view.Extent.X;
        AlgorithmSupport.ThrowIfLongerThan(
            length,
            uint.MaxValue,
            "RadixSorter.RadixSort",
            nameof(view));
        if (!RadixSortKernels.IsSupported<
            T,
            TRadixSortOperation,
            TSpecialization>())
        {
            AlgorithmSupport.ThrowRadixSortBitsNotSupported();
        }
        if (length < 1)
            return;

        int numBits = RadixSortKernels.GetNumBits<T, TRadixSortOperation>();
        int bitIncrement = RadixSortKernels.GetBitIncrement<TSpecialization>();
        int numTiles = RadixSortKernels.GetNumTiles(length);
        int numCounters = RadixSortKernels.GetNumCounters<TSpecialization>(numTiles);

        // Every buffer depends on the length only, never on a group size
        // (AddRadixSortBuffer plans the same)
        using var tempData = stream.AllocateTemporary<T>(length);
        var tempView = tempData.View.AsDense();
        using var counterData = stream.AllocateTemporary<uint>(numCounters * 2L);
        var counts = counterData.View.SubView(0, numCounters);
        var offsets = counterData.View.SubView(numCounters, numCounters);
        using var sumData = stream.AllocateTemporary<uint>(
            AlgorithmSupport.GetDefaultNumGroups(stream, numCounters));
        var sums = sumData.View;

        // Use loop peeling to avoid swapping the views
        int numGroups = Math.Min(
            numTiles,
            AlgorithmSupport.GetDefaultNumGroups(stream, length));
        for (int shift = 0; shift < numBits; shift += 2 * bitIncrement)
        {
            SortPass<T, TStride, Stride1D.Dense, TRadixSortOperation, TSpecialization>(
                stream,
                view,
                tempView,
                counts,
                offsets,
                sums,
                numTiles,
                numGroups,
                shift);
            SortPass<T, Stride1D.Dense, TStride, TRadixSortOperation, TSpecialization>(
                stream,
                tempView,
                view,
                counts,
                offsets,
                sums,
                numTiles,
                numGroups,
                shift + bitIncrement);
        }
    }

    /// <summary>
    /// Sorts the elements of the input by the bits of one pass into the output:
    /// counts the buckets of every tile, scans the counters into offsets and moves
    /// every element to its offset. Every launch chooses the group size of its
    /// kernel; the kernels agree only on the tiles and the group counts.
    /// </summary>
    private static void SortPass<
        T,
        TInputStride,
        TOutputStride,
        TRadixSortOperation,
        TSpecialization>(
        AcceleratorStream stream,
        ArrayView1D<T, TInputStride> input,
        ArrayView1D<T, TOutputStride> output,
        ArrayView<uint> counts,
        ArrayView<uint> offsets,
        ArrayView<uint> sums,
        int numTiles,
        int numGroups,
        int shift)
        where T : unmanaged
        where TInputStride : struct, IStride1D
        where TOutputStride : struct, IStride1D
        where TRadixSortOperation : struct, IRadixSortOperation<T>
        where TSpecialization : struct, IRadixSortSpecialization
    {
        stream.Launch(KernelConfig.ForGroups(numGroups), index =>
            RadixSortKernels.Count<T, TInputStride, TRadixSortOperation, TSpecialization>(
                input,
                counts,
                numTiles,
                shift));
        ScanCounters(stream, counts, offsets, sums);
        stream.Launch(KernelConfig.ForGroups(numGroups), index =>
            RadixSortKernels.Scatter<
                T,
                TInputStride,
                TOutputStride,
                TRadixSortOperation,
                TSpecialization>(
                input,
                output,
                offsets,
                numTiles,
                shift));
    }

    /// <summary>
    /// Writes the exclusive prefix sums of the counters to the offsets in three
    /// passes over one segment per sum: the sums of the segments, their scan (in
    /// one group), and the scan of every segment.
    /// </summary>
    private static void ScanCounters(
        AcceleratorStream stream,
        ArrayView<uint> counts,
        ArrayView<uint> offsets,
        ArrayView<uint> sums)
    {
        stream.Launch(KernelConfig.ForGroups(sums.Length), index =>
            RadixSortKernels.ReduceCounters(counts, sums));
        stream.Launch(KernelConfig.ForGroups(1), index =>
            RadixSortKernels.ScanCounterSums(sums));
        stream.Launch(KernelConfig.ForGroups(sums.Length), index =>
            RadixSortKernels.ScanCounters(counts, offsets, sums));
    }

    #endregion

    #region Radix Sort Pairs

    /// <summary>
    /// Sorts all keys and values in the given views by the keys using the radix sort
    /// algorithm. The sort is stable: values of equal keys keep their order.
    /// </summary>
    /// <typeparam name="TKey">The key element type.</typeparam>
    /// <typeparam name="TValue">The value element type.</typeparam>
    /// <typeparam name="TRadixSortOperation">
    /// The type of the radix-sort operation.
    /// </typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="keys">The key view to sort.</param>
    /// <param name="values">The value view to sort.</param>
    /// <remarks>
    /// Without configured temporary buffers the call allocates its own temporary
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The keys are empty or longer than <see cref="uint.MaxValue"/>, or the values
    /// are not as long as the keys.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The number of bits of the operation is not a positive multiple of two passes
    /// of the specialization.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void RadixSortPairs<TKey, TValue, TRadixSortOperation>(
        this AcceleratorStream stream,
        ArrayView<TKey> keys,
        ArrayView<TValue> values)
        where TKey : unmanaged
        where TValue : unmanaged
        where TRadixSortOperation : struct, IRadixSortOperation<TKey>
    {
        AlgorithmSupport.ThrowNotCompiled("RadixSorter.RadixSortPairs");
        SortPairsCore<
            TKey,
            TValue,
            Stride1D.Dense,
            Stride1D.Dense,
            TRadixSortOperation,
            RadixSortSpecializations.Specialization4>(
            stream,
            keys.AsDense(),
            values.AsDense());
    }

    /// <summary>
    /// Sorts all keys and values in the given views by the keys using the radix sort
    /// algorithm. The sort is stable: values of equal keys keep their order.
    /// </summary>
    /// <typeparam name="TKey">The key element type.</typeparam>
    /// <typeparam name="TValue">The value element type.</typeparam>
    /// <typeparam name="TRadixSortOperation">
    /// The type of the radix-sort operation.
    /// </typeparam>
    /// <typeparam name="TSpecialization">
    /// The specialization type to be used for unrolling and bit increments.
    /// </typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="keys">The key view to sort.</param>
    /// <param name="values">The value view to sort.</param>
    /// <remarks>
    /// Without configured temporary buffers the call allocates its own temporary
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The keys are empty or longer than <see cref="uint.MaxValue"/>, or the values
    /// are not as long as the keys.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The number of bits of the operation is not a positive multiple of two passes
    /// of the specialization.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void RadixSortPairs<TKey, TValue, TRadixSortOperation, TSpecialization>(
        this AcceleratorStream stream,
        ArrayView<TKey> keys,
        ArrayView<TValue> values)
        where TKey : unmanaged
        where TValue : unmanaged
        where TRadixSortOperation : struct, IRadixSortOperation<TKey>
        where TSpecialization : struct, IRadixSortSpecialization
    {
        AlgorithmSupport.ThrowNotCompiled("RadixSorter.RadixSortPairs");
        SortPairsCore<
            TKey,
            TValue,
            Stride1D.Dense,
            Stride1D.Dense,
            TRadixSortOperation,
            TSpecialization>(stream, keys.AsDense(), values.AsDense());
    }

    /// <summary>
    /// Sorts all keys and values in the given views by the keys using the radix sort
    /// algorithm. The sort is stable: values of equal keys keep their order.
    /// </summary>
    /// <typeparam name="TKey">The key element type.</typeparam>
    /// <typeparam name="TValue">The value element type.</typeparam>
    /// <typeparam name="TKeyStride">The view stride of all keys.</typeparam>
    /// <typeparam name="TValueStride">The view stride of all values.</typeparam>
    /// <typeparam name="TRadixSortOperation">
    /// The type of the radix-sort operation.
    /// </typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="keys">The key view to sort.</param>
    /// <param name="values">The value view to sort.</param>
    /// <remarks>
    /// Without configured temporary buffers the call allocates its own temporary
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The keys are empty or longer than <see cref="uint.MaxValue"/>, or the values
    /// are not as long as the keys.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The number of bits of the operation is not a positive multiple of two passes
    /// of the specialization.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void RadixSortPairs<
        TKey,
        TValue,
        TKeyStride,
        TValueStride,
        TRadixSortOperation>(
        this AcceleratorStream stream,
        ArrayView1D<TKey, TKeyStride> keys,
        ArrayView1D<TValue, TValueStride> values)
        where TKey : unmanaged
        where TValue : unmanaged
        where TKeyStride : struct, IStride1D
        where TValueStride : struct, IStride1D
        where TRadixSortOperation : struct, IRadixSortOperation<TKey>
    {
        AlgorithmSupport.ThrowNotCompiled("RadixSorter.RadixSortPairs");
        SortPairsCore<
            TKey,
            TValue,
            TKeyStride,
            TValueStride,
            TRadixSortOperation,
            RadixSortSpecializations.Specialization4>(stream, keys, values);
    }

    /// <summary>
    /// Sorts all keys and values in the given views by the keys using the radix sort
    /// algorithm. The sort is stable: values of equal keys keep their order.
    /// </summary>
    /// <typeparam name="TKey">The key element type.</typeparam>
    /// <typeparam name="TValue">The value element type.</typeparam>
    /// <typeparam name="TKeyStride">The view stride of all keys.</typeparam>
    /// <typeparam name="TValueStride">The view stride of all values.</typeparam>
    /// <typeparam name="TRadixSortOperation">
    /// The type of the radix-sort operation.
    /// </typeparam>
    /// <typeparam name="TSpecialization">
    /// The specialization type to be used for unrolling and bit increments.
    /// </typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="keys">The key view to sort.</param>
    /// <param name="values">The value view to sort.</param>
    /// <remarks>
    /// Without configured temporary buffers the call allocates its own temporary
    /// memory and completes synchronously.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The keys are empty or longer than <see cref="uint.MaxValue"/>, or the values
    /// are not as long as the keys.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// The number of bits of the operation is not a positive multiple of two passes
    /// of the specialization.
    /// </exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void RadixSortPairs<
        TKey,
        TValue,
        TKeyStride,
        TValueStride,
        TRadixSortOperation,
        TSpecialization>(
        this AcceleratorStream stream,
        ArrayView1D<TKey, TKeyStride> keys,
        ArrayView1D<TValue, TValueStride> values)
        where TKey : unmanaged
        where TValue : unmanaged
        where TKeyStride : struct, IStride1D
        where TValueStride : struct, IStride1D
        where TRadixSortOperation : struct, IRadixSortOperation<TKey>
        where TSpecialization : struct, IRadixSortSpecialization
    {
        AlgorithmSupport.ThrowNotCompiled("RadixSorter.RadixSortPairs");
        SortPairsCore<
            TKey,
            TValue,
            TKeyStride,
            TValueStride,
            TRadixSortOperation,
            TSpecialization>(stream, keys, values);
    }

    /// <summary>
    /// Checks the arguments of a radix sort of pairs, gathers the keys and values
    /// into dense pairs, sorts the pairs by their keys and scatters them back.
    /// </summary>
    private static void SortPairsCore<
        TKey,
        TValue,
        TKeyStride,
        TValueStride,
        TRadixSortOperation,
        TSpecialization>(
        AcceleratorStream stream,
        ArrayView1D<TKey, TKeyStride> keys,
        ArrayView1D<TValue, TValueStride> values)
        where TKey : unmanaged
        where TValue : unmanaged
        where TKeyStride : struct, IStride1D
        where TValueStride : struct, IStride1D
        where TRadixSortOperation : struct, IRadixSortOperation<TKey>
        where TSpecialization : struct, IRadixSortSpecialization
    {
        long length = keys.Extent.X;
        AlgorithmSupport.ThrowIfEmpty(length, nameof(keys));
        AlgorithmSupport.ThrowIfLongerThan(
            length,
            uint.MaxValue,
            "RadixSorter.RadixSortPairs",
            nameof(keys));
        AlgorithmSupport.ThrowIfLengthsDiffer(
            length,
            values.Extent.X,
            nameof(values));
        if (!RadixSortKernels.IsSupported<
            TKey,
            TRadixSortOperation,
            TSpecialization>())
        {
            AlgorithmSupport.ThrowRadixSortBitsNotSupported();
        }

        using var tempData = stream.AllocateTemporary<(TKey, TValue)>(length);
        var tempView = tempData.View;

        // Gather all key value pairs
        stream.Launch(keys.Extent, index =>
            RadixSortKernels.GatherPair(index, keys, values, tempView));

        // Sort all pairs by their keys
        SortCore<
            (TKey, TValue),
            Stride1D.Dense,
            RadixSortPairsOperation<TKey, TValue, TRadixSortOperation>,
            TSpecialization>(stream, tempView.AsDense());

        // Scatter results back
        stream.Launch(keys.Extent, index =>
            RadixSortKernels.ScatterPair(index, tempView, keys, values));
    }

    #endregion
}

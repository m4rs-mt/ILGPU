// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2024-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Permutor.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration;
using ILGPU.CodeGeneration.Algorithms;
using ILGPU.RadixSort;
using ILGPU.Random;
using ILGPU.Runtime;
using System;
using System.Runtime.CompilerServices;

namespace ILGPU.Permutation;

/// <summary>
/// Contains extension methods for permutation operations.
/// </summary>
public static class Permutor
{
    #region Memory Management

    /// <summary>
    /// Adds the temporary buffers of a permutation of elements of the given size: an
    /// upper bound of what <see cref="AddPermutationBuffer{T}(AllocationBuilder, long)"/>
    /// plans exactly. A permutation sorts pairs of a 64-bit key and an element, whose
    /// size depends on the alignment of the element type, which the element size does
    /// not tell: the plan assumes the largest alignment the element size allows.
    /// </summary>
    /// <param name="allocationBuilder">The current allocation builder.</param>
    /// <param name="elementSize">The size of a single element.</param>
    /// <param name="length">The data length.</param>
    [NotInsideKernel]
    public static void AddPermutationBuffer(
       this AllocationBuilder allocationBuilder,
       int elementSize,
       long length)
    {
        if (elementSize < 1)
            throw new ArgumentOutOfRangeException(nameof(elementSize), elementSize, null);
        if (length < 1 || length > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(length), length, null);

        // The pair (ulong, T) is aligned to 8 bytes or to the alignment of T, which
        // is at most the largest power of two that divides the element size
        int alignment = Math.Max(8, elementSize & -elementSize);
        int pairSize = Interop.Align(sizeof(ulong) + elementSize, alignment);

        // The keys, and the buffers of the pairs sort (AddRadixSortPairsBuffer)
        allocationBuilder.AddBuffer<ulong>(length);
        allocationBuilder.AddBuffer(pairSize, length);
        allocationBuilder.AddRadixSortBuffer<RadixSortSpecializations.Specialization4>(
            pairSize,
            length);
    }

    /// <summary>
    /// Adds the temporary buffers of a permutation of elements of the given type:
    /// exactly the memory that a permutation of <paramref name="length"/> elements
    /// allocates.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="allocationBuilder">The current allocation builder.</param>
    /// <param name="length">The data length.</param>
    [NotInsideKernel]
    public static void AddPermutationBuffer<T>(
       this AllocationBuilder allocationBuilder,
       long length)
       where T : unmanaged
    {
        if (length < 1 || length > uint.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(length), length, null);

        // The keys, and the buffers of the pairs sort of the keys and the elements
        allocationBuilder.AddBuffer<ulong>(length);
        allocationBuilder.AddRadixSortPairsBuffer<
            ulong,
            T,
            RadixSortSpecializations.Specialization4>(length);
    }

    #endregion

    #region Entry Points

    /// <summary>
    /// Permutes all elements in a given view randomly: every element gets a random
    /// 64-bit key, and the elements are sorted by their keys. Without configured
    /// temporary buffers, the call allocates and frees its own memory and completes
    /// synchronously; plan the buffers with
    /// <see cref="AddPermutationBuffer{T}(AllocationBuilder, long)"/> for
    /// asynchronous pipelines.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TRandomProvider">The random number provider type.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="view">The elements to permute.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void Permute<T, TRandomProvider>(
        this AcceleratorStream stream,
        ArrayView<T> view)
        where T : unmanaged
        where TRandomProvider : unmanaged, IRandomProvider<TRandomProvider>
    {
        AlgorithmSupport.ThrowNotCompiled("Permutor.Permute");
        stream.Permute<T, Stride1D.Dense, TRandomProvider>(view.AsDense());
    }

    /// <summary>
    /// Permutes all elements in a given view randomly: every element gets a random
    /// 64-bit key, and the elements are sorted by their keys. Without configured
    /// temporary buffers, the call allocates and frees its own memory and completes
    /// synchronously; plan the buffers with
    /// <see cref="AddPermutationBuffer{T}(AllocationBuilder, long)"/> for
    /// asynchronous pipelines.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The stride of all values.</typeparam>
    /// <typeparam name="TRandomProvider">The random number provider type.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="view">The elements to permute.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void Permute<T, TStride, TRandomProvider>(
        this AcceleratorStream stream,
        ArrayView1D<T, TStride> view)
        where T : unmanaged
        where TStride : struct, IStride1D
        where TRandomProvider : unmanaged, IRandomProvider<TRandomProvider>
    {
        AlgorithmSupport.ThrowNotCompiled("Permutor.Permute");

        // The number of elements is the extent of the view (the length of a strided
        // view counts the elements of its buffer between them, too)
        long length = view.Extent.X;
        AlgorithmSupport.ThrowIfEmpty(length, nameof(view));
        AlgorithmSupport.ThrowIfLongerThan(
            length,
            uint.MaxValue,
            "Permutor.Permute",
            nameof(view));

        // Give every element its own random key: an implicit launch, whose launch
        // chooses the group size, and whose keys depend on no group size
        ulong seed = PermutationKernels.CreateSeed();
        using var keys = stream.AllocateTemporary<ulong>(length);
        var keyView = keys.View;
        stream.Launch(keyView.Extent, index =>
            keyView[index] = PermutationKernels.GetKey<TRandomProvider>(seed, index));

        // Sort the elements by their keys, as part of this call
        stream.RadixSortPairs<ulong, T, Stride1D.Dense, TStride, AscendingUInt64>(
            keyView.AsDense(),
            view);
    }

    #endregion
}

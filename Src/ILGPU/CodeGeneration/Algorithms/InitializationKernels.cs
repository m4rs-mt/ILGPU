// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InitializationKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Random;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ILGPU.CodeGeneration.Algorithms;

/// <summary>
/// Device code of the element-wise algorithms of <c>ILGPU.Initialization</c>, which
/// ILGPUC compiles at each call of an algorithm.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class InitializationKernels
{
    /// <summary>
    /// Returns the index of the sequence value of the given element: the element
    /// index divided by the batch length, modulo the sequence length.
    /// </summary>
    /// <param name="index">The element index.</param>
    /// <param name="sequenceLength">The length of a single sequence.</param>
    /// <param name="sequenceBatchLength">The length of a single batch.</param>
    /// <returns>The index to pass to the sequencer.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetSequenceIndex(
        long index,
        long sequenceLength,
        long sequenceBatchLength) =>
        index / sequenceBatchLength % sequenceLength;

    /// <summary>
    /// Returns a new host seed for <see cref="CreateThreadProvider{TRandomProvider}"/>.
    /// </summary>
    /// <returns>A random seed.</returns>
    public static ulong CreateSeed() =>
        (ulong)System.Random.Shared.NextInt64(long.MinValue, long.MaxValue);

    /// <summary>
    /// Returns the 64-bit hash of one element from a host seed and the element index
    /// (SplitMix64). For one seed, the hashes of all elements are distinct, since
    /// both the step from index to state and the mixing are bijective.
    /// </summary>
    /// <param name="seed">The seed of the launch.</param>
    /// <param name="index">The element index.</param>
    /// <returns>The hash of the element.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetThreadHash(ulong seed, long index)
    {
        ulong state = seed + (ulong)index * 0x9E3779B97F4A7C15UL;
        state = (state ^ (state >> 30)) * 0xBF58476D1CE4E5B9UL;
        state = (state ^ (state >> 27)) * 0x94D049BB133111EBUL;
        return state ^ (state >> 31);
    }

    /// <summary>
    /// Creates the random provider of one element from a host seed and the element
    /// index: a non-zero XorShift64Star state from the hash of both
    /// (<see cref="GetThreadHash(ulong, long)"/>), from which the provider of the
    /// requested type is created. Every element gets its own provider, for any group
    /// and warp size and any number of active threads.
    /// </summary>
    /// <typeparam name="TRandomProvider">The random provider type.</typeparam>
    /// <param name="seed">The seed of the launch.</param>
    /// <param name="index">The element index.</param>
    /// <returns>The random provider of the element.</returns>
    public static TRandomProvider CreateThreadProvider<TRandomProvider>(
        ulong seed,
        long index)
        where TRandomProvider : unmanaged, IRandomProvider<TRandomProvider>
    {
        var random = new XorShift64Star(GetThreadHash(seed, index) | 1UL);
        return TRandomProvider.CreateProvider(ref random);
    }
}

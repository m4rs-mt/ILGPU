// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PermutationKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Random;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ILGPU.CodeGeneration.Algorithms;

/// <summary>
/// Device code of the permutation algorithm of <c>ILGPU.Permutation</c>, which ILGPUC
/// compiles at each call of the algorithm. Permute assigns a random 64-bit key to
/// every element and sorts the elements by their keys.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class PermutationKernels
{
    /// <summary>
    /// Returns a new host seed of one permutation for
    /// <see cref="GetKey{TRandomProvider}(ulong, long)"/>.
    /// </summary>
    /// <returns>A random seed.</returns>
    public static ulong CreateSeed() => InitializationKernels.CreateSeed();

    /// <summary>
    /// Returns the random sort key of one element: the 64-bit hash of the seed of the
    /// permutation and the element index
    /// (<see cref="InitializationKernels.GetThreadHash(ulong, long)"/>), combined by
    /// XOR with 64 bits drawn from the element's own random provider of type
    /// <typeparamref name="TRandomProvider"/>, which is created from the same hash.
    /// The hash gives every key 64 random bits for every provider, also for providers
    /// whose state has fewer bits: a XorShift32 provider is seeded with 31 random bits,
    /// so its draws alone take at most 2^31 values per element, and keys made of them
    /// would collide for large views and keep the colliding elements in their order.
    /// The key depends on neither the group nor the warp size, nor on the number of
    /// active threads.
    /// </summary>
    /// <typeparam name="TRandomProvider">The random provider type.</typeparam>
    /// <param name="seed">The seed of the permutation.</param>
    /// <param name="index">The element index.</param>
    /// <returns>The random 64-bit key of the element.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetKey<TRandomProvider>(ulong seed, long index)
        where TRandomProvider : unmanaged, IRandomProvider<TRandomProvider>
    {
        ulong hash = InitializationKernels.GetThreadHash(seed, index);
        var state = new XorShift64Star(hash | 1UL);
        var random = TRandomProvider.CreateProvider(ref state);

        // NextLong returns 63 bits; two draws cover all 64 bits of the key
        ulong high = (ulong)random.NextLong();
        ulong low = (ulong)random.NextLong();
        return hash ^ (high << 1) ^ low;
    }
}

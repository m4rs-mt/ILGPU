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
    /// Returns the random sort key of one element: the element's own random provider,
    /// derived from the seed of the permutation and the element index, draws 64 random
    /// bits. The key depends on neither the group nor the warp size, nor on the number
    /// of active threads.
    /// </summary>
    /// <typeparam name="TRandomProvider">The random provider type.</typeparam>
    /// <param name="seed">The seed of the permutation.</param>
    /// <param name="index">The element index.</param>
    /// <returns>The random 64-bit key of the element.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetKey<TRandomProvider>(ulong seed, long index)
        where TRandomProvider : unmanaged, IRandomProvider<TRandomProvider>
    {
        var random = InitializationKernels.CreateThreadProvider<TRandomProvider>(
            seed,
            index);

        // NextLong returns 63 random bits; two draws fill all 64 bits of the key
        ulong high = (ulong)random.NextLong();
        ulong low = (ulong)random.NextLong();
        return (high << 1) ^ low;
    }
}

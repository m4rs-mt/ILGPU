// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2023-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortPairsOperation.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.RadixSort;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ILGPU.CodeGeneration.Algorithms;

/// <summary>
/// A radix sort operation on key-value pairs that sorts by the key part, which
/// RadixSortPairs uses to sort the pairs it gathers. Public, so that the code that
/// ILGPUC compiles at each call of RadixSortPairs can name it.
/// </summary>
/// <typeparam name="TKey">The key type to sort.</typeparam>
/// <typeparam name="TValue">The value type associated to each key.</typeparam>
/// <typeparam name="TOperation">The operation on the keys.</typeparam>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct RadixSortPairsOperation<TKey, TValue, TOperation> :
    IRadixSortOperation<(TKey, TValue)>
    where TKey : unmanaged
    where TValue : unmanaged
    where TOperation : struct, IRadixSortOperation<TKey>
{
    /// <summary>
    /// Returns the number of bits of the parent
    /// <typeparamref name="TOperation"/>.
    /// </summary>
    public static int NumBits => TOperation.NumBits;

    /// <summary>
    /// Returns the default key-value pair based on the parent
    /// <typeparamref name="TOperation"/>.
    /// </summary>
    public static (TKey, TValue) DefaultValue =>
        (TOperation.DefaultValue, default);

    /// <summary>
    /// Extracts the bits from the key part of the given radix-sort pair using
    /// the parent <typeparamref name="TOperation"/>.
    /// </summary>
    /// <param name="value">The pair to map.</param>
    /// <param name="shift">The shift amount in bits.</param>
    /// <param name="bitMask">The lower bit mask bit use.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ExtractRadixBits(
        (TKey, TValue) value,
        int shift,
        int bitMask) =>
        TOperation.ExtractRadixBits(value.Item1, shift, bitMask);
}

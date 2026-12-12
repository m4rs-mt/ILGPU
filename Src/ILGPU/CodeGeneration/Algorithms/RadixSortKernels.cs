// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.RadixSort;
using ILGPU.Runtime;
using System;
using System.ComponentModel;

namespace ILGPU.CodeGeneration.Algorithms;

/// <summary>
/// Device code and sizes of the radix sort of <c>ILGPU.RadixSort</c>, which ILGPUC
/// compiles at each call of RadixSort and RadixSortPairs.
/// </summary>
/// <remarks>
/// The sort is a least-significant-digit radix sort over tiles of
/// <see cref="TileSize"/> elements. Each pass over <c>BitIncrement</c> bits counts
/// the elements of every bucket in every tile (<see cref="Count"/>), scans the
/// counters into the output offsets of the tiles (<see cref="ReduceCounters"/>,
/// <see cref="ScanCounterSums"/> and <see cref="ScanCounters"/>), and moves every
/// element to its offset (<see cref="Scatter"/>), which keeps the order of equal
/// keys. Every kernel loops over its tiles or segments with any number of groups and
/// any group size: the host sizes nothing from a group size, and the launches choose
/// the group size of each kernel. Every thread of a group runs every chunk loop the
/// same number of times, so that all threads reach every collective; threads without
/// an element contribute zero. Every group collective adds 32-bit integers.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class RadixSortKernels
{
    #region Sizes

    /// <summary>
    /// The number of elements of a tile, whose bucket counts the sort computes
    /// together.
    /// </summary>
    public const int TileSize = 1024;

    /// <summary>
    /// Returns the number of tiles of the given number of elements.
    /// </summary>
    /// <param name="length">The number of elements (at most uint.MaxValue).</param>
    /// <returns>The number of tiles, at least 1.</returns>
    public static int GetNumTiles(long length) =>
        (int)Math.Max((length + TileSize - 1) / TileSize, 1L);

    /// <summary>
    /// Returns the number of counters of one pass: one per bucket and tile.
    /// </summary>
    /// <typeparam name="TSpecialization">The specialization.</typeparam>
    /// <param name="numTiles">The number of tiles.</param>
    /// <returns>The number of counters.</returns>
    public static int GetNumCounters<TSpecialization>(int numTiles)
        where TSpecialization : struct, IRadixSortSpecialization =>
        checked(numTiles * TSpecialization.UnrollFactor);

    /// <summary>
    /// Returns the number of bits that the given operation sorts.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TRadixSortOperation">The radix sort operation.</typeparam>
    /// <returns>The number of bits to sort.</returns>
    public static int GetNumBits<T, TRadixSortOperation>()
        where T : unmanaged
        where TRadixSortOperation : struct, IRadixSortOperation<T> =>
        TRadixSortOperation.NumBits;

    /// <summary>
    /// Returns the number of bits that one pass of the given specialization sorts.
    /// </summary>
    /// <typeparam name="TSpecialization">The specialization.</typeparam>
    /// <returns>The number of bits of one pass.</returns>
    public static int GetBitIncrement<TSpecialization>()
        where TSpecialization : struct, IRadixSortSpecialization =>
        TSpecialization.BitIncrement;

    /// <summary>
    /// Returns true if the sort supports the number of bits of the given operation
    /// with the given specialization: a positive multiple of two passes, since the
    /// passes alternate between the view and a temporary buffer and must end in the
    /// view.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TRadixSortOperation">The radix sort operation.</typeparam>
    /// <typeparam name="TSpecialization">The specialization.</typeparam>
    /// <returns>True if the number of bits is supported.</returns>
    public static bool IsSupported<T, TRadixSortOperation, TSpecialization>()
        where T : unmanaged
        where TRadixSortOperation : struct, IRadixSortOperation<T>
        where TSpecialization : struct, IRadixSortSpecialization =>
        TSpecialization.BitIncrement > 0 &&
        TSpecialization.UnrollFactor == 1 << TSpecialization.BitIncrement &&
        TRadixSortOperation.NumBits > 0 &&
        TRadixSortOperation.NumBits % (TSpecialization.BitIncrement * 2) == 0;

    #endregion

    #region Collectives

    /// <summary>
    /// The number of buckets whose counts a packed counter holds.
    /// </summary>
    private const int BucketsPerWord = 2;

    /// <summary>
    /// The number of buckets that one step of <see cref="Count"/> and
    /// <see cref="Scatter"/> handles with two packed counters, a low and a high one.
    /// </summary>
    private const int BucketsPerStep = 2 * BucketsPerWord;

    /// <summary>
    /// The number of bits of the count of one bucket in a packed counter. A count
    /// never exceeds the elements of one tile (<see cref="TileSize"/>), so it fits.
    /// </summary>
    private const int BitsPerBucket = 16;

    /// <summary>
    /// The mask of the count of one bucket in a packed counter.
    /// </summary>
    private const uint BucketMask = (1U << BitsPerBucket) - 1;

    /// <summary>
    /// Returns the packed counter that counts one element of the given bucket of a
    /// word, or 0 if the bucket does not belong to the word.
    /// </summary>
    /// <param name="bucket">The bucket relative to the first bucket of the word.</param>
    private static uint GetPackedFlag(int bucket) =>
        (uint)bucket < BucketsPerWord ? 1U << (bucket * BitsPerBucket) : 0U;

    /// <summary>
    /// Returns the count of the given bucket of a step from its low and high packed
    /// counters.
    /// </summary>
    /// <param name="low">The packed counter of the first buckets of the step.</param>
    /// <param name="high">The packed counter of the last buckets of the step.</param>
    /// <param name="bucket">The bucket relative to the first bucket of the step.</param>
    private static uint GetPackedCount(uint low, uint high, int bucket) =>
        bucket < BucketsPerWord
        ? (low >> (bucket * BitsPerBucket)) & BucketMask
        : (high >> ((bucket - BucketsPerWord) * BitsPerBucket)) & BucketMask;

    /// <summary>
    /// Returns the sum of the values of all threads of the group (valid in the
    /// first thread).
    /// </summary>
    private static uint GroupSum(uint value) =>
        Group.Reduce(value, 0u, (a, b) => a + b);

    /// <summary>
    /// Returns the sum of the values of the threads of the group before this one.
    /// </summary>
    private static uint GroupExclusiveSum(uint value) =>
        Group.ExclusiveScan(value, 0u, (a, b) => a + b);

    /// <summary>
    /// Returns the sum of the values of all threads of the group (in every thread).
    /// </summary>
    private static uint GroupAllSum(uint value) =>
        Group.AllReduce(value, 0u, (a, b) => a + b);

    #endregion

    #region Kernels

    /// <summary>
    /// Counts the elements of every bucket in every tile of the input and writes the
    /// count of bucket b in tile t to <c>counts[b * numTiles + t]</c>. Every counter
    /// is written, so the counters need no initialization. The counts of four
    /// buckets are packed into two 32-bit counters of two buckets each, so that two
    /// group reductions of 32-bit integers combine them.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The stride of the input.</typeparam>
    /// <typeparam name="TRadixSortOperation">The radix sort operation.</typeparam>
    /// <typeparam name="TSpecialization">The specialization.</typeparam>
    /// <param name="input">The elements to count.</param>
    /// <param name="counts">The counters (numTiles * UnrollFactor).</param>
    /// <param name="numTiles">The number of tiles.</param>
    /// <param name="shift">The first bit of this pass.</param>
    public static void Count<T, TStride, TRadixSortOperation, TSpecialization>(
        ArrayView1D<T, TStride> input,
        ArrayView<uint> counts,
        int numTiles,
        int shift)
        where T : unmanaged
        where TStride : struct, IStride1D
        where TRadixSortOperation : struct, IRadixSortOperation<T>
        where TSpecialization : struct, IRadixSortSpecialization
    {
        int numBuckets = TSpecialization.UnrollFactor;
        int bitMask = numBuckets - 1;
        long length = input.Extent.X;
        long groupSize = Group.Dimension;
        for (long tile = Grid.Index; tile < numTiles; tile += Grid.Dimension)
        {
            long start = tile * TileSize;
            long end = Math.Min(start + TileSize, length);
            long numChunks = (end - start + groupSize - 1) / groupSize;
            for (int first = 0; first < numBuckets; first += BucketsPerStep)
            {
                uint low = 0;
                uint high = 0;
                for (long chunk = 0; chunk < numChunks; ++chunk)
                {
                    long index = start + chunk * groupSize + Group.Index;
                    if (index < end)
                    {
                        int bucket = TRadixSortOperation.ExtractRadixBits(
                            input[index],
                            shift,
                            bitMask) - first;
                        low += GetPackedFlag(bucket);
                        high += GetPackedFlag(bucket - BucketsPerWord);
                    }
                }
                uint lowTotal = GroupSum(low);
                uint highTotal = GroupSum(high);
                if (Group.IsFirstThread)
                {
                    int count = Math.Min(BucketsPerStep, numBuckets - first);
                    for (int i = 0; i < count; ++i)
                    {
                        counts[(first + i) * (long)numTiles + tile] =
                            GetPackedCount(lowTotal, highTotal, i);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Moves every element of the input to its position in the output: the offset of
    /// its bucket in its tile plus the number of elements of the same bucket before
    /// it in the tile, so that equal buckets keep their order. The ranks of four
    /// buckets are packed into two 32-bit counters of two buckets each, so that two
    /// group scans of 32-bit integers compute them; the carries of the chunks before
    /// are kept in two packed counters as well.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TInputStride">The stride of the input.</typeparam>
    /// <typeparam name="TOutputStride">The stride of the output.</typeparam>
    /// <typeparam name="TRadixSortOperation">The radix sort operation.</typeparam>
    /// <typeparam name="TSpecialization">The specialization.</typeparam>
    /// <param name="input">The elements to move.</param>
    /// <param name="output">The output (as long as the input).</param>
    /// <param name="offsets">
    /// The exclusive prefix sums of the counters of <see cref="Count"/>.
    /// </param>
    /// <param name="numTiles">The number of tiles.</param>
    /// <param name="shift">The first bit of this pass.</param>
    public static void Scatter<
        T,
        TInputStride,
        TOutputStride,
        TRadixSortOperation,
        TSpecialization>(
        ArrayView1D<T, TInputStride> input,
        ArrayView1D<T, TOutputStride> output,
        ArrayView<uint> offsets,
        int numTiles,
        int shift)
        where T : unmanaged
        where TInputStride : struct, IStride1D
        where TOutputStride : struct, IStride1D
        where TRadixSortOperation : struct, IRadixSortOperation<T>
        where TSpecialization : struct, IRadixSortSpecialization
    {
        int numBuckets = TSpecialization.UnrollFactor;
        int bitMask = numBuckets - 1;
        long length = input.Extent.X;
        long groupSize = Group.Dimension;
        for (long tile = Grid.Index; tile < numTiles; tile += Grid.Dimension)
        {
            long start = tile * TileSize;
            long end = Math.Min(start + TileSize, length);
            long numChunks = (end - start + groupSize - 1) / groupSize;
            for (int first = 0; first < numBuckets; first += BucketsPerStep)
            {
                // The elements of each bucket of this step in the chunks before
                uint lowCarry = 0;
                uint highCarry = 0;
                for (long chunk = 0; chunk < numChunks; ++chunk)
                {
                    long index = start + chunk * groupSize + Group.Index;
                    T value = default;
                    int bucket = -1;
                    uint lowFlag = 0;
                    uint highFlag = 0;
                    if (index < end)
                    {
                        value = input[index];
                        bucket = TRadixSortOperation.ExtractRadixBits(
                            value,
                            shift,
                            bitMask) - first;
                        lowFlag = GetPackedFlag(bucket);
                        highFlag = GetPackedFlag(bucket - BucketsPerWord);
                    }
                    uint lowRank = GroupExclusiveSum(lowFlag);
                    uint highRank = GroupExclusiveSum(highFlag);
                    uint lowTotal = GroupAllSum(lowFlag);
                    uint highTotal = GroupAllSum(highFlag);
                    if ((lowFlag | highFlag) != 0)
                    {
                        long offset = offsets[(first + bucket) * (long)numTiles + tile];
                        uint rank = GetPackedCount(
                            lowCarry + lowRank,
                            highCarry + highRank,
                            bucket);
                        output[offset + rank] = value;
                    }
                    lowCarry += lowTotal;
                    highCarry += highTotal;
                }
            }
        }
    }

    /// <summary>
    /// Pass 1 of the counter scan: writes the sum of the counters of segment k to
    /// <c>sums[k]</c>. The counters are split into <c>sums.Length</c> segments of
    /// equal length (the last one shorter).
    /// </summary>
    /// <param name="counts">The counters.</param>
    /// <param name="sums">The sums of the segments.</param>
    public static void ReduceCounters(ArrayView<uint> counts, ArrayView<uint> sums)
    {
        long length = counts.Length;
        long numSegments = sums.Length;
        long segmentLength = (length + numSegments - 1) / numSegments;
        long groupSize = Group.Dimension;
        for (long segment = Grid.Index;
            segment < numSegments;
            segment += Grid.Dimension)
        {
            long start = Math.Min(segment * segmentLength, length);
            long end = Math.Min(start + segmentLength, length);
            long numChunks = (end - start + groupSize - 1) / groupSize;
            uint sum = 0;
            for (long chunk = 0; chunk < numChunks; ++chunk)
            {
                long index = start + chunk * groupSize + Group.Index;
                if (index < end)
                    sum += counts[index];
            }
            uint total = GroupSum(sum);
            if (Group.IsFirstThread)
                sums[segment] = total;
        }
    }

    /// <summary>
    /// Pass 2 of the counter scan, launched with one group: replaces the sums of the
    /// segments by their exclusive prefix sums, in chunks of the group size, so that
    /// there may be more segments than threads.
    /// </summary>
    /// <param name="sums">The sums of the segments.</param>
    public static void ScanCounterSums(ArrayView<uint> sums)
    {
        if (Grid.Index != 0)
            return;
        long length = sums.Length;
        long groupSize = Group.Dimension;
        long numChunks = (length + groupSize - 1) / groupSize;
        uint carry = 0;
        for (long chunk = 0; chunk < numChunks; ++chunk)
        {
            long index = chunk * groupSize + Group.Index;
            uint value = index < length ? sums[index] : 0u;
            uint prefix = GroupExclusiveSum(value);
            uint total = GroupAllSum(value);
            if (index < length)
                sums[index] = carry + prefix;
            carry += total;
        }
    }

    /// <summary>
    /// Pass 3 of the counter scan: writes the exclusive prefix sums of the counters
    /// to the offsets, starting each segment with its scanned sum.
    /// </summary>
    /// <param name="counts">The counters.</param>
    /// <param name="offsets">The offsets (as long as the counters).</param>
    /// <param name="sums">The exclusive prefix sums of the segments.</param>
    public static void ScanCounters(
        ArrayView<uint> counts,
        ArrayView<uint> offsets,
        ArrayView<uint> sums)
    {
        long length = counts.Length;
        long numSegments = sums.Length;
        long segmentLength = (length + numSegments - 1) / numSegments;
        long groupSize = Group.Dimension;
        for (long segment = Grid.Index;
            segment < numSegments;
            segment += Grid.Dimension)
        {
            long start = Math.Min(segment * segmentLength, length);
            long end = Math.Min(start + segmentLength, length);
            long numChunks = (end - start + groupSize - 1) / groupSize;
            uint carry = sums[segment];
            for (long chunk = 0; chunk < numChunks; ++chunk)
            {
                long index = start + chunk * groupSize + Group.Index;
                uint value = index < end ? counts[index] : 0u;
                uint prefix = GroupExclusiveSum(value);
                uint total = GroupAllSum(value);
                if (index < end)
                    offsets[index] = carry + prefix;
                carry += total;
            }
        }
    }

    #endregion

    #region Pairs

    /// <summary>
    /// Writes the key and the value of the given index to the pair of the index.
    /// </summary>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <typeparam name="TKeyStride">The stride of the keys.</typeparam>
    /// <typeparam name="TValueStride">The stride of the values.</typeparam>
    /// <param name="index">The element index.</param>
    /// <param name="keys">The keys.</param>
    /// <param name="values">The values.</param>
    /// <param name="pairs">The pairs (as long as the keys).</param>
    public static void GatherPair<TKey, TValue, TKeyStride, TValueStride>(
        long index,
        ArrayView1D<TKey, TKeyStride> keys,
        ArrayView1D<TValue, TValueStride> values,
        ArrayView<(TKey, TValue)> pairs)
        where TKey : unmanaged
        where TValue : unmanaged
        where TKeyStride : struct, IStride1D
        where TValueStride : struct, IStride1D =>
        pairs[index] = (keys[index], values[index]);

    /// <summary>
    /// Writes the pair of the given index back to the key and the value of the
    /// index.
    /// </summary>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <typeparam name="TKeyStride">The stride of the keys.</typeparam>
    /// <typeparam name="TValueStride">The stride of the values.</typeparam>
    /// <param name="index">The element index.</param>
    /// <param name="pairs">The pairs (as long as the keys).</param>
    /// <param name="keys">The keys.</param>
    /// <param name="values">The values.</param>
    public static void ScatterPair<TKey, TValue, TKeyStride, TValueStride>(
        long index,
        ArrayView<(TKey, TValue)> pairs,
        ArrayView1D<TKey, TKeyStride> keys,
        ArrayView1D<TValue, TValueStride> values)
        where TKey : unmanaged
        where TValue : unmanaged
        where TKeyStride : struct, IStride1D
        where TValueStride : struct, IStride1D
    {
        var (key, value) = pairs[index];
        keys[index] = key;
        values[index] = value;
    }

    #endregion
}

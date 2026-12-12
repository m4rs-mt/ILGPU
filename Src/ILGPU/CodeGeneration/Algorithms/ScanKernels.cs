// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.ScanReduce;
using System;
using System.ComponentModel;

namespace ILGPU.CodeGeneration.Algorithms;

/// <summary>
/// Device code of the scans of <c>ILGPU.ScanReduce.Scanner</c>, which ILGPUC compiles
/// at each call of a scan.
/// </summary>
/// <remarks>
/// A scan splits its input into tiles of equal length, one per group, whose number
/// the host computes from the input length and device constants. The kernels read
/// <see cref="Group.Dimension"/> and work for every group size that the launch
/// chooses: they process each tile in chunks of one element per thread, and every
/// thread of a group runs the same number of chunks, so that all threads reach every
/// collective. Threads whose element lies outside the tile take part with the
/// identity. The operation of the user goes to the collectives unwrapped, which
/// supports the operations that the collectives support.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ScanKernels
{
    #region Host

    /// <summary>
    /// Returns the length of the tiles of a scan of the given number of elements with
    /// at most the given number of groups: ceil(numElements / numGroups).
    /// </summary>
    /// <param name="numElements">The number of elements to scan (at least 1).</param>
    /// <param name="numGroups">The maximum number of groups (at least 1).</param>
    /// <returns>The length of each tile.</returns>
    public static long GetTileSize(long numElements, int numGroups)
    {
        long groups = Math.Max(numGroups, 1);
        return Math.Max((numElements + groups - 1) / groups, 1L);
    }

    /// <summary>
    /// Returns the number of tiles (and groups) of a scan of the given number of
    /// elements with tiles of the given length: ceil(numElements / tileSize). No tile
    /// is empty.
    /// </summary>
    /// <param name="numElements">The number of elements to scan (at least 1).</param>
    /// <param name="tileSize">The length of each tile.</param>
    /// <returns>The number of tiles.</returns>
    public static int GetNumTiles(long numElements, long tileSize) =>
        (int)Math.Max((numElements + tileSize - 1) / tileSize, 1L);

    #endregion

    #region Multi-Pass

    /// <summary>
    /// The first pass of the multi-pass scan: each group reduces its tile into the
    /// element of <paramref name="sums"/> at its group index.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The stride of the source view.</typeparam>
    /// <param name="source">The source view.</param>
    /// <param name="sums">The sums of the tiles, one per group.</param>
    /// <param name="numElements">The number of elements to scan.</param>
    /// <param name="tileSize">The length of each tile.</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    public static void ReduceTiles<T, TStride>(
        ArrayView1D<T, TStride> source,
        ArrayView<T> sums,
        long numElements,
        long tileSize,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TStride : struct, IStride1D
    {
        long start = Grid.Index * tileSize;
        long end = Math.Min(start + tileSize, numElements);
        T sum = ReduceTile(source, start, end, identity, operation);
        if (Group.IsFirstThread)
            sums[Grid.Index] = sum;
    }

    /// <summary>
    /// The second pass of the multi-pass scan, launched with one group: replaces the
    /// sums of the tiles by their exclusive scan, which is the value that precedes
    /// each tile. The group scans the sums in chunks and carries the total of the
    /// chunks before, so there can be more tiles than threads in the group.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="sums">The sums of the tiles.</param>
    /// <param name="numTiles">The number of tiles.</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    public static void ScanTileSums<T>(
        ArrayView<T> sums,
        int numTiles,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
    {
        // Every thread runs the same number of chunks (uniform for the collectives)
        int numChunks = (int)((numTiles + (long)Group.Dimension - 1) / Group.Dimension);
        T carry = identity;
        for (int chunk = 0; chunk < numChunks; ++chunk)
        {
            long i = (long)chunk * Group.Dimension + Group.Index;
            bool inRange = i < numTiles;
            T value = inRange ? sums[i] : identity;
            T scanned = GroupExclusiveScan(value, identity, operation);
            T total = GroupAllReduce(value, identity, operation);
            if (inRange)
                sums[i] = operation(carry, scanned);
            carry = operation(carry, total);
        }
    }

    /// <summary>
    /// The third pass of the multi-pass scan: each group scans its tile, starting
    /// with the value that precedes the tile.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TSourceStride">The stride of the source view.</typeparam>
    /// <typeparam name="TTargetStride">The stride of the target view.</typeparam>
    /// <typeparam name="TPredicate">The kind of the scan.</typeparam>
    /// <param name="source">The source view.</param>
    /// <param name="target">The target view.</param>
    /// <param name="prefixes">
    /// The values that precede the tiles (the exclusive scan of their sums).
    /// </param>
    /// <param name="numElements">The number of elements to scan.</param>
    /// <param name="tileSize">The length of each tile.</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    public static void ScanTiles<T, TSourceStride, TTargetStride, TPredicate>(
        ArrayView1D<T, TSourceStride> source,
        ArrayView1D<T, TTargetStride> target,
        ArrayView<T> prefixes,
        long numElements,
        long tileSize,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TSourceStride : struct, IStride1D
        where TTargetStride : struct, IStride1D
        where TPredicate : struct, IScanPredicate
    {
        long start = Grid.Index * tileSize;
        long end = Math.Min(start + tileSize, numElements);
        ScanTile<T, TSourceStride, TTargetStride, TPredicate>(
            source,
            target,
            start,
            end,
            prefixes[Grid.Index],
            identity,
            operation);
    }

    #endregion

    #region Single Pass

    /// <summary>
    /// The single-pass scan: each group takes a ticket in the order in which the
    /// groups start, reduces the tile of its ticket, waits for the group of the
    /// previous ticket to publish the value that precedes this tile, publishes the
    /// value that follows it, and scans its tile. A group only waits for groups that
    /// have already started, so the scan does not depend on the order in which the
    /// groups are scheduled. The counters (ticket and number of published tiles)
    /// must be zero before the launch.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TSourceStride">The stride of the source view.</typeparam>
    /// <typeparam name="TTargetStride">The stride of the target view.</typeparam>
    /// <typeparam name="TPredicate">The kind of the scan.</typeparam>
    /// <param name="source">The source view.</param>
    /// <param name="target">The target view.</param>
    /// <param name="carry">
    /// One element: the value that follows the last published tile.
    /// </param>
    /// <param name="counters">
    /// Two counters: the next ticket and the number of published tiles.
    /// </param>
    /// <param name="numElements">The number of elements to scan.</param>
    /// <param name="tileSize">The length of each tile.</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    public static void SinglePassScan<T, TSourceStride, TTargetStride, TPredicate>(
        ArrayView1D<T, TSourceStride> source,
        ArrayView1D<T, TTargetStride> target,
        ArrayView<T> carry,
        ArrayView<int> counters,
        long numElements,
        long tileSize,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TSourceStride : struct, IStride1D
        where TTargetStride : struct, IStride1D
        where TPredicate : struct, IScanPredicate
    {
        int ticket = Group.Broadcast(SinglePassTakeTicket(counters), 0);
        long start = ticket * tileSize;
        long end = Math.Min(start + tileSize, numElements);
        T aggregate = ReduceTile(source, start, end, identity, operation);

        // The first thread waits for the previous tile and publishes this one
        T prefix = identity;
        if (Group.IsFirstThread)
        {
            while (Atomic.Add(ref counters[1], 0) < ticket) { }
            Grid.MemoryFence();
            if (ticket > 0)
                prefix = carry[0];
            carry[0] = operation(prefix, aggregate);
            Grid.MemoryFence();
            Atomic.Add(ref counters[1], 1);
        }
        prefix = Group.Broadcast(prefix, 0);

        ScanTile<T, TSourceStride, TTargetStride, TPredicate>(
            source,
            target,
            start,
            end,
            prefix,
            identity,
            operation);
    }

    /// <summary>
    /// Takes the next ticket of the single-pass scan in the first thread of the
    /// group; the other threads return 0.
    /// </summary>
    /// <param name="counters">The counters of the single-pass scan.</param>
    /// <returns>The ticket in the first thread, 0 otherwise.</returns>
    private static int SinglePassTakeTicket(ArrayView<int> counters) =>
        Group.IsFirstThread ? Atomic.Add(ref counters[0], 1) : 0;

    #endregion

    #region Tiles

    /// <summary>
    /// Reduces the elements [start, end) of the source view with all threads of the
    /// group. The result is valid in the first thread of the group.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TStride">The stride of the source view.</typeparam>
    /// <param name="source">The source view.</param>
    /// <param name="start">The first element of the tile.</param>
    /// <param name="end">The end of the tile (exclusive).</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    /// <returns>The reduced tile (valid in the first thread).</returns>
    private static T ReduceTile<T, TStride>(
        ArrayView1D<T, TStride> source,
        long start,
        long end,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TStride : struct, IStride1D
    {
        // The loop contains no collective, so its trip count may differ per thread
        T value = identity;
        for (long i = start + Group.Index; i < end; i += Group.Dimension)
            value = operation(value, source[i]);
        return GroupReduce(value, identity, operation);
    }

    /// <summary>
    /// Scans the elements [start, end) of the source view into the target view with
    /// all threads of the group, starting with the given value that precedes the
    /// tile.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TSourceStride">The stride of the source view.</typeparam>
    /// <typeparam name="TTargetStride">The stride of the target view.</typeparam>
    /// <typeparam name="TPredicate">The kind of the scan.</typeparam>
    /// <param name="source">The source view.</param>
    /// <param name="target">The target view (may be the source view).</param>
    /// <param name="start">The first element of the tile.</param>
    /// <param name="end">The end of the tile (exclusive).</param>
    /// <param name="carry">The value that precedes the tile.</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    private static void ScanTile<T, TSourceStride, TTargetStride, TPredicate>(
        ArrayView1D<T, TSourceStride> source,
        ArrayView1D<T, TTargetStride> target,
        long start,
        long end,
        T carry,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TSourceStride : struct, IStride1D
        where TTargetStride : struct, IStride1D
        where TPredicate : struct, IScanPredicate
    {
        // Every thread runs the same number of chunks (uniform for the collectives):
        // the bounds of the tile and the group size are the same for the group
        long length = Math.Max(end - start, 0L);
        long numChunks = (length + Group.Dimension - 1) / Group.Dimension;
        for (long chunk = 0; chunk < numChunks; ++chunk)
        {
            long i = start + chunk * Group.Dimension + Group.Index;
            bool inTile = i < end;
            T value = inTile ? source[i] : identity;

            // All reads of the chunk happen before the collectives, all writes
            // after them, so the target may be the source
            T scanned = GroupScan<T, TPredicate>(value, identity, operation);
            T total = GroupAllReduce(value, identity, operation);
            if (inTile)
                target[i] = operation(carry, scanned);
            carry = operation(carry, total);
        }
    }

    #endregion

    #region Collectives

    // The collectives are called in helpers without loops: the frontend resolves the
    // operation of a collective only from a delegate that reaches it without passing
    // through a loop of the calling method, while a delegate passed to a method call
    // inside a loop is resolved

    /// <summary>
    /// Reduces the values of the group (valid in the first thread).
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="value">The value of this thread.</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    /// <returns>The reduced value in the first thread.</returns>
    private static T GroupReduce<T>(T value, T identity, Func<T, T, T> operation)
        where T : unmanaged =>
        Group.Reduce(value, identity, operation);

    /// <summary>
    /// Reduces the values of the group (valid in all threads).
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="value">The value of this thread.</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    /// <returns>The reduced value.</returns>
    private static T GroupAllReduce<T>(T value, T identity, Func<T, T, T> operation)
        where T : unmanaged =>
        Group.AllReduce(value, identity, operation);

    /// <summary>
    /// Scans the values of the group exclusively.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="value">The value of this thread.</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    /// <returns>The scanned value of this thread.</returns>
    private static T GroupExclusiveScan<T>(T value, T identity, Func<T, T, T> operation)
        where T : unmanaged =>
        Group.ExclusiveScan(value, identity, operation);

    /// <summary>
    /// Scans the values of the group inclusively or exclusively, as the scan
    /// predicate says.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TPredicate">The kind of the scan.</typeparam>
    /// <param name="value">The value of this thread.</param>
    /// <param name="identity">The identity of the operation.</param>
    /// <param name="operation">The operation of the scan.</param>
    /// <returns>The scanned value of this thread.</returns>
    private static T GroupScan<T, TPredicate>(
        T value,
        T identity,
        Func<T, T, T> operation)
        where T : unmanaged
        where TPredicate : struct, IScanPredicate
    {
        if (TPredicate.ScanKind == ScanKind.Inclusive)
            return Group.InclusiveScan(value, identity, operation);
        return Group.ExclusiveScan(value, identity, operation);
    }

    #endregion
}

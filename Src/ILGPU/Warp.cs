// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2017-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Warp.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Intrinsic;
using ILGPU.RadixSort;
using System;
using System.Runtime.CompilerServices;

namespace ILGPU;

/// <summary>
/// Contains warp-wide functions.
/// </summary>
/// <remarks>
/// The warp reductions and scans (<c>Reduce</c>, <c>AllReduce</c>,
/// <c>InclusiveScan</c> and <c>ExclusiveScan</c>) combine the values of the lanes of
/// the warp that run, and every running lane must call them. A warp may run fewer
/// lanes than <see cref="Dimension"/> when the lanes that do not run are the last
/// lanes of the warp, as in the last warp of a group and in the warps of implicitly
/// grouped launches, whose threads beyond the extent return. The result of a
/// reduction or scan after a divergent branch or return that leaves other lanes
/// running (for example, only the even lanes) is unspecified: where the operation is
/// implemented with shuffles, such as for 64-bit values on several accelerators, the
/// results are wrong, while a native operation, such as a sum of 32-bit integers, may
/// still return the result of the running lanes.
/// </remarks>
public static partial class Warp
{
    #region General properties

    /// <summary>
    /// Returns the warp size.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The warp size is the same in every warp of a group. The last warp of a group
    /// whose size is not a multiple of the warp size is short: it has fewer lanes
    /// than the warp size, and its lanes are the lanes [0, number of its threads - 1].
    /// Index computations such as <c>Index * Dimension + LaneIndex</c> therefore
    /// give the same results in a short last warp as in the other warps.
    /// </para>
    /// <para>
    /// On the generic OpenCL target, whose sub-group size the device driver picks,
    /// this is the maximum sub-group size of the kernel (<c>get_max_sub_group_size</c>),
    /// not the size of the current sub-group, which is smaller in a short last
    /// sub-group. The other accelerators and OpenCL targets know the warp size at
    /// compile time.
    /// </para>
    /// </remarks>
    public static int Dimension
    {
        [WarpIntrinsic]
        get => throw new InvalidKernelOperationException();
    }

    /// <summary>
    /// Returns the current lane index [0, WarpSize - 1].
    /// </summary>
    public static int LaneIndex
    {
        [WarpIntrinsic]
        get => throw new InvalidKernelOperationException();
    }

    /// <summary>
    /// Returns true if the current lane is the first lane.
    /// </summary>
    public static bool IsFirstLane => LaneIndex == 0;

    /// <summary>
    /// Returns true if the current lane is the last lane.
    /// </summary>
    /// <remarks>
    /// The last lane is the lane <see cref="Dimension"/> - 1, so a short last warp of
    /// a group, which has fewer lanes than the warp size, has no last lane.
    /// </remarks>
    public static bool IsLastLane => LaneIndex == Dimension - 1;

    /// <summary>
    /// Returns the current warp index in the range [0, NumUsedWarps - 1] in the current
    /// group.
    /// </summary>
    /// <returns>The current warp index in the range [0, NumUsedWarps - 1].</returns>
    public static int Index
    {
        [WarpIntrinsic]
        get => throw new InvalidKernelOperationException();
    }

    /// <summary>
    /// Returns true if the current warp is the first warp in the group.
    /// </summary>
    public static bool IsFirstWarp => Index == 0;

    /// <summary>
    /// Returns a lane bit mask including all lanes in a single warp.
    /// </summary>
    public static int Mask => Dimension - 1;

    /// <summary>
    /// Returns the current warp index in the range [0, NumUsedWarps - 1] in the current
    /// grid.
    /// </summary>
    /// <returns>The current warp index in the range [0, NumUsedWarps - 1].</returns>
    public static long GlobalIndex
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            int groupStride = XMath.DivRoundUp(Group.Dimension, Dimension);
            return Grid.Index * groupStride + Index;
        }
    }

    #endregion

    #region Barriers

    /// <summary>
    /// Executes a thread barrier in the scope of a warp.
    /// </summary>
    /// <remarks>
    /// Only the lanes of the calling warp synchronize; other warps of the group are
    /// not affected, so the barrier may be used in branches that are uniform per
    /// warp. All lanes of the warp must reach the same barrier. Shared-memory writes
    /// made by lanes of the warp before the barrier are visible to all lanes of the
    /// warp after it. Use <see cref="Group.Barrier"/> to synchronize the whole group.
    /// </remarks>
    [WarpIntrinsic]
    public static void Barrier() => throw new InvalidKernelOperationException();

    /// <summary>
    /// Executes a thread barrier in the scope of a warp and returns the number of
    /// lanes for which the predicate evaluated to true.
    /// </summary>
    /// <param name="predicate">The predicate to check.</param>
    /// <returns>
    /// The number of lanes for which the predicate evaluated to true.
    /// </returns>
    /// <remarks>
    /// All lanes of the warp must call this function; other warps of the group are
    /// not affected, as with <see cref="Barrier"/>. Shared-memory writes made by
    /// the lanes before the call are visible to all lanes of the warp after it, and
    /// every lane receives the same result. Lanes that have already returned from
    /// the kernel do not take part, except on OpenCL, where every work-item of the
    /// sub-group must reach the call.
    /// </remarks>
    [WarpIntrinsic]
    public static int BarrierPopCount(bool predicate) =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Executes a thread barrier in the scope of a warp and returns true if the
    /// predicate evaluated to true for all lanes in the warp.
    /// </summary>
    /// <param name="predicate">The predicate to check.</param>
    /// <returns>
    /// True, if the predicate evaluated to true for all lanes in the warp.
    /// </returns>
    /// <remarks>
    /// All lanes of the warp must call this function; other warps of the group are
    /// not affected, as with <see cref="Barrier"/>. Shared-memory writes made by
    /// the lanes before the call are visible to all lanes of the warp after it, and
    /// every lane receives the same result. Lanes that have already returned from
    /// the kernel do not take part, except on OpenCL, where every work-item of the
    /// sub-group must reach the call.
    /// </remarks>
    [WarpIntrinsic]
    public static bool BarrierAnd(bool predicate) =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Executes a thread barrier in the scope of a warp and returns true if the
    /// predicate evaluated to true for any lane in the warp.
    /// </summary>
    /// <param name="predicate">The predicate to check.</param>
    /// <returns>
    /// True, if the predicate evaluated to true for any lane in the warp.
    /// </returns>
    /// <remarks>
    /// All lanes of the warp must call this function; other warps of the group are
    /// not affected, as with <see cref="Barrier"/>. Shared-memory writes made by
    /// the lanes before the call are visible to all lanes of the warp after it, and
    /// every lane receives the same result. Lanes that have already returned from
    /// the kernel do not take part, except on OpenCL, where every work-item of the
    /// sub-group must reach the call.
    /// </remarks>
    [WarpIntrinsic]
    public static bool BarrierOr(bool predicate) =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Shuffle

    /// <summary>
    /// Performs a shuffle operation. It returns the value of the variable
    /// in the context of the specified source lane.
    /// The width of the shuffle operation is the warp size.
    /// </summary>
    /// <typeparam name="T">The value type to shuffle.</typeparam>
    /// <param name="variable">The source variable to shuffle.</param>
    /// <param name="sourceLane">The source lane.</param>
    /// <returns>
    /// The value of the variable in the scope of the desired lane.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Note that all threads in a warp should participate in the shuffle operation.
    /// </para>
    /// <para>
    /// A lane whose <paramref name="sourceLane"/> lies outside the warp, the range
    /// [0, <see cref="Dimension"/> - 1], gets its own value of
    /// <paramref name="variable"/>. This holds on all accelerators for every
    /// <paramref name="sourceLane"/>; source lanes do not wrap around.
    /// </para>
    /// <para>
    /// This covers full warps only. In the last warp of a group whose size is not
    /// a multiple of the warp size, a lane whose source lane lies past the last
    /// thread of the group gets an unspecified value.
    /// </para>
    /// </remarks>
    [WarpIntrinsic]
    public static T Shuffle<T>(T variable, int sourceLane)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Shuffle Down

    /// <summary>
    /// Performs a shuffle operation. It returns the value of the variable
    /// in the context of the lane with the id current lane + delta.
    /// The width of the shuffle operation is the warp size.
    /// </summary>
    /// <typeparam name="T">The value type to shuffle.</typeparam>
    /// <param name="variable">The source variable to shuffle.</param>
    /// <param name="delta">The delta to add to the current lane.</param>
    /// <returns>
    /// The value of the variable in the scope of the desired lane.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Note that all threads in a warp should participate in the shuffle operation.
    /// </para>
    /// <para>
    /// A lane whose source lane, the current lane + <paramref name="delta"/>, lies
    /// outside the warp gets its own value of <paramref name="variable"/>: the
    /// upper <paramref name="delta"/> lanes keep their values, as source lanes do
    /// not wrap around. This holds on all accelerators for a
    /// <paramref name="delta"/> in the range [0, <see cref="Dimension"/> - 1]; the
    /// results of other deltas are unspecified.
    /// </para>
    /// <para>
    /// This covers full warps only. In the last warp of a group whose size is not
    /// a multiple of the warp size, a lane whose source lane lies past the last
    /// thread of the group gets an unspecified value.
    /// </para>
    /// </remarks>
    [WarpIntrinsic]
    public static T ShuffleDown<T>(T variable, int delta) where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Shuffle Up

    /// <summary>
    /// Performs a shuffle operation. It returns the value of the variable
    /// in the context of the lane with the id current lane - delta.
    /// The width of the shuffle operation is the warp size.
    /// </summary>
    /// <typeparam name="T">The value type to shuffle.</typeparam>
    /// <param name="variable">The source variable to shuffle.</param>
    /// <param name="delta">The delta to subtract to the current lane.</param>
    /// <returns>
    /// The value of the variable in the scope of the desired lane.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Note that all threads in a warp should participate in the shuffle operation.
    /// </para>
    /// <para>
    /// A lane whose source lane, the current lane - <paramref name="delta"/>, lies
    /// outside the warp gets its own value of <paramref name="variable"/>: the
    /// lower <paramref name="delta"/> lanes keep their values, as source lanes do
    /// not wrap around. This holds on all accelerators for a
    /// <paramref name="delta"/> in the range [0, <see cref="Dimension"/> - 1]; the
    /// results of other deltas are unspecified.
    /// </para>
    /// <para>
    /// This covers full warps only. In the last warp of a group whose size is not
    /// a multiple of the warp size, a lane whose source lane lies past the last
    /// thread of the group gets an unspecified value.
    /// </para>
    /// </remarks>
    [WarpIntrinsic]
    public static T ShuffleUp<T>(T variable, int delta) where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Shuffle Xor

    /// <summary>
    /// Performs a shuffle operation. It returns the value of the variable
    /// in the context of the lane with the id current lane xor mask.
    /// The width of the shuffle operation is the warp size.
    /// </summary>
    /// <typeparam name="T">The type to shuffle.</typeparam>
    /// <param name="variable">The source variable to shuffle.</param>
    /// <param name="mask">The mask to xor to the current lane.</param>
    /// <returns>
    /// The value of the variable in the scope of the desired lane.
    /// </returns>
    /// <remarks>
    /// <para>
    /// Note that all threads in a warp should participate in the shuffle operation.
    /// </para>
    /// <para>
    /// A lane whose source lane, the current lane xor <paramref name="mask"/>,
    /// lies outside the warp, the range [0, <see cref="Dimension"/> - 1], gets its
    /// own value of <paramref name="variable"/>. This holds on all accelerators
    /// for every <paramref name="mask"/>. For a warp size that is a power of two,
    /// this applies to every lane if <paramref name="mask"/> lies outside
    /// [0, <see cref="Dimension"/> - 1] and to no lane otherwise.
    /// </para>
    /// <para>
    /// This covers full warps only. In the last warp of a group whose size is not
    /// a multiple of the warp size, a lane whose source lane lies past the last
    /// thread of the group gets an unspecified value.
    /// </para>
    /// </remarks>
    [WarpIntrinsic]
    public static T ShuffleXor<T>(T variable, int mask) where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Reduce

    /// <summary>
    /// Performs a warp-wide reduction using the given binary operation.
    /// The result is valid in the first lane only.
    /// </summary>
    /// <typeparam name="T">The value type to reduce.</typeparam>
    /// <param name="value">The value from this lane.</param>
    /// <param name="operation">
    /// The operation, which must return one operation of its two operands: one of
    /// <c>+</c>, <c>*</c>, <c>&amp;</c>, <c>|</c> and <c>^</c>, or <c>Math.Min</c> or
    /// <c>Math.Max</c>, as in
    /// <c>(a, b) =&gt; a + b</c>. A kernel with any other operation does not compile.
    /// </param>
    /// <returns>The reduced value (valid in lane 0).</returns>
    [WarpIntrinsic]
    public static T Reduce<T>(T value, Func<T, T, T> operation)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Performs a warp-wide reduction using the given binary operation.
    /// The result is broadcast to all lanes.
    /// </summary>
    /// <typeparam name="T">The value type to reduce.</typeparam>
    /// <param name="value">The value from this lane.</param>
    /// <param name="operation">
    /// The operation, which must return one operation of its two operands: one of
    /// <c>+</c>, <c>*</c>, <c>&amp;</c>, <c>|</c> and <c>^</c>, or <c>Math.Min</c> or
    /// <c>Math.Max</c>, as in
    /// <c>(a, b) =&gt; a + b</c>. A kernel with any other operation does not compile.
    /// </param>
    /// <returns>The reduced value (available on all lanes).</returns>
    [WarpIntrinsic]
    public static T AllReduce<T>(T value, Func<T, T, T> operation)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Scan

    /// <summary>
    /// Performs a warp-wide inclusive prefix scan using the given binary operation.
    /// </summary>
    /// <typeparam name="T">The value type to scan.</typeparam>
    /// <param name="value">The value from this lane.</param>
    /// <param name="operation">
    /// The operation, which must return one operation of its two operands: one of
    /// <c>+</c>, <c>*</c>, <c>&amp;</c>, <c>|</c> and <c>^</c>, or <c>Math.Min</c> or
    /// <c>Math.Max</c>, as in
    /// <c>(a, b) =&gt; a + b</c>. A kernel with any other operation does not compile.
    /// </param>
    /// <returns>The scanned value for this lane.</returns>
    [WarpIntrinsic]
    public static T InclusiveScan<T>(T value, Func<T, T, T> operation)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    /// <summary>
    /// Performs a warp-wide exclusive prefix scan using the given binary operation.
    /// The first lane receives the identity value.
    /// </summary>
    /// <typeparam name="T">The value type to scan.</typeparam>
    /// <param name="value">The value from this lane.</param>
    /// <param name="identity">
    /// The initial value of the scan, which the scan applies exactly once, usually
    /// the neutral element of the operation: 0 for <c>+</c>, <c>|</c> and <c>^</c>,
    /// 1 for <c>*</c>, all bits set for <c>&amp;</c>, and the largest or smallest
    /// value of the type for a minimum or a maximum.
    /// </param>
    /// <param name="operation">
    /// The operation, which must return one operation of its two operands: one of
    /// <c>+</c>, <c>*</c>, <c>&amp;</c>, <c>|</c> and <c>^</c>, or <c>Math.Min</c> or
    /// <c>Math.Max</c>, as in
    /// <c>(a, b) =&gt; a + b</c>. A kernel with any other operation does not compile.
    /// </param>
    /// <returns>The scanned value for this lane.</returns>
    /// <remarks>
    /// The first lane of the warp receives the identity, and lane <c>i</c> &gt; 0
    /// receives <c>identity op value[0] op ... op value[i - 1]</c>, where
    /// <c>value[j]</c> is the value of lane <c>j</c>: the identity is applied
    /// exactly once, also if it is not the neutral element of the operation, as
    /// the initial value of a CUB warp scan or of <c>std::exclusive_scan</c>.
    /// With the neutral element, a lane receives the combination of the values
    /// alone. Floats may be combined in any order.
    /// </remarks>
    [WarpIntrinsic]
    public static T ExclusiveScan<T>(T value, T identity, Func<T, T, T> operation)
        where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region Broadcast

    /// <summary>
    /// Performs a broadcast operation that broadcasts the given value
    /// from the specified thread to all other threads in the warp.
    /// </summary>
    /// <typeparam name="T">The type to broadcast.</typeparam>
    /// <param name="value">The value to broadcast.</param>
    /// <remarks>
    /// Note that the source lane must be the same for all threads in the warp.
    /// </remarks>
    [WarpIntrinsic]
    public static T Broadcast<T>(T value) where T : unmanaged =>
        throw new InvalidKernelOperationException();

    #endregion

    #region RadixSort

    /// <summary>
    /// Performs a warp-wide radix sort operation.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TRadixSortOperation">
    /// The radix sort operation type.
    /// </typeparam>
    /// <param name="value">The original value in the current lane.</param>
    /// <returns>The sorted value for the current lane.</returns>
    /// <remarks>
    /// A warp that runs fewer lanes than the warp size, such as the last warp of a
    /// group or of an implicitly grouped launch, sorts the values of the lanes that
    /// run, which have to be the first lanes of the warp.
    /// </remarks>
    [WarpIntrinsic]
    public static T RadixSort<T, TRadixSortOperation>(T value)
        where T : unmanaged
        where TRadixSortOperation : struct, IRadixSortOperation<T> =>
        throw new InvalidKernelOperationException();

    #endregion
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupSizeRequest.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Numerics;

namespace ILGPU;

/// <summary>
/// A request for the group size of a launch whose group size the launch chooses
/// (<see cref="KernelConfig.ForThreads(long)"/> or
/// <see cref="KernelConfig.ForGroups(long)"/>). The launch fits it to the loaded
/// kernel: it takes the largest valid size up to the preferred size (or the
/// kernel's automatic size) and the kernel's maximum, and never less than the
/// minimum. The default request (also <c>default(GroupSizeRequest)</c>) is the
/// kernel's automatic size.
/// </summary>
/// <remarks>
/// The launch throws an <see cref="InvalidOperationException"/> before the kernel
/// runs if no valid size lies between the minimum and the kernel's maximum. The
/// default request is always satisfiable.
/// </remarks>
[Serializable]
public readonly record struct GroupSizeRequest
{
    #region Instance

    /// <summary>
    /// The preferred group size, or 0 for the kernel's automatic group size.
    /// </summary>
    private readonly int _preferred;

    /// <summary>
    /// The minimum group size minus 1, so that the default value of this structure
    /// has a minimum of 1.
    /// </summary>
    private readonly int _minimumMinusOne;

    /// <summary>
    /// The multiple the group size must be.
    /// </summary>
    private readonly GroupSizeMultiple _multiple;

    /// <summary>
    /// Constructs the default request (the kernel's automatic group size).
    /// </summary>
    public GroupSizeRequest()
    { }

    /// <summary>
    /// Constructs a new group-size request.
    /// </summary>
    /// <param name="preferred">
    /// The preferred group size, or 0 for the kernel's automatic group size.
    /// </param>
    /// <param name="minimum">
    /// The smallest group size the kernel works with (at least 1).
    /// </param>
    /// <param name="multiple">The multiple the group size must be.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="preferred"/> is negative, <paramref name="minimum"/> is less
    /// than 1, <paramref name="preferred"/> is positive and less than
    /// <paramref name="minimum"/>, or <paramref name="multiple"/> is not defined.
    /// </exception>
    public GroupSizeRequest(
        int preferred,
        int minimum = 1,
        GroupSizeMultiple multiple = GroupSizeMultiple.Any)
    {
        if (preferred < 0)
            throw new ArgumentOutOfRangeException(nameof(preferred), preferred, null);
        if (minimum < 1)
            throw new ArgumentOutOfRangeException(nameof(minimum), minimum, null);
        if (preferred > 0 && preferred < minimum)
            throw new ArgumentOutOfRangeException(nameof(preferred), preferred, null);
        if (multiple is not (GroupSizeMultiple.Any or GroupSizeMultiple.Warp or
            GroupSizeMultiple.PowerOfTwo))
        {
            throw new ArgumentOutOfRangeException(nameof(multiple), multiple, null);
        }
        _preferred = preferred;
        _minimumMinusOne = minimum - 1;
        _multiple = multiple;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Returns the preferred group size, or 0 for the kernel's automatic group size.
    /// </summary>
    public int Preferred => _preferred;

    /// <summary>
    /// Returns the smallest group size the kernel works with; 1 for the default
    /// request.
    /// </summary>
    public int Minimum => _minimumMinusOne + 1;

    /// <summary>
    /// Returns the multiple the group size must be.
    /// </summary>
    public GroupSizeMultiple Multiple => _multiple;

    /// <summary>
    /// Returns true for the default request (the kernel's automatic group size).
    /// </summary>
    public bool IsAutomatic =>
        _preferred == 0 && _minimumMinusOne == 0 && _multiple == GroupSizeMultiple.Any;

    #endregion

    #region Static

    /// <summary>
    /// Requests exactly <paramref name="groupSize"/> threads per group; the launch
    /// throws if the kernel cannot run with it.
    /// </summary>
    /// <param name="groupSize">The group size.</param>
    /// <returns>The group-size request.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="groupSize"/> is less than 1.
    /// </exception>
    public static GroupSizeRequest Exactly(int groupSize) =>
        groupSize < 1
        ? throw new ArgumentOutOfRangeException(nameof(groupSize), groupSize, null)
        : new(groupSize, groupSize);

    /// <summary>
    /// Requests the largest power of two up to <paramref name="preferred"/> (0: the
    /// kernel's automatic size) and the kernel's maximum, and at least
    /// <paramref name="minimum"/>.
    /// </summary>
    /// <param name="preferred">
    /// The preferred group size, or 0 for the kernel's automatic group size.
    /// </param>
    /// <param name="minimum">The smallest group size the kernel works with.</param>
    /// <returns>The group-size request.</returns>
    public static GroupSizeRequest PowerOfTwo(int preferred = 0, int minimum = 1) =>
        new(preferred, minimum, GroupSizeMultiple.PowerOfTwo);

    /// <summary>
    /// Requests the largest multiple of the warp size up to
    /// <paramref name="preferred"/> (0: the kernel's automatic size) and the
    /// kernel's maximum, and at least <paramref name="minimum"/>.
    /// </summary>
    /// <param name="preferred">
    /// The preferred group size, or 0 for the kernel's automatic group size.
    /// </param>
    /// <param name="minimum">The smallest group size the kernel works with.</param>
    /// <returns>The group-size request.</returns>
    public static GroupSizeRequest WarpMultiple(int preferred = 0, int minimum = 1) =>
        new(preferred, minimum, GroupSizeMultiple.Warp);

    #endregion

    #region Methods

    /// <summary>
    /// Fits this request to the limits of a loaded kernel: the largest valid group
    /// size up to the preferred size (or the automatic size), at least the minimum
    /// and at most the maximum.
    /// </summary>
    /// <param name="maxGroupSize">The maximum group size of the kernel.</param>
    /// <param name="autoGroupSize">The automatic group size of the kernel.</param>
    /// <param name="warpSize">The warp size of the accelerator.</param>
    /// <returns>
    /// The group size to launch, or 0 if no valid size lies between the minimum and
    /// the maximum.
    /// </returns>
    internal int Fit(int maxGroupSize, int autoGroupSize, int warpSize)
    {
        if (maxGroupSize < 1)
            return 0;
        int minimum = Minimum;
        int target = _preferred > 0
            ? _preferred
            : autoGroupSize > 0 ? autoGroupSize : maxGroupSize;
        int upper = Math.Min(Math.Max(target, minimum), maxGroupSize);
        int groupSize = GetLargestValid(upper, warpSize);
        if (groupSize >= minimum)
            return groupSize;
        long smallest = GetSmallestValid(minimum, warpSize);
        return smallest <= maxGroupSize ? (int)smallest : 0;
    }

    /// <summary>
    /// Returns the largest valid group size of at most <paramref name="upper"/>, or 0
    /// if there is none.
    /// </summary>
    /// <param name="upper">The upper bound (at least 1).</param>
    /// <param name="warpSize">The warp size of the accelerator.</param>
    private int GetLargestValid(int upper, int warpSize) =>
        _multiple switch
        {
            GroupSizeMultiple.Warp => warpSize > 0 ? upper / warpSize * warpSize : 0,
            GroupSizeMultiple.PowerOfTwo => upper >= 1
                ? 1 << (31 - BitOperations.LeadingZeroCount((uint)upper))
                : 0,
            _ => upper,
        };

    /// <summary>
    /// Returns the smallest valid group size of at least <paramref name="lower"/>,
    /// or <see cref="long.MaxValue"/> if there is none.
    /// </summary>
    /// <param name="lower">The lower bound (at least 1).</param>
    /// <param name="warpSize">The warp size of the accelerator.</param>
    private long GetSmallestValid(int lower, int warpSize) =>
        _multiple switch
        {
            GroupSizeMultiple.Warp => warpSize > 0
                ? ((long)lower + warpSize - 1) / warpSize * warpSize
                : long.MaxValue,
            GroupSizeMultiple.PowerOfTwo =>
                (long)BitOperations.RoundUpToPowerOf2((ulong)lower),
            _ => lower,
        };

    #endregion
}

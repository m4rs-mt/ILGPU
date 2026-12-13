// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: EntryPointLaunch.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using System.Collections.Generic;

namespace ILGPUC.Backends;

/// <summary>
/// Describes how a kernel entry point is launched. The device code generator
/// and the generated launcher both derive the kernel's index parameter, its
/// hidden launch arguments and the launch shape from this, so they always
/// agree.
/// </summary>
/// <param name="IndexDimensions">
/// For implicitly grouped launches the number of index dimensions (1-3). For
/// explicitly grouped launches 1 if the kernel takes a <c>KernelIndex</c>
/// parameter, 0 if it takes no index parameter.
/// </param>
/// <param name="IsGrouped">
/// True if the kernel is launched with an explicit <c>KernelConfig</c>.
/// </param>
/// <param name="IsLong">
/// True for implicitly grouped launches over <c>LongIndex1D</c>,
/// <c>LongIndex2D</c> or <c>LongIndex3D</c> extents.
/// </param>
/// <param name="Uses32BitIndices">
/// True if the kernel is compiled for 32-bit launch indices
/// (<c>--launch-indices 32</c>): every launch runs once, without hidden
/// launch values.
/// </param>
readonly record struct EntryPointLaunch(
    int IndexDimensions,
    bool IsGrouped,
    bool IsLong = false,
    bool Uses32BitIndices = false)
{
    /// <summary>
    /// Returns an implicitly grouped launch with the given dimensions.
    /// </summary>
    /// <param name="dimensions">The number of index dimensions.</param>
    /// <param name="isLong">True if the index has long components.</param>
    public static EntryPointLaunch Implicit(int dimensions, bool isLong = false) =>
        new(dimensions, false, isLong);

    /// <summary>
    /// Returns an explicitly grouped launch.
    /// </summary>
    /// <param name="hasKernelIndex">
    /// True if the kernel takes a <c>KernelIndex</c> parameter.
    /// </param>
    public static EntryPointLaunch Grouped(bool hasKernelIndex) =>
        new(hasKernelIndex ? 1 : 0, true);

    /// <summary>
    /// Returns true if the entry point's first parameter is the thread index.
    /// </summary>
    public bool HasIndexParameter => !IsGrouped || IndexDimensions > 0;

    /// <summary>
    /// Returns true if the first parameter is a <c>KernelIndex</c>.
    /// </summary>
    public bool HasKernelIndex => IsGrouped && IndexDimensions > 0;

    /// <summary>
    /// Returns true for implicitly grouped launches. Their launch rounds the
    /// thread count up to whole groups, so the kernel must skip the threads
    /// beyond the user's extent.
    /// </summary>
    public bool IsImplicit => !IsGrouped;

    /// <summary>
    /// Returns the name of the hidden kernel parameter that carries the
    /// launch extent of the given dimension for implicitly grouped launches.
    /// </summary>
    public static string GetExtentParameterName(int dimension) =>
        $"_ilgpuc_extent{dimension}";

    /// <summary>
    /// The number of hidden launch arguments of implicitly grouped launches: the
    /// extent of every index dimension, followed for 2D and 3D launches by the
    /// division magic of every dimension but the last (see
    /// <see cref="GetDivisorMagicParameterName"/>). 0 for grouped launches.
    /// </summary>
    public int NumLaunchArguments =>
        IsGrouped ? 0
        : IndexDimensions >= 2 ? 2 * IndexDimensions - 1
        : IndexDimensions;

    /// <summary>
    /// Returns the name of the hidden argument that holds the division magic of
    /// the extent of the given dimension. It is the hidden launch argument
    /// following the extents, so that the arguments of all launch emitters stay
    /// <see cref="GetExtentParameterName"/> of consecutive indices.
    /// </summary>
    /// <param name="dimension">The dimension of the divisor.</param>
    public string GetDivisorMagicParameterName(int dimension) =>
        GetExtentParameterName(IndexDimensions + dimension);

    /// <summary>
    /// Returns true if the launch runs a 1-D grid offset by the launch chunk:
    /// all implicitly grouped launches. The kernels of 2D and 3D launches
    /// rebuild the index from the linear one with the extents and their
    /// division magics, in 64 bits for launches of 2^32 threads or more.
    /// </summary>
    public bool IsLinear => IsImplicit;

    /// <summary>
    /// Returns true if the linear thread ids of the launch may exceed the range
    /// of int: long launches, and 2D and 3D launches, whose number of threads is
    /// the product of their dimensions.
    /// </summary>
    public bool HasLongLinearIds => IsImplicit && (IsLong || IndexDimensions > 1);

    /// <summary>
    /// Returns true if the launcher splits the launch into several launches
    /// that each fit the int limits of the launch APIs: all launches. Each
    /// launch passes the index of its first group as the hidden
    /// <see cref="GroupOffsetParameterName"/> argument and the number of
    /// groups of the whole launch as <see cref="GridDimensionParameterName"/>,
    /// from which the kernel computes the 64-bit <c>Grid.Index</c> and
    /// <c>Grid.Dimension</c>. Linear launches also pass the index of their
    /// first thread as <see cref="OffsetParameterName"/>. Launches with
    /// 32-bit indices are never chunked.
    /// </summary>
    public bool IsChunked => !Uses32BitIndices && (IsLinear || IsGrouped);

    /// <summary>
    /// Returns true if the kernel receives the hidden launch extents: chunked
    /// launches, 2D and 3D launches, whose kernel rebuilds the index from the
    /// linear one with the extents and their division magics, and the other
    /// implicitly grouped launches if <paramref name="guardsUnchunked"/> is set.
    /// </summary>
    /// <param name="guardsUnchunked">
    /// True if implicitly grouped launches that are not chunked also receive
    /// their extents, as their launch rounds the threads up to whole groups.
    /// </param>
    public bool PassesExtents(bool guardsUnchunked) =>
        IsImplicit && (IsChunked || guardsUnchunked || IndexDimensions > 1);

    /// <summary>
    /// The name of the hidden kernel parameter that carries the index of the
    /// first thread of a launch chunk of a linear launch (see
    /// <see cref="IsLinear"/>).
    /// </summary>
    public const string OffsetParameterName = "_ilgpuc_offset";

    /// <summary>
    /// The name of the hidden kernel parameter that carries the index of the
    /// first group of a launch chunk (see <see cref="IsChunked"/>).
    /// </summary>
    public const string GroupOffsetParameterName = "_ilgpuc_groupOffset";

    /// <summary>
    /// The name of the hidden kernel parameter that carries the number of
    /// groups of the whole chunked launch (see <see cref="IsChunked"/>).
    /// </summary>
    public const string GridDimensionParameterName = "_ilgpuc_gridDim";

    /// <summary>
    /// Returns the names of the hidden trailing kernel parameters of backends
    /// that compute the index from thread built-ins: the
    /// <see cref="NumLaunchArguments"/> launch extents and division magics of
    /// implicitly grouped launches, the thread offset of linear launches, and
    /// the group offset and grid dimension of chunked launches.
    /// </summary>
    /// <param name="guardsUnchunked">
    /// True if implicitly grouped launches that are not chunked also receive
    /// their extents, as their launch rounds the threads up to whole groups.
    /// </param>
    public IEnumerable<string> GetHiddenParameterNames(bool guardsUnchunked)
    {
        bool passesExtents = PassesExtents(guardsUnchunked);
        for (int i = 0; passesExtents && i < NumLaunchArguments; ++i)
            yield return GetExtentParameterName(i);
        if (IsChunked && IsLinear)
            yield return OffsetParameterName;
        if (IsChunked)
        {
            yield return GroupOffsetParameterName;
            yield return GridDimensionParameterName;
        }
    }

    /// <summary>
    /// Returns the given launch, or derives one from the entry point's first
    /// parameter when none was provided (paths that compile a kernel without
    /// a Roslyn-analyzed launch site).
    /// </summary>
    /// <param name="module">The module whose entry point is launched.</param>
    /// <param name="launch">The launch described by the launch site, if any.</param>
    public static EntryPointLaunch Resolve(Module module, EntryPointLaunch? launch) =>
        (launch ?? Derive(module)) with
        {
            Uses32BitIndices = module.LaunchIndexBits == 32,
        };

    /// <summary>
    /// Derives the launch from the entry point's first parameter.
    /// </summary>
    /// <param name="module">The module whose entry point is launched.</param>
    private static EntryPointLaunch Derive(Module module)
    {
        var entryPoint = module.EntryPoint;
        if (entryPoint is null || entryPoint.NumParameters < 1)
            return Implicit(1);

        // Index types are pure numeric structs; views and user structs that
        // contain views carry pointer/view flags.
        if (entryPoint.Parameters[0].Type is StructureType st
            && !st.HasFlags(TypeFlags.PointerDependent | TypeFlags.ViewDependent))
        {
            return IsKernelIndexShape(st)
                ? Grouped(hasKernelIndex: true)
                : Implicit(st.NumFields, IsLongComponent(st.Fields[0]));
        }
        return Implicit(1, IsLongComponent(entryPoint.Parameters[0].Type));
    }

    /// <summary>
    /// Returns true if the given index component type is a long.
    /// </summary>
    private static bool IsLongComponent(TypeValue type) =>
        type is PrimitiveType { BasicValueType: BasicValueType.Int64 };

    /// <summary>
    /// Matches the flat field layout of <c>ILGPU.KernelIndex</c>:
    /// <c>{i64 GridIndex, i32 GroupIndex}</c>. Multi-dimensional index types
    /// use the same type for all fields.
    /// </summary>
    public static bool IsKernelIndexShape(StructureType st) =>
        st.NumFields == 2
        && st.Fields[0] is PrimitiveType { BasicValueType: BasicValueType.Int64 }
        && st.Fields[1] is PrimitiveType { BasicValueType: BasicValueType.Int32 };
}

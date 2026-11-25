// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CLAcceleratorCapabilities.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using System.Collections.Immutable;

namespace ILGPU.Runtime.OpenCL;

/// <summary>
/// Describes the capabilities of an OpenCL accelerator.
/// </summary>
public record class CLAcceleratorCapabilities : AcceleratorCapabilities
{
    #region Static

    /// <summary>
    /// Extensions required for Float16 support.
    /// </summary>
    internal static readonly ImmutableArray<string> Float16Extensions =
        ImmutableArray.Create("cl_khr_fp16");

    /// <summary>
    /// Extensions required for Float64 support.
    /// </summary>
    internal static readonly ImmutableArray<string> Float64Extensions =
        ImmutableArray.Create("cl_khr_fp64");

    /// <summary>
    /// Extensions required for 64-bit atomics support.
    /// </summary>
    internal static readonly ImmutableArray<string> Int64AtomicsExtensions =
        ImmutableArray.Create(
            "cl_khr_int64_base_atomics",
            "cl_khr_int64_extended_atomics");

    /// <summary>
    /// Extensions required for the Khronos sub-group shuffles.
    /// </summary>
    internal static readonly ImmutableArray<string> SubGroupShuffleExtensions =
        ImmutableArray.Create(
            "cl_khr_subgroup_shuffle",
            "cl_khr_subgroup_shuffle_relative");

    /// <summary>
    /// Extensions required for the Intel sub-group shuffles.
    /// </summary>
    internal static readonly ImmutableArray<string> IntelSubGroupShuffleExtensions =
        ImmutableArray.Create("cl_intel_subgroups");

    private static void CheckFlag(string name, bool device, bool required)
    {
        if (required && !device)
            throw new CapabilityNotSupportedException(
                $"Kernel requires OpenCL capability '{name}' which is not available on " +
                $"this device.");
    }

    #endregion

    #region Properties

    /// <inheritdoc/>
    public override AcceleratorType AcceleratorType => AcceleratorType.OpenCL;

    /// <inheritdoc/>
    public override bool Float16 { get; init; }

    /// <inheritdoc/>
    public override bool Float64 { get; init; }

    /// <inheritdoc/>
    public override bool BFloat16 { get; init; }

    /// <inheritdoc/>
    public override bool FP8 { get; init; }

    /// <inheritdoc/>
    public override bool FP4 { get; init; }

    /// <summary>
    /// Returns the OpenCL C version: for a device, the version it builds kernels
    /// for (<see cref="CLDevice.CLStdVersion"/>), which is not the C version that
    /// <see cref="CLDevice.CVersion"/> reports; for a kernel, the version it was
    /// compiled for, which the device has to support. The default version 0.0
    /// requires no version.
    /// </summary>
    public CLCVersion CVersion { get; init; }

    /// <summary>
    /// Returns true if generic address space is supported.
    /// </summary>
    public bool GenericAddressSpace { get; init; }

    /// <summary>
    /// Returns true if 64-bit atomic operations are supported.
    /// </summary>
    public bool Int64Atomics { get; init; }

    /// <summary>
    /// Returns true if the device runs non-uniform work-groups: a launch whose global
    /// size is no multiple of the work-group size gets a smaller last work-group. True
    /// on every OpenCL 2.x device and on OpenCL 3.0 devices that report
    /// <c>CL_DEVICE_NON_UNIFORM_WORK_GROUP_SUPPORT</c>. Kernels never require it.
    /// </summary>
    public bool NonUniformWorkGroups { get; init; }

    /// <summary>
    /// Returns true if sub-groups are supported.
    /// </summary>
    /// <remarks>
    /// Kernels require them if their generated code uses sub-group functions. This
    /// includes the group reductions, scans, radix sorts and votes of implicitly
    /// grouped kernels, which use the generic lowering with sub-group functions
    /// instead of the native work-group functions (and pin the sub-group size on
    /// the Intel target): a device with the work-group functions but without
    /// sub-groups does not load them.
    /// </remarks>
    public bool SubGroups { get; init; }

    /// <summary>
    /// Returns true if the work-group collective functions are supported, such as
    /// <c>work_group_broadcast</c>, <c>work_group_reduce_add</c> and
    /// <c>work_group_scan_inclusive_min</c>: always in OpenCL C 2.0, optional in
    /// OpenCL C 3.0.
    /// </summary>
    /// <remarks>
    /// Explicitly grouped kernels require them if they use a group broadcast or
    /// a group vote, or if they are compiled for OpenCL C 2.0 or later and use a
    /// group reduction, scan or radix sort of a kind that has a native
    /// work-group function. Devices without them load the fallback variant of
    /// such a kernel instead (see <see cref="CompiledKernel.FallbackVariant"/>),
    /// whose group reductions, scans and radix sorts use sub-group functions and
    /// shared memory, if it has one: kernels with a group broadcast or a group
    /// vote have none, and none are compiled with <c>--fallback-variants
    /// false</c>. Implicitly grouped kernels never require them: their group
    /// broadcasts, votes, reductions, scans and radix sorts are lowered to
    /// sub-group functions and shared memory.
    /// </remarks>
    public bool WorkGroupCollectives { get; init; }

    /// <summary>
    /// Returns true if the Khronos sub-group shuffles are supported: the
    /// <c>sub_group_shuffle</c> and <c>sub_group_shuffle_xor</c> functions of
    /// <c>cl_khr_subgroup_shuffle</c> and the <c>sub_group_shuffle_up</c> and
    /// <c>sub_group_shuffle_down</c> functions of
    /// <c>cl_khr_subgroup_shuffle_relative</c>.
    /// </summary>
    public bool SubGroupShuffles { get; init; }

    /// <summary>
    /// Returns true if the Intel sub-group shuffles are supported: the
    /// <c>intel_sub_group_shuffle</c>, <c>intel_sub_group_shuffle_xor</c>,
    /// <c>intel_sub_group_shuffle_up</c> and <c>intel_sub_group_shuffle_down</c>
    /// functions of <c>cl_intel_subgroups</c>.
    /// </summary>
    public bool IntelSubGroupShuffles { get; init; }

    /// <summary>
    /// Returns the list of OpenCL extensions implied by the active capability flags.
    /// </summary>
    public ImmutableArray<string> Extensions
    {
        get
        {
            var builder = ImmutableArray.CreateBuilder<string>();
            if (Float16)      builder.AddRange(Float16Extensions);
            if (Float64)      builder.AddRange(Float64Extensions);
            if (Int64Atomics) builder.AddRange(Int64AtomicsExtensions);
            if (SubGroupShuffles) builder.AddRange(SubGroupShuffleExtensions);
            if (IntelSubGroupShuffles)
                builder.AddRange(IntelSubGroupShuffleExtensions);
            return builder.ToImmutable();
        }
    }

    #endregion

    #region AcceleratorCapabilities

    /// <inheritdoc/>
    public override int SpecificityOrdinal => 0;

    /// <inheritdoc/>
    public override bool IsCompatible(AcceleratorCapabilities kernelRequirements)
    {
        if (kernelRequirements is not CLAcceleratorCapabilities req)
            return false;
        if (req.CVersion > CVersion) return false;
        if (req.Float16 && !Float16) return false;
        if (req.Float64 && !Float64) return false;
        if (req.GenericAddressSpace && !GenericAddressSpace) return false;
        if (req.Int64Atomics && !Int64Atomics) return false;
        if (req.SubGroups && !SubGroups) return false;
        if (req.WorkGroupCollectives && !WorkGroupCollectives) return false;
        if (req.SubGroupShuffles && !SubGroupShuffles) return false;
        if (req.IntelSubGroupShuffles && !IntelSubGroupShuffles) return false;
        return true;
    }

    /// <inheritdoc/>
    public override void CheckCompatibility(AcceleratorCapabilities kernelRequirements)
    {
        if (kernelRequirements is not CLAcceleratorCapabilities req)
            throw new CapabilityNotSupportedException(
                $"Kernel targets {kernelRequirements.AcceleratorType} but device is OpenCL.");

        if (req.CVersion > CVersion)
            throw new CapabilityNotSupportedException(
                $"Kernel requires OpenCL C {req.CVersion.Major}.{req.CVersion.Minor} " +
                "which is not available on this device (OpenCL C " +
                $"{CVersion.Major}.{CVersion.Minor}).");
        CheckFlag(nameof(Float16),             Float16,             req.Float16);
        CheckFlag(nameof(Float64),             Float64,             req.Float64);
        CheckFlag(nameof(GenericAddressSpace), GenericAddressSpace, req.GenericAddressSpace);
        CheckFlag(nameof(Int64Atomics),        Int64Atomics,        req.Int64Atomics);
        CheckFlag(nameof(SubGroups),           SubGroups,           req.SubGroups);
        CheckFlag(
            nameof(WorkGroupCollectives),
            WorkGroupCollectives,
            req.WorkGroupCollectives);
        CheckFlag(nameof(SubGroupShuffles),    SubGroupShuffles,    req.SubGroupShuffles);
        CheckFlag(
            nameof(IntelSubGroupShuffles),
            IntelSubGroupShuffles,
            req.IntelSubGroupShuffles);
    }

    #endregion
}

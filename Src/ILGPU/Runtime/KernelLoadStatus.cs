// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelLoadStatus.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;

namespace ILGPU.Runtime;

/// <summary>
/// Describes whether an accelerator has loaded a compiled kernel.
/// </summary>
public enum KernelLoadState
{
    /// <summary>
    /// The accelerator has not tried to load the kernel yet, or its last try failed
    /// for a transient reason, such as a lack of device memory. The next launch of
    /// the kernel or <see cref="Accelerator.LoadKernels"/> tries to load it again.
    /// </summary>
    NotLoaded,

    /// <summary>
    /// The kernel is loaded and can be launched.
    /// </summary>
    Loaded,

    /// <summary>
    /// The device cannot run the kernel, for example because it lacks a capability
    /// the kernel requires. Loading the kernel again gives the same result.
    /// </summary>
    Incompatible,

    /// <summary>
    /// Loading the kernel failed, for example because the driver could not build it.
    /// The accelerator does not try to load the kernel again.
    /// </summary>
    Failed,
}

/// <summary>
/// The load status of a compiled kernel on an accelerator.
/// </summary>
/// <param name="KernelName">
/// The name of the kernel (see <see cref="CompiledKernel.DisplayName"/>).
/// </param>
/// <param name="AcceleratorType">The accelerator type of the accelerator.</param>
/// <param name="State">Whether the kernel is loaded.</param>
/// <param name="Reason">
/// Why the kernel is not loaded, if it is <see cref="KernelLoadState.Incompatible"/>
/// or <see cref="KernelLoadState.Failed"/>, or if a try to load it just failed for a
/// transient reason (<see cref="KernelLoadState.NotLoaded"/>).
/// </param>
/// <param name="Exception">
/// The exception thrown while loading the kernel, if any.
/// </param>
public sealed record KernelLoadStatus(
    string KernelName,
    AcceleratorType AcceleratorType,
    KernelLoadState State,
    string? Reason,
    Exception? Exception)
{
    /// <summary>
    /// Returns true if the kernel is loaded and can be launched.
    /// </summary>
    public bool IsLoaded => State == KernelLoadState.Loaded;

    /// <summary>
    /// Returns true if the kernel is optional: the single-warp variant of a kernel
    /// (see <see cref="CompiledKernel.SingleWarpVariant"/>), whose launches run the
    /// kernel itself if the variant cannot be loaded.
    /// <see cref="KernelLoadReport.EnsureAllLoaded"/> does not fail for an optional
    /// kernel that is not loaded.
    /// </summary>
    public bool IsOptional { get; init; }

    /// <summary>
    /// Returns true if the accelerator loaded the fallback variant of the kernel
    /// (see <see cref="CompiledKernel.FallbackVariant"/>) instead of the kernel,
    /// because its device does not provide the capabilities the kernel requires,
    /// and launches of the kernel run the variant.
    /// </summary>
    public bool UsesFallbackVariant { get; init; }
}

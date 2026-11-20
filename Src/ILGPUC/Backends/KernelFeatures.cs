// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelFeatures.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;

namespace ILGPUC.Backends;

/// <summary>
/// The optional device features the generated code of a kernel uses, which the
/// accelerators must provide to build the kernel.
/// </summary>
/// <remarks>
/// The code generator derives them from what it emits (types of the module and
/// the intrinsics of the intrinsic emitter) instead of searching the generated
/// source text, which would match comments and identifiers and miss features
/// that are emitted in other forms.
/// </remarks>
[Flags]
enum KernelFeatures
{
    /// <summary>The kernel uses no optional feature.</summary>
    None = 0,

    /// <summary>The kernel uses 16-bit floating point values.</summary>
    Float16 = 1 << 0,

    /// <summary>The kernel uses 64-bit floating point values.</summary>
    Float64 = 1 << 1,

    /// <summary>The kernel uses 64-bit integer atomics.</summary>
    Int64Atomics = 1 << 2,

    /// <summary>The kernel uses sub-group (warp) functions.</summary>
    SubGroups = 1 << 3,

    /// <summary>
    /// The kernel uses work-group collective functions (broadcasts, reductions and
    /// scans), which OpenCL C 3.0 makes optional.
    /// </summary>
    WorkGroupCollectives = 1 << 4,
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelGrouping.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

namespace ILGPU;

/// <summary>
/// What the grid size of a kernel configuration counts.
/// </summary>
public enum KernelGrouping
{
    /// <summary>
    /// The grid size counts threads (<see cref="KernelConfig.ForThreads(long)"/>):
    /// the launch chooses the group size and rounds the grid up to whole groups
    /// of it. The default of configurations with group size 0.
    /// </summary>
    Threads = 0,

    /// <summary>
    /// The grid size counts groups: <see cref="KernelConfig.ForGroups(long)"/>,
    /// whose group size the launch chooses, and every configuration with an
    /// explicit group size.
    /// </summary>
    Groups = 1,
}

/// <summary>
/// The multiple a requested group size must be.
/// </summary>
public enum GroupSizeMultiple
{
    /// <summary>
    /// Any group size.
    /// </summary>
    Any = 0,

    /// <summary>
    /// A multiple of the accelerator's warp size.
    /// </summary>
    Warp = 1,

    /// <summary>
    /// A power of two.
    /// </summary>
    PowerOfTwo = 2,
}

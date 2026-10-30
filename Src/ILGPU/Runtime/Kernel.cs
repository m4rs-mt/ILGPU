// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2017-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Kernel.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;

namespace ILGPU.Runtime;

/// <summary>
/// Represents the base class for all runtime kernels.
/// </summary>
/// <param name="accelerator">The associated accelerator.</param>
/// <param name="compiledKernel">The source kernel.</param>
public abstract class Kernel(Accelerator accelerator, CompiledKernel compiledKernel) :
    AcceleratorObject(accelerator)
{
    /// <summary>
    /// Returns the underlying compiled kernel.
    /// </summary>
    public CompiledKernel CompiledKernel { get; } = compiledKernel;

    /// <summary>
    /// Returns assigned shared memory mode for kernel dispatch.
    /// </summary>
    public CompiledKernelSharedMemoryMode SharedMemoryMode { get; } =
        compiledKernel.SharedMemoryMode;

    /// <summary>
    /// Returns the maximum number of threads per group this kernel can be launched
    /// with on its accelerator, which is known once the kernel is loaded. It can be
    /// less than the maximum of the accelerator, for example when the kernel uses
    /// many registers or when its shared memory is sized for fewer threads.
    /// </summary>
    public int? MaxNumThreadsPerGroup { get; protected internal set; }

    /// <summary>
    /// Gets or sets the automatic group size.
    /// </summary>
    public int AutoGroupSize { get; protected internal set; }

    /// <summary>
    /// Combines static and dynamic shared memory information into the given kernel
    /// configuration to be used for kernel launch.
    /// </summary>
    /// <param name="config">The kernel configuration to adapt.</param>
    /// <returns>Combined kernel configuration information for launch.</returns>
    /// <exception cref="NotSupportedException">
    /// Will be thrown in case on an unsupported shared memory mode of this kernel.
    /// </exception>
    public KernelConfig GetCombinedSharedMemoryConfig(in KernelConfig config) =>
        SharedMemoryMode switch
        {
            CompiledKernelSharedMemoryMode.Static =>
                config with { SharedMemoryBytes = 0 },
            CompiledKernelSharedMemoryMode.Dynamic => config,
            CompiledKernelSharedMemoryMode.Hybrid => config,
            _ => throw new NotSupportedException()
        };
}

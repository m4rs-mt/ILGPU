// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalCompiledKernel.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;

namespace ILGPU.Runtime.Metal;

/// <summary>
/// Specifies the target OS for Metal compilation.
/// </summary>
public enum MetalTargetOS
{
    /// <summary>macOS target.</summary>
    macOS,

    /// <summary>iOS target.</summary>
    iOS,
}

/// <summary>
/// Specifies the Metal GPU family for capability targeting.
/// </summary>
public enum MetalGPUFamily
{
    /// <summary>Apple GPU family 7 (A14, M1).</summary>
    Apple7,

    /// <summary>Apple GPU family 8 (A15, M2).</summary>
    Apple8,

    /// <summary>Apple GPU family 9 (A17 Pro, M3).</summary>
    Apple9,
}

/// <summary>
/// Represents a compiled Metal kernel with target OS and GPU family metadata.
/// </summary>
public class MetalCompiledKernel(
    Guid guid,
    string kernelName,
    CompiledKernelType kernelType,
    CompiledKernelSharedMemoryMode sharedMemoryMode,
    MetalTargetOS targetOS,
    MetalGPUFamily gpuFamily,
    string? source = null,
    bool fastMath = false,
    bool nullSafeLocals = true,
    bool enableLogging = false) :
    CompiledKernel(guid, kernelName, kernelType, sharedMemoryMode),
    ICompiledKernelKind
{
    /// <summary>
    /// Returns the <see cref="AcceleratorType.Metal"/> accelerator type.
    /// </summary>
    public static AcceleratorType GeneralAcceleratorType => AcceleratorType.Metal;

    /// <summary>
    /// The Metal shader source code.
    /// </summary>
    private readonly string? _source = source;

    /// <summary>
    /// Returns the target OS.
    /// </summary>
    public MetalTargetOS TargetOS { get; } = targetOS;

    /// <summary>
    /// Returns the target GPU family.
    /// </summary>
    public MetalGPUFamily GPUFamily { get; } = gpuFamily;

    /// <summary>
    /// Returns true if source compiled at runtime may use fast math, which
    /// assumes there are no NaNs, infinities or signed zeros.
    /// </summary>
    public bool FastMath { get; } = fastMath;

    /// <summary>
    /// Returns true if the kernel keeps local arrays and the locals it takes the
    /// address of away from address 0, which some devices give to the first
    /// thread-private object of a kernel and which compares equal to null.
    /// </summary>
    public bool NullSafeLocals { get; } = nullSafeLocals;

    /// <summary>
    /// Returns true if the GPU compiler failed with an internal compiler error
    /// on the pipeline of the optimized kernel once and created it without
    /// optimizations, so that later loads of the process, also on other
    /// accelerators, compile it without optimizations right away.
    /// </summary>
    internal bool LoadsUnoptimized { get; set; }

    /// <summary>
    /// Returns true if source compiled at runtime writes device output, which
    /// requires logging to be enabled.
    /// </summary>
    public bool EnableLogging { get; } = enableLogging;

    /// <summary>
    /// Creates a compiled Metal kernel whose source writes no device output,
    /// with the parameters this class had before device output was supported.
    /// </summary>
    /// <param name="guid">The compile-time GUID of the kernel.</param>
    /// <param name="kernelName">The name of the entry point function.</param>
    /// <param name="kernelType">The kernel type.</param>
    /// <param name="sharedMemoryMode">The shared memory mode.</param>
    /// <param name="targetOS">The target OS.</param>
    /// <param name="gpuFamily">The target GPU family.</param>
    /// <param name="source">The Metal shader source code, if any.</param>
    /// <param name="fastMath">
    /// True if source compiled at runtime may use fast math.
    /// </param>
    /// <param name="nullSafeLocals">
    /// True if the kernel keeps its locals away from address 0.
    /// </param>
    public MetalCompiledKernel(
        Guid guid,
        string kernelName,
        CompiledKernelType kernelType,
        CompiledKernelSharedMemoryMode sharedMemoryMode,
        MetalTargetOS targetOS,
        MetalGPUFamily gpuFamily,
        string? source,
        bool fastMath,
        bool nullSafeLocals)
        : this(
            guid,
            kernelName,
            kernelType,
            sharedMemoryMode,
            targetOS,
            gpuFamily,
            source,
            fastMath,
            nullSafeLocals,
            enableLogging: false)
    { }

    /// <inheritdoc/>
    public override AcceleratorCapabilities RequiredCapabilities =>
        MetalAcceleratorCapabilities.FromGPUFamily(GPUFamily);

    /// <inheritdoc/>
    public override string GetSourceAsString() =>
        _source ?? throw new InvalidOperationException(
            "No source available. Use GetCompiledBinary() for pre-compiled kernels.");
}

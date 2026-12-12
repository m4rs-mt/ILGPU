// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlgorithmKernelLimits.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Shared source of the algorithm test programs on Metal. Apple GPUs keep the limit of
// the device for every kernel, so the programs lower the limits of the algorithm
// kernels themselves: a compiled kernel with the id of a generated kernel replaces its
// loaded kernel on the accelerator, and its MaxNumThreadsPerGroup caps the limit and
// the automatic group size of the kernel. Every launch of an algorithm must then fit
// the lowered limit, or PrepareKernelLaunch throws.

using System;
using System.Collections.Generic;
using System.Reflection;
using ILGPU.Runtime;
using ILGPU.Runtime.Metal;

/// <summary>
/// Lowers the group limits of the algorithm kernels of a program on Metal.
/// </summary>
static class AlgorithmKernelLimits
{
    /// <summary>
    /// The prefix of the names of the generated classes of algorithm kernels.
    /// </summary>
    const string Prefix = "InlineKernel_ILGPUAlgorithm_";

    /// <summary>
    /// Loads every generated algorithm kernel of this program again on the given
    /// accelerator, with a limit of at most the given number of threads per group,
    /// and returns the loaded kernels.
    /// </summary>
    /// <param name="accelerator">The Metal accelerator.</param>
    /// <param name="maxGroupSize">The limit of the kernels.</param>
    /// <returns>The loaded kernels.</returns>
    /// <exception cref="InvalidOperationException">
    /// The program has no algorithm kernel.
    /// </exception>
    public static IReadOnlyList<Kernel> Limit(
        MetalAccelerator accelerator,
        int maxGroupSize) =>
        Limit(accelerator, maxGroupSize, Prefix);

    /// <summary>
    /// Loads every generated kernel of this program whose class name starts with the
    /// given prefix again on the given accelerator, with a limit of at most the given
    /// number of threads per group, and returns the loaded kernels.
    /// </summary>
    /// <param name="accelerator">The Metal accelerator.</param>
    /// <param name="maxGroupSize">The limit of the kernels.</param>
    /// <param name="prefix">The prefix of the names of the generated classes.</param>
    /// <returns>The loaded kernels.</returns>
    /// <exception cref="InvalidOperationException">
    /// The program has no such kernel.
    /// </exception>
    public static IReadOnlyList<Kernel> Limit(
        MetalAccelerator accelerator,
        int maxGroupSize,
        string prefix)
    {
        var kernels = new List<Kernel>();
        foreach (var type in typeof(AlgorithmKernelLimits).Assembly.GetTypes())
        {
            if (!type.IsSubclassOf(typeof(MetalCompiledKernel)) ||
                type == typeof(LimitedMetalCompiledKernel) ||
                !type.Name.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }
            var instance = (MetalCompiledKernel?)(
                type.GetField("Instance", BindingFlags.Public | BindingFlags.NonPublic |
                    BindingFlags.Static)?.GetValue(null) ??
                type.GetProperty("Instance", BindingFlags.Public |
                    BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null));
            if (instance is null)
                continue;
            kernels.Add(accelerator.LoadCompiledKernel(
                new LimitedMetalCompiledKernel(instance, maxGroupSize)));
        }
        if (kernels.Count == 0)
            throw new InvalidOperationException($"The program has no kernel {prefix}");
        return kernels;
    }

    /// <summary>
    /// Returns the source of the given kernel, or null if it embeds a binary.
    /// </summary>
    public static string? GetSource(MetalCompiledKernel kernel)
    {
        try
        {
            return kernel.GetSourceAsString();
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// A generated Metal kernel with a lower limit of threads per group.
/// </summary>
sealed class LimitedMetalCompiledKernel(MetalCompiledKernel original, int limit) :
    MetalCompiledKernel(
        original.Guid,
        original.KernelName,
        original.KernelType,
        original.SharedMemoryMode,
        original.TargetOS,
        original.GPUFamily,
        AlgorithmKernelLimits.GetSource(original),
        original.FastMath,
        original.NullSafeLocals,
        original.EnableLogging)
{
    /// <inheritdoc/>
    public override string DisplayName => original.DisplayName;

    /// <inheritdoc/>
    public override int? MaxNumThreadsPerGroup =>
        Math.Min(original.MaxNumThreadsPerGroup ?? limit, limit);

    /// <inheritdoc/>
    public override int? LargeParameterBytes => original.LargeParameterBytes;

    /// <inheritdoc/>
    public override CompiledKernel? SingleWarpVariant => original.SingleWarpVariant;

    /// <inheritdoc/>
    public override int? SingleWarpGroupSize => original.SingleWarpGroupSize;

    /// <inheritdoc/>
    public override CompiledKernel? FallbackVariant => original.FallbackVariant;

    /// <inheritdoc/>
    public override ReadOnlyMemory<byte> GetCompiledBinary() =>
        original.GetCompiledBinary();

    /// <inheritdoc/>
    public override ReadOnlyMemory<byte> GetCompiledBinaryOrDefault() =>
        original.GetCompiledBinaryOrDefault();
}

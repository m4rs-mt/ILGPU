// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalBackend.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Runtime.Metal;
using ILGPUC.Compilers;
using ILGPUC.IR.Transformations;
using System.Threading;
using System.Threading.Tasks;

namespace ILGPUC.Backends.Metal;

/// <summary>
/// Represents an ILGPU backend for Metal.
/// </summary>
/// <param name="targetOS">The target platform (macOS or iOS).</param>
/// <param name="gpuFamily">The target GPU family.</param>
sealed class MetalBackend(MetalTargetOS targetOS, MetalGPUFamily gpuFamily) :
    Backend(
        BackendType.Metal,
        AcceleratorType.Metal,
        MetalAcceleratorCapabilities.FromGPUFamily(gpuFamily))
{
    /// <summary>
    /// Returns the underlying language configuration.
    /// </summary>
    public override LanguageConfiguration LanguageConfiguration { get; } =
        new MetalLanguageConfiguration();

    /// <inheritdoc/>
    public override LauncherEmitter CreateLauncherEmitter() =>
        new MetalLauncherEmitter();

    /// <summary>
    /// Returns the warp size (SIMD width) for Metal. Apple Silicon GPUs
    /// always use a thread execution width of 32.
    /// </summary>
    public override int? CurrentWarpSize => 32;

    /// <inheritdoc/>
    public override CompiledKernelEmitter CreateCompiledKernelEmitter() =>
        new MetalCompiledKernelEmitter(targetOS, gpuFamily);

    /// <inheritdoc/>
    /// <remarks>
    /// Apple GPUs flush float denormals to zero in every math mode: the Metal
    /// compiler marks every library with <c>air.compile.denorms_disable</c> and
    /// has no option to keep them (measured on an Apple M4 Max).
    /// The ballot ranks are SIMD-group prefix sums and sums of 0 or 1
    /// (<c>simd_prefix_exclusive_sum</c>, <c>simd_sum</c>).
    /// Implicitly grouped launches dispatch exactly their extent
    /// (<c>dispatchThreads</c>), and <c>[[threads_per_threadgroup]]</c> is the
    /// size of the last, smaller threadgroup, so the group thread count is
    /// exact.
    /// </remarks>
    protected override ArchitectureSpecification GetArchitectureSpecification() =>
        new(
            Capabilities,
            CurrentWarpSize,
            new(0, 0),
            SupportsViews: false,
            MaxNumThreadsPerGroup: MaxNumGPUThreadsPerGroup,
            // Apple GPUs provide 32 KB of threadgroup memory
            MaxStaticSharedMemoryBytes: 32 * 1024,
            // The tables of static arrays have no fallback: Metal has no program-scope
            // device variables, and program-scope constant data has no limit that the
            // Metal Shading Language or the compiler enforces (the Metal compiler
            // builds a library with a program-scope constant table of 8 MB). The
            // constant address space is also the only place the tables can go
            MaxConstantMemoryBytes: null,
            AlwaysFlushesToZero: true,
            GroupFeatures: GroupCollectiveFeatures.BallotRank)
        {
            ExactGroupThreadCount = true,
        };

    /// <inheritdoc/>
    public override async Task<CompilationResult?> CompileSourceAsync<TManager>(
        CodeGenerationResult source,
        TManager manager,
        CompilationProperties properties,
        CancellationToken ct = default)
    {
        return await manager.CompileAsync(new CompileRequest
        {
            SourceCode = source.SourceCode,
            Target = CompilationTarget.Metal,
            OutputType = OutputType.Binary,
            OptimizationLevel = GetNativeOptLevel(properties.OptimizationLevel),
            // The Metal compiler enables fast math by default, which assumes
            // no NaNs, infinities or signed zeros (folding e.g. x != x to
            // false). Only the fast math modes opt into it. Without logging,
            // the compiler drops all device output.
            ExtraFlags = (properties.MathMode == MathMode.Default
                ? "-fno-fast-math"
                : "-ffast-math") +
                GetFusionFlag(properties, " -ffp-contract=off") +
                (source.UsesDeviceOutput ? " -fmetal-enable-logging" : string.Empty),
        }, ct).ConfigureAwait(false);
    }
}

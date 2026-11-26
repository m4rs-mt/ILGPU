// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CUDABackend.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPUC.Compilers;
using ILGPUC.IR.Transformations;
using System.Threading;
using System.Threading.Tasks;

namespace ILGPUC.Backends.Cuda;

/// <summary>
/// Represents a general ILGPU backend.
/// </summary>
/// <remarks>
/// Constructs a new generic backend.
/// </remarks>
/// <param name="arch">The Cuda architecture.</param>
/// <param name="isa">The Cuda ISA.</param>
sealed class CudaBackend(AcceleratorArchitecture arch, CudaInstructionSet isa) :
    Backend(
        BackendType.Cuda,
        AcceleratorType.Cuda,
        CudaAcceleratorCapabilities.FromArchitecture(arch))
{
    /// <summary>
    /// Returns the current warp size (if available).
    /// </summary>
    public override int? CurrentWarpSize => 32;

    /// <summary>
    /// Returns the underlying language configuration.
    /// </summary>
    public override LanguageConfiguration LanguageConfiguration { get; } =
        new CudaLanguageConfiguration();

    /// <inheritdoc/>
    public override LauncherEmitter CreateLauncherEmitter() =>
        new CudaLauncherEmitter();

    /// <inheritdoc/>
    public override CompiledKernelEmitter CreateCompiledKernelEmitter() =>
        new CudaCompiledKernelEmitter(arch, isa);

    /// <inheritdoc/>
    /// <remarks>
    /// The fast math of nvcc flushes denormals to zero (see
    /// <see cref="GetMathFlags(CompilationProperties)"/>).
    /// Every architecture has warp ballots; <c>__reduce_*_sync</c> needs sm_80.
    /// </remarks>
    protected override ArchitectureSpecification GetArchitectureSpecification() =>
        new(
            Capabilities,
            CurrentWarpSize,
            arch,
            SupportsViews: false,
            MaxNumThreadsPerGroup: MaxNumGPUThreadsPerGroup,
            // CUDA allows 48 KB of static shared memory in a group
            MaxStaticSharedMemoryBytes: 48 * 1024,
            // CUDA has 64 KB of constant memory for the variables of a module
            MaxConstantMemoryBytes: 64 * 1024,
            FastMathFlushesToZero: true,
            GroupFeatures: GroupCollectiveFeatures.BallotRank |
                (arch.Major >= 8
                    ? GroupCollectiveFeatures.WarpReduceSync
                    : GroupCollectiveFeatures.None));

    /// <inheritdoc/>
    public override async Task<CompilationResult?> CompileSourceAsync<TManager>(
        CodeGenerationResult source,
        TManager manager,
        CompilationProperties properties,
        CancellationToken ct = default)
    {
        // Build a PTX-only fatbin keyed to the configured virtual
        // architecture. The CUDA driver JITs PTX at module-load time, so
        // the resulting binary loads on any device with a compute
        // capability >= the requested virtual architecture (matching what
        // the runtime kernel-loading path expects). Without an explicit
        // -gencode flag nvcc defaults to a SASS-only cubin for a fixed
        // architecture that refuses to load on newer hardware.
        var computeTag = $"compute_{arch.Major}{arch.Minor}";
        var archFlags = $"-gencode=arch={computeTag},code={computeTag}";
        return await manager.CompileAsync(new CompileRequest
        {
            SourceCode = source.SourceCode,
            Target = CompilationTarget.Cuda,
            OutputType = OutputType.Binary,
            OptimizationLevel = GetNativeOptLevel(properties.OptimizationLevel),
            ExtraFlags = archFlags + GetMathFlags(properties),
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the nvcc flags of the math mode, flushing denormals to zero and
    /// the fusion mode.
    /// </summary>
    /// <remarks>
    /// Both fast math modes select the fast math of nvcc, which approximates
    /// single-precision divisions, square roots and math functions (like
    /// <c>__sinf</c> for <c>sinf</c>) and flushes their denormals to zero, as
    /// the Metal backend selects the fast math of the Metal compiler.
    /// <c>--use_fast_math</c> also implies <c>--fmad=true</c>, so that
    /// <c>--fmad=false</c> follows it to keep fusion off if requested.
    /// </remarks>
    /// <param name="properties">The compilation properties.</param>
    /// <returns>The flags, each with a leading space.</returns>
    private static string GetMathFlags(CompilationProperties properties)
    {
        string mathFlags = properties.MathMode != MathMode.Default
            ? " --use_fast_math"
            : properties.EnableMathFlushToZero
                ? " --ftz=true"
                : string.Empty;
        return mathFlags + GetFusionFlag(properties, " --fmad=false");
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ROCmBackend.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Runtime.ROCm;
using ILGPU.Util;
using ILGPUC.Compilers;
using ILGPUC.IR.Transformations;
using System.Threading;
using System.Threading.Tasks;

namespace ILGPUC.Backends.ROCm;

/// <summary>
/// Represents an ILGPU backend for HIP/ROCm.
/// </summary>
/// <remarks>
/// Constructs a new generic backend.
/// </remarks>
/// <param name="arch">The ROCm architecture.</param>
sealed class ROCmBackend(string arch) :
    Backend(
        BackendType.ROCm,
        AcceleratorType.ROCm,
        ROCmAcceleratorCapabilities.FromArchitectureString(arch))
{
    /// <summary>
    /// Returns the current warp size (if available).
    /// </summary>
    public override int? CurrentWarpSize =>
        Capabilities.AsNotNullCast<ROCmAcceleratorCapabilities>().WavefrontSize;

    /// <summary>
    /// Returns the underlying language configuration.
    /// </summary>
    public override LanguageConfiguration LanguageConfiguration { get; } =
        new ROCmLanguageConfiguration();

    /// <inheritdoc/>
    public override LauncherEmitter CreateLauncherEmitter() =>
        new ROCmLauncherEmitter();

    /// <inheritdoc/>
    public override CompiledKernelEmitter CreateCompiledKernelEmitter() =>
        new ROCmCompiledKernelEmitter(arch);

    /// <inheritdoc/>
    /// <remarks>
    /// The fast math modes flush denormals to zero (see
    /// <see cref="GetMathFlags(CompilationProperties)"/>).
    /// The wavefront reductions and scans of the device library (ockl) select
    /// their DPP form by the ISA version of the target.
    /// </remarks>
    protected override ArchitectureSpecification GetArchitectureSpecification() =>
        new(
            Capabilities,
            CurrentWarpSize,
            new(0, 0),
            SupportsViews: false,
            MaxNumThreadsPerGroup: MaxNumGPUThreadsPerGroup,
            // AMD GPUs provide 64 KB of local data share per group
            MaxStaticSharedMemoryBytes: 64 * 1024,
            // HIP has 64 KB of constant memory for the variables of a module
            MaxConstantMemoryBytes: 64 * 1024,
            FastMathFlushesToZero: true,
            GroupFeatures: GroupCollectiveFeatures.BallotRank |
                GroupCollectiveFeatures.WaveReduceDpp);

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
            Target = CompilationTarget.Hip,
            OutputType = OutputType.Binary,
            OptimizationLevel = GetNativeOptLevel(properties.OptimizationLevel),
            // AMD GPUs have no PTX-style JIT fallback: the code object must
            // be built for the exact gfx target it will run on.
            ExtraFlags = $"--offload-arch={arch}" + GetMathFlags(properties) +
                GetSignedOverflowFlag(properties, " -fwrapv"),
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Returns the hipcc flags of the math mode, flushing denormals to zero and
    /// the fusion mode.
    /// </summary>
    /// <remarks>
    /// Both fast math modes select the fast math of hipcc, which approximates
    /// divisions, square roots and math functions but keeps denormals, so that
    /// they also flush denormals to zero with its own flag, as the fast math
    /// modes do on CUDA. <c>-ffast-math</c> also implies
    /// <c>-ffp-contract=fast</c>, so that <c>-ffp-contract=off</c> follows it to
    /// keep fusion off if requested.
    /// </remarks>
    /// <param name="properties">The compilation properties.</param>
    /// <returns>The flags, each with a leading space.</returns>
    private static string GetMathFlags(CompilationProperties properties)
    {
        bool fast = properties.MathMode != MathMode.Default;
        return (fast ? " -ffast-math" : string.Empty) +
            (fast || properties.EnableMathFlushToZero
                ? " -fgpu-flush-denormals-to-zero"
                : string.Empty) +
            GetFusionFlag(properties, " -ffp-contract=off");
    }
}

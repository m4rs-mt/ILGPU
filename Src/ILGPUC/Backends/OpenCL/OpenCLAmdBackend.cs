// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLAmdBackend.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Compilers;
using System.Threading;
using System.Threading.Tasks;

namespace ILGPUC.Backends.OpenCL;

#pragma warning disable CS9107

/// <summary>
/// OpenCL backend variant that compiles generated OpenCL C source to SPIR-V via
/// <c>clang -target spirv64-unknown-unknown</c>, for AMD GPUs that run OpenCL
/// kernels in wavefronts of the given size.
/// </summary>
/// <remarks>
/// AMD OpenCL drivers pick the wavefront size per device, not per kernel: GCN and
/// CDNA GPUs run wavefronts of 64 work-items, RDNA GPUs wavefronts of 32 by
/// default. The accelerator rejects kernels of the other size when it loads them.
/// Neither size has been run on AMD hardware.
/// </remarks>
/// <param name="clcMajor">The major OpenCL C version.</param>
/// <param name="clcMinor">The minor OpenCL C version.</param>
/// <param name="wavefrontSize">The wavefront size the kernels are compiled for.</param>
sealed class OpenCLAmdBackend(int clcMajor, int clcMinor, int wavefrontSize) :
    OpenCLBackend(clcMajor, clcMinor, CLVendor.Amd, warpSize: wavefrontSize)
{
    /// <inheritdoc/>
    public override CompiledKernelEmitter CreateCompiledKernelEmitter() =>
        new OpenCLCompiledKernelEmitter(
            clcMajor,
            clcMinor,
            Vendor,
            CurrentWarpSize,
            KernelEmbedMode.Binary);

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
            Target = CompilationTarget.OpenCLAmd,
            OutputType = OutputType.SpirV,
            OptimizationLevel = GetNativeOptLevel(properties.OptimizationLevel),
            ExtraFlags = GetMathOptions(properties),
        }, ct).ConfigureAwait(false);
    }
}

#pragma warning restore CS9107

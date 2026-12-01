// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ROCmLanguageConfiguration.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPUC.Backends.Cuda;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.Util;
using System.Collections.Generic;

namespace ILGPUC.Backends.ROCm;

/// <summary>
/// HIP-specific language configuration for AMD ROCm.
/// HIP (Heterogeneous-Compute Interface for Portability) is AMD's CUDA-compatible
/// API that allows portable GPU programming across NVIDIA and AMD hardware.
/// Most syntax and semantics are identical to CUDA, with minor differences in
/// built-in variable names (e.g., hipThreadIdx_x vs threadIdx.x).
/// </summary>
/// <remarks>
/// HIP uses the same keywords and address space qualifiers as CUDA:
/// - __global__ for kernel functions
/// - __shared__ for shared memory
/// - __device__ and __host__ function qualifiers
/// - Same atomic operations and synchronization primitives
///
/// Key differences from CUDA:
/// - Thread index built-ins use "hip" prefix: hipThreadIdx_x, hipBlockIdx_x, etc.
/// - Some ROCm-specific optimizations and intrinsics available
/// - Different runtime API (hipMalloc vs cudaMalloc, etc.) but kernel code is nearly
/// identical
/// </remarks>
sealed class ROCmLanguageConfiguration : CudaLanguageConfiguration
{
    /// <inheritdoc/>
    /// <remarks>
    /// HIP uses CUDA-compatible address space keywords.
    /// </remarks>
    public override string GetAddressSpaceKeyword(MemoryAddressSpace addressSpace) =>
        base.GetAddressSpaceKeyword(addressSpace);

    /// <inheritdoc/>
    /// <remarks>
    /// HIP uses the same primitive type names as CUDA.
    /// </remarks>
    public override string GetPrimitiveTypeName(BasicValueType basicType) =>
        base.GetPrimitiveTypeName(basicType);

    /// <inheritdoc/>
    /// <remarks>
    /// HIP documents no limit of the parameters of a kernel, and AMD devices
    /// accept larger kernel argument segments than CUDA devices, so kernels
    /// with more than 4 KB of parameters only cause a warning, like the
    /// parameters of OpenCL kernels beyond what every device supports.
    /// </remarks>
    public override KernelParameterLimit? ParameterLimit =>
        new(
            int.MaxValue,
            4096,
            CountsBuffers: false,
            PortableDetail: ErrorMessages.KernelDiagnosticParameterSizeROCm);

    /// <inheritdoc/>
    /// <remarks>
    /// HIP supports the same features as CUDA, except for the functions of the CUDA
    /// math API that <c>CudaLibDevice</c> calls.
    /// </remarks>
    public override bool SupportsFeature(LanguageFeature feature) =>
        feature != LanguageFeature.ExternalFunctions &&
        base.SupportsFeature(feature);

    /// <inheritdoc/>
    /// <remarks>
    /// The <c>hipcc</c> wrapper auto-includes <c>hip_runtime.h</c>, but
    /// the header is requested explicitly so the source also compiles with
    /// a plain <c>clang++ -x hip</c>. Without it, none of HIP's
    /// kernel-side identifiers are declared (<c>__global__</c>'s macro
    /// expansion needs <c>hipLaunchKernel</c>, plus <c>hipThreadIdx_x</c>,
    /// <c>hipBlockIdx_x</c>, <c>hipBlockDim_x</c>, <c>hipGridDim_x</c>,
    /// <c>warpSize</c>, <c>__syncthreads</c>, <c>__lane_id</c>,
    /// <c>atomicAdd</c>, etc.) and every kernel fails to compile.
    /// </remarks>
    public override IEnumerable<string> GetHeaderIncludes()
    {
        yield return "#include <hip/hip_runtime.h>";
        // __half and its conversions; hip_runtime.h does not include it.
        yield return "#include <hip/hip_fp16.h>";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Declares the wavefront reductions and scans of the device library
    /// (ockl) that the module uses: the HIP headers declare only some of the
    /// reductions, and none of the scans.
    /// </remarks>
    public override IEnumerable<string> GetPragmas(Module module)
    {
        var declarations = new SortedSet<string>(System.StringComparer.Ordinal);
        void Declare((string Name, string TypeName) function, string parameters) =>
            declarations.Add(
                $"extern \"C\" __device__ {function.TypeName} {function.Name}(" +
                $"{function.TypeName}{parameters});");

        foreach (var method in module.Methods)
        {
            method.ForEachValue<WarpReduce>(reduce => Declare(
                ROCmIntrinsicEmitter.GetWaveFunction(
                    "wfred",
                    reduce.IntrinsicOp!.Value,
                    reduce.BasicValueType.GetArithmeticBasicValueType(
                        reduce.IsUnsigned)),
                string.Empty));
            method.ForEachValue<WarpScan>(scan => Declare(
                ROCmIntrinsicEmitter.GetWaveFunction(
                    "wfscan",
                    scan.IntrinsicOp!.Value,
                    scan.BasicValueType.GetArithmeticBasicValueType(
                        scan.IsUnsigned)),
                ", bool"));
        }
        return declarations;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Returns a HIP-specific intrinsic emitter that handles the differences
    /// in thread/block index syntax (hipThreadIdx_x vs threadIdx.x) while
    /// maintaining CUDA compatibility for all other intrinsics.
    /// </remarks>
    public override IntrinsicEmitter CreateIntrinsicEmitter() =>
        new ROCmIntrinsicEmitter();

    /// <inheritdoc/>
    /// <remarks>
    /// The launcher rejects implicitly grouped launches whose 1D grid has more
    /// than <see cref="uint.MaxValue"/> work-items.
    /// </remarks>
    protected override bool HasWideLinearGrid => false;

    /// <inheritdoc/>
    /// <remarks>
    /// hipcc receives <c>-fwrapv</c> instead, which covers every ROCm kernel:
    /// the ROCm runtime loads code objects only and never compiles the
    /// embedded source.
    /// </remarks>
    public override bool WrapsSignedArithmeticThroughUnsignedTypes => false;

    /// <inheritdoc/>
    /// <remarks>HIP exposes block index built-ins as
    /// <c>hipBlockIdx_x</c> / <c>hipBlockIdx_y</c> / <c>hipBlockIdx_z</c>
    /// rather than the CUDA member-access form <c>blockIdx.x</c>.</remarks>
    protected override string GetBlockIndexExpr(char axis) =>
        $"hipBlockIdx_{axis}";

    /// <inheritdoc/>
    /// <remarks>HIP exposes block dimension built-ins as
    /// <c>hipBlockDim_x</c> / <c>hipBlockDim_y</c> / <c>hipBlockDim_z</c>.
    /// </remarks>
    protected override string GetBlockDimExpr(char axis) =>
        $"hipBlockDim_{axis}";

    /// <inheritdoc/>
    /// <remarks>HIP exposes thread-within-block built-ins as
    /// <c>hipThreadIdx_x</c> / <c>hipThreadIdx_y</c> / <c>hipThreadIdx_z</c>.
    /// </remarks>
    protected override string GetThreadIndexExpr(char axis) =>
        $"hipThreadIdx_{axis}";
}

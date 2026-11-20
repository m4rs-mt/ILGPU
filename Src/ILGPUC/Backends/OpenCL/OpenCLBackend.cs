// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLBackend.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using ILGPUC.IR.Transformations;
using System.Collections.Generic;

namespace ILGPUC.Backends.OpenCL;

/// <summary>
/// Represents an ILGPU backend for OpenCL.
/// </summary>
class OpenCLBackend(
    int clcMajor,
    int clcMinor,
    CLVendor vendor = CLVendor.Intel,
    int? warpSize = null) :
    Backend(BackendType.OpenCL, AcceleratorType.OpenCL, new CLAcceleratorCapabilities())
{
    /// <summary>
    /// Returns the warp size (sub_group_size) for this OpenCL target.
    /// </summary>
    public override int? CurrentWarpSize => warpSize;

    /// <summary>
    /// Returns the underlying language configuration.
    /// </summary>
    public override LanguageConfiguration LanguageConfiguration { get; } =
        new CLLanguageConfiguration(vendor, new CLCVersion(clcMajor, clcMinor));

    /// <inheritdoc/>
    public override LauncherEmitter CreateLauncherEmitter() =>
        new OpenCLLauncherEmitter();

    /// <inheritdoc/>
    public override CompiledKernelEmitter CreateCompiledKernelEmitter() =>
        new OpenCLCompiledKernelEmitter(clcMajor, clcMinor);

    /// <inheritdoc/>
    /// <remarks>
    /// OpenCL C 2.0 has the work-group reductions and scans; OpenCL C 3.0 makes
    /// them optional, so kernels that use them require
    /// <see cref="CLAcceleratorCapabilities.WorkGroupCollectives"/> (see
    /// <see cref="OpenCLCompiledKernelEmitter"/>).
    /// </remarks>
    protected override ArchitectureSpecification GetArchitectureSpecification() =>
        new(
            Capabilities,
            CurrentWarpSize,
            new(0, 0),
            SupportsViews: false,
            MaxNumThreadsPerGroup: MaxNumGPUThreadsPerGroup,
            // The size of local memory depends on the device (and is not known
            // when compiling), so that no static limit is checked
            MaxStaticSharedMemoryBytes: null,
            // OpenCL guarantees 64 KB for the constant buffers of a kernel
            MaxConstantMemoryBytes: 64 * 1024,
            // Arrays in the global address space at program scope need OpenCL C 2.x;
            // C 1.x does not have them and C 3.0 makes them an optional feature
            SupportsProgramScopeGlobals: clcMajor == 2,
            GroupFeatures: clcMajor >= 2
                ? GroupCollectiveFeatures.WorkGroupReduce |
                    GroupCollectiveFeatures.WorkGroupScan
                : GroupCollectiveFeatures.None);

    /// <summary>
    /// Returns the OpenCL build options of the math mode, flushing denormals to
    /// zero and the fusion of multiplications and additions, which both the
    /// offline compilers and the runtime compilation of a kernel receive.
    /// </summary>
    /// <remarks>
    /// Both fast math modes select <c>-cl-fast-relaxed-math</c>, which does
    /// not imply <c>-cl-denorms-are-zero</c>, so that flushing denormals to
    /// zero has its own option in every math mode. <c>-cl-fast-relaxed-math</c>
    /// implies <c>-cl-mad-enable</c>, which allows the compiler to fuse
    /// multiplications and additions, so that the fast math modes with fusion
    /// turned off pass its other parts, <c>-cl-no-signed-zeros</c> and
    /// <c>-cl-finite-math-only</c>, instead. OpenCL C has no pragma for either
    /// of them, so the generated source stays the same.
    /// </remarks>
    /// <param name="mathMode">The math mode.</param>
    /// <param name="flushToZero">True if denormals should be flushed to zero.</param>
    /// <param name="fusedMultiplyAddMode">
    /// Whether multiplications and additions may be fused.
    /// </param>
    /// <returns>The options, or null if there are none.</returns>
    internal static string? GetMathOptions(
        MathMode mathMode,
        bool flushToZero,
        FusedMultiplyAddMode fusedMultiplyAddMode)
    {
        var options = new List<string>();
        if (mathMode != MathMode.Default)
        {
            if (fusedMultiplyAddMode == FusedMultiplyAddMode.Off)
            {
                options.Add("-cl-no-signed-zeros");
                options.Add("-cl-finite-math-only");
            }
            else
            {
                options.Add("-cl-fast-relaxed-math");
            }
        }
        if (flushToZero)
            options.Add("-cl-denorms-are-zero");
        return options.Count > 0 ? string.Join(' ', options) : null;
    }

    /// <summary>
    /// Returns the OpenCL build options of the given compilation properties.
    /// </summary>
    /// <param name="properties">The compilation properties.</param>
    /// <returns>The options, or null if there are none.</returns>
    protected static string? GetMathOptions(CompilationProperties properties) =>
        GetMathOptions(
            properties.MathMode,
            properties.EnableMathFlushToZero,
            properties.FusedMultiplyAddMode);
}

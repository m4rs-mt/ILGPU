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
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.Transformations;
using System.Collections.Generic;
using System;
using System.Text.RegularExpressions;

namespace ILGPUC.Backends.OpenCL;

/// <summary>
/// Represents an ILGPU backend for OpenCL.
/// </summary>
/// <remarks>
/// Without a warp size (the generic target), the sub-group size is the one the
/// driver picks at run time. With a warp size (the Intel and AMD targets), the
/// compiler folds the warp dimension and sizes the shared memory of the group
/// collectives for it: the sub-group size is then a requirement that the Intel
/// target requests from the compiler and that the accelerator checks when it loads
/// the kernel.
/// </remarks>
partial class OpenCLBackend(
    int clcMajor,
    int clcMinor,
    CLVendor vendor = CLVendor.Intel,
    int? warpSize = null) :
    Backend(BackendType.OpenCL, AcceleratorType.OpenCL, new CLAcceleratorCapabilities())
{
    /// <summary>
    /// The smallest sub-group size that kernels of the generic target support:
    /// the smallest sub-group size of Intel GPUs. The accelerator rejects kernels
    /// using sub-groups on devices that run them in smaller sub-groups.
    /// </summary>
    public const int MinUnknownSubGroupSize = 8;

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
        new OpenCLCompiledKernelEmitter(clcMajor, clcMinor, CurrentWarpSize);

    /// <inheritdoc/>
    /// <remarks>
    /// An Intel kernel using sub-groups requires the sub-group size it was compiled
    /// for (<c>cl_intel_required_subgroup_size</c>), as the Intel compilers would
    /// otherwise pick a sub-group size per kernel. Kernels without sub-group
    /// functions do not depend on the sub-group size and keep the choice.
    /// </remarks>
    protected override CodeGenerationResult GenerateCode(
        Module module,
        EntryPointLaunch launch)
    {
        var result = base.GenerateCode(module, launch);
        var codeVendor = ((CLLanguageConfiguration)LanguageConfiguration).Vendor;
        if (codeVendor != CLVendor.Intel
            || CurrentWarpSize is not int subGroupSize
            || !result.RequiredFeatures.HasFlag(KernelFeatures.SubGroups))
        {
            return result;
        }

        // The entry point is the only function emitted with the kernel qualifier
        var newLine = Environment.NewLine;
        var attribute =
            "#ifdef cl_intel_required_subgroup_size" + newLine +
            $"__attribute__((intel_reqd_sub_group_size({subGroupSize})))" + newLine +
            "#endif" + newLine;
        var sourceCode = EntryPointRegex().Replace(
            result.SourceCode,
            attribute + "$0",
            count: 1);
        return result with { SourceCode = sourceCode };
    }

    [GeneratedRegex(@"^__kernel ", RegexOptions.Multiline)]
    private static partial Regex EntryPointRegex();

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

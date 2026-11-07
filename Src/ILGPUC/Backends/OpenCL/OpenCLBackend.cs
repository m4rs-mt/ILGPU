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
            SupportsProgramScopeGlobals: clcMajor == 2);
}

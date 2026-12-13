// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLTargets.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Globalization;

namespace ILGPUC.Backends.OpenCL;

/// <summary>
/// The OpenCL compilation targets that <c>--opencl-target</c> selects.
/// </summary>
static class OpenCLTargets
{
    /// <summary>
    /// The Intel target: sub-groups of 16 work-items and Intel sub-group functions,
    /// compiled to SPIR-V with ocloc.
    /// </summary>
    public const string Intel = "intel";

    /// <summary>
    /// The AMD target for GCN and CDNA GPUs: wavefronts of 64 work-items and Khronos
    /// sub-group functions, compiled to SPIR-V with clang.
    /// </summary>
    public const string Amd = "amd";

    /// <summary>
    /// The AMD target for RDNA GPUs: wavefronts of 32 work-items and Khronos
    /// sub-group functions, compiled to SPIR-V with clang.
    /// </summary>
    public const string Amd32 = "amd32";

    /// <summary>
    /// The generic target: OpenCL C source, whose sub-group size the driver picks.
    /// </summary>
    public const string Source = "source";

    /// <summary>
    /// The wavefront size of AMD GCN and CDNA GPUs.
    /// </summary>
    public const int AmdWavefrontSize = 64;

    /// <summary>
    /// The wavefront size that AMD OpenCL drivers use on RDNA GPUs by default.
    /// </summary>
    public const int Amd32WavefrontSize = 32;

    /// <summary>
    /// The names of all targets that <c>--opencl-target</c> accepts.
    /// </summary>
    public static readonly string[] Names = [Intel, Amd, Amd32, Source];

    /// <summary>
    /// Returns true if the given case-insensitive name is the name of a target.
    /// </summary>
    /// <param name="target">The target name.</param>
    public static bool IsKnown(string target) =>
        Array.Exists(
            Names,
            name => string.Equals(
                name,
                target,
                StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Creates the backend of the given target, or of the generic target if the
    /// name is unknown. The command line rejects unknown names before it calls
    /// this method (see <see cref="IsKnown(string)"/>).
    /// </summary>
    /// <param name="target">The case-insensitive target name.</param>
    /// <param name="clcMajor">The major OpenCL C version.</param>
    /// <param name="clcMinor">The minor OpenCL C version.</param>
    /// <returns>The backend of the target.</returns>
    public static OpenCLBackend CreateBackend(
        string target,
        int clcMajor,
        int clcMinor) =>
        target.ToLower(CultureInfo.InvariantCulture) switch
        {
            Intel => new OpenCLIntelBackend(clcMajor, clcMinor),
            Amd => new OpenCLAmdBackend(clcMajor, clcMinor, AmdWavefrontSize),
            Amd32 => new OpenCLAmdBackend(clcMajor, clcMinor, Amd32WavefrontSize),
            _ => new OpenCLBackend(clcMajor, clcMinor),
        };
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLCompiledKernelEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using System.Collections.Generic;

namespace ILGPUC.Backends.OpenCL;

/// <summary>
/// OpenCL-specific compiled kernel emitter that generates classes deriving from
/// CLCompiledKernel.
/// </summary>
/// <param name="clcMajor">The major OpenCL C version.</param>
/// <param name="clcMinor">The minor OpenCL C version.</param>
/// <param name="vendor">The vendor whose intrinsics the kernels use.</param>
/// <param name="subGroupSize">
/// The sub-group size the kernels are compiled for, or null if the driver picks it.
/// </param>
/// <param name="embedMode">The kernel embedding mode.</param>
sealed class OpenCLCompiledKernelEmitter(
    int clcMajor,
    int clcMinor,
    CLVendor vendor,
    int? subGroupSize,
    KernelEmbedMode embedMode = KernelEmbedMode.Source) : CompiledKernelEmitter
{
    public override string BaseClassName => "CLCompiledKernel";

    public override AcceleratorType AcceleratorType => AcceleratorType.OpenCL;

    public override KernelEmbedMode EmbedMode => embedMode;

    public override string[] RequiredUsings =>
    [
        "using ILGPU.Runtime.OpenCL;"
    ];

    public override void EmitPlatformConstructorArgs(LauncherEmissionContext ctx)
    {
        List<string> args = [$"new CLCVersion({clcMajor}, {clcMinor})"];

        // In source fallback mode (binary requested but unavailable),
        // pass KernelSource to the CLCompiledKernel base constructor
        if (ctx.ActiveEmbedMode == KernelEmbedMode.Source
            && embedMode == KernelEmbedMode.Binary)
        {
            args.Add("KernelSource");
        }

        // The runtime builds both source and SPIR-V programs, which take the
        // math options of the offline compilation again
        var mathOptions = OpenCLBackend.GetMathOptions(
            ctx.MathMode,
            ctx.FlushToZero,
            ctx.FusedMultiplyAddMode);
        if (mathOptions is not null)
            args.Add($"buildOptions: \"{mathOptions}\"");

        for (int i = 0; i < args.Count; i++)
            ctx.WriteLine(args[i] + (i + 1 < args.Count ? "," : ")"));
    }

    /// <remarks>
    /// The kernel requires the OpenCL C version it is compiled for, which the
    /// accelerator builds it with. The other capabilities are the optional
    /// features that the code generator recorded for the generated OpenCL C
    /// source, and the sub-group and work-group functions the code generator
    /// emitted. Without them, the accelerator would try to build a kernel that
    /// uses e.g. <c>double</c> on a device without fp64 and fail.
    /// </remarks>
    public override void EmitRequiredCapabilitiesProperty(LauncherEmissionContext ctx)
    {
        var features = ctx.RequiredFeatures;
        var warpUsage = ctx.WarpUsage;
        var required = new List<string>
        {
            $"CVersion = new CLCVersion({clcMajor}, {clcMinor})",
        };
        if (features.HasFlag(KernelFeatures.Float64))
            required.Add("Float64 = true");
        if (features.HasFlag(KernelFeatures.Float16))
            required.Add("Float16 = true");
        if (features.HasFlag(KernelFeatures.Int64Atomics))
            required.Add("Int64Atomics = true");
        if (features.HasFlag(KernelFeatures.SubGroups) ||
            warpUsage != WarpUsage.None)
            required.Add("SubGroups = true");
        if (ctx.UsesNativeGroupCollectives)
            required.Add("WorkGroupCollectives = true");

        // The shuffles come from extensions beyond cl_khr_subgroups: the Khronos
        // shuffles of the AMD and generic targets (sub_group_shuffle,
        // sub_group_shuffle_xor and the relative sub_group_shuffle_up and
        // sub_group_shuffle_down) from two Khronos extensions, and the Intel
        // shuffles of the Intel target from cl_intel_subgroups, which other
        // vendors' devices do not provide
        if ((warpUsage & WarpUsage.Shuffles) != 0)
        {
            required.Add(vendor == CLVendor.Intel
                ? "IntelSubGroupShuffles = true"
                : "SubGroupShuffles = true");
        }

        ctx.WriteLine("public override AcceleratorCapabilities RequiredCapabilities =>");
        ctx.WriteLine(
            $"    new CLAcceleratorCapabilities {{ {string.Join(", ", required)} }};");

        // The accelerator checks the sub-group size of kernels using sub-groups
        // when it loads them: kernels of the Intel and AMD targets are compiled for
        // one sub-group size, which the Intel target also requests from the
        // compiler, and kernels of the generic target support sub-groups of at
        // least MinUnknownSubGroupSize work-items.
        if (warpUsage == WarpUsage.None)
            return;
        ctx.WriteLine(subGroupSize is int size
            ? $"public override int RequiredSubGroupSize => {size};"
            : "public override int MinSubGroupSize => " +
                $"{OpenCLBackend.MinUnknownSubGroupSize};");
        if (OpenCLBackend.PinsSubGroupSize(vendor, subGroupSize, warpUsage))
            ctx.WriteLine("public override bool PinsSubGroupSize => true;");
    }
}

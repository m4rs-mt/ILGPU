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
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ILGPUC.Backends.OpenCL;

/// <summary>
/// Represents an ILGPU backend for OpenCL.
/// </summary>
/// <remarks>
/// Without a warp size (the generic target), the sub-group size is the one the
/// driver picks at run time. With a warp size (the Intel and AMD targets), the
/// compiler folds the warp dimension and sizes the shared memory of the group
/// collectives for it: the sub-group size is then a requirement of every kernel
/// using sub-group functions, which the Intel target requests from the compiler
/// and which the accelerator checks when it loads the kernel. The generic target
/// shuffles with the Khronos sub-group shuffles, which devices of every vendor can
/// provide, instead of the Intel ones. The capabilities of the backend carry the
/// OpenCL C version it generates code for, which decides the built-in functions
/// it can use.
/// </remarks>
class OpenCLBackend(
    int clcMajor,
    int clcMinor,
    CLVendor vendor = CLVendor.Generic,
    int? warpSize = null) :
    Backend(
        BackendType.OpenCL,
        AcceleratorType.OpenCL,
        new CLAcceleratorCapabilities { CVersion = new(clcMajor, clcMinor) })
{
    /// <summary>
    /// The smallest sub-group size that kernels of the generic target support:
    /// the smallest sub-group size of Intel GPUs. The accelerator rejects kernels
    /// using sub-groups on devices that run them in smaller sub-groups.
    /// </summary>
    public const int MinUnknownSubGroupSize =
        LowerGroupCollectives.MinUnknownWarpSize;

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

    /// <summary>
    /// Returns the vendor whose intrinsics the generated code uses.
    /// </summary>
    protected CLVendor Vendor => ((CLLanguageConfiguration)LanguageConfiguration).Vendor;

    /// <inheritdoc/>
    public override CompiledKernelEmitter CreateCompiledKernelEmitter() =>
        new OpenCLCompiledKernelEmitter(clcMajor, clcMinor, Vendor, CurrentWarpSize);

    /// <summary>
    /// Returns true if a kernel of the given vendor and warp size with the given
    /// warp operations requires its sub-group size from the OpenCL compiler
    /// (<c>intel_reqd_sub_group_size</c>): the Intel compilers would otherwise pick
    /// a sub-group size per kernel. AMD drivers pick the wavefront size per device,
    /// which a kernel cannot request.
    /// </summary>
    /// <param name="vendor">The vendor whose intrinsics the code uses.</param>
    /// <param name="warpSize">The warp size the code is compiled for, if any.</param>
    /// <param name="warpUsage">The warp operations of the code.</param>
    internal static bool PinsSubGroupSize(
        CLVendor vendor,
        int? warpSize,
        WarpUsage warpUsage) =>
        vendor == CLVendor.Intel &&
        warpSize.HasValue &&
        warpUsage != WarpUsage.None;

    /// <inheritdoc/>
    /// <remarks>
    /// Kernels whose generated code uses sub-group functions depend on the
    /// sub-group size. An Intel kernel of a known warp size requires it with
    /// <c>__attribute__((intel_reqd_sub_group_size(W)))</c> that the language
    /// configuration emits with the entry point.
    /// Kernels without sub-group functions keep the choice of the compiler.
    /// Kernels whose generated code uses work-group functions require them from
    /// the device (see <see cref="OpenCLCompiledKernelEmitter"/>).
    /// </remarks>
    protected override CodeGenerationResult GenerateCode(
        Module module,
        EntryPointLaunch launch)
    {
        var (warpUsage, usesWorkGroupFunctions) = GetCollectiveUsage(module);
        var languageConfig = (CLLanguageConfiguration)LanguageConfiguration;
        if (PinsSubGroupSize(Vendor, CurrentWarpSize, warpUsage))
        {
            languageConfig = languageConfig.WithRequiredSubGroupSize(
                CurrentWarpSize!.Value);
        }
        var codeGenerator = new CodeGenerator(module, languageConfig, launch);
        return codeGenerator.GenerateCode() with
        {
            WarpUsage = warpUsage,
            UsesNativeGroupCollectives = usesWorkGroupFunctions,
        };
    }

    /// <summary>
    /// Returns the warp operations of the generated code of the given module,
    /// the values of its methods that the code generator emits as sub-group
    /// functions, and whether it uses work-group functions, the values that the
    /// code generator emits as work-group functions.
    /// </summary>
    /// <remarks>
    /// The accelerator specializer folds reads of the warp dimension to a constant
    /// if the target has a known warp size. A kernel that only reads the warp
    /// dimension on such a target therefore has no warp operations: its sub-group
    /// size is neither required of the compiler nor checked at load.
    /// </remarks>
    /// <param name="module">The module after all transformations.</param>
    internal static (WarpUsage WarpUsage, bool UsesWorkGroupFunctions)
        GetCollectiveUsage(Module module)
    {
        var usage = WarpUsage.None;
        bool usesWorkGroupFunctions = false;
        foreach (var value in EnumerateValues(module))
        {
            usage |= GetWarpUsage(value);
            usesWorkGroupFunctions |= IsWorkGroupFunction(value);
        }
        return (usage, usesWorkGroupFunctions);
    }

    /// <summary>
    /// Returns the values of the methods of the given module: the values of
    /// their blocks and everything they reach through their operands.
    /// </summary>
    private static List<Value> EnumerateValues(Module module)
    {
        var values = new List<Value>();
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>();
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;

            // Pure values are not part of the value chain of any block: reach
            // them as operands
            foreach (var block in method.Blocks)
            {
                foreach (var value in block)
                    worklist.Push(value);
                if (block.TerminationValue is { } terminationValue)
                    worklist.Push(terminationValue);
            }
            while (worklist.TryPop(out var value))
            {
                if (value is Method or TypeValue or BasicBlock || !visited.Add(value))
                    continue;
                values.Add(value);
                foreach (var operand in value.Values)
                    worklist.Push(operand);
            }
        }
        return values;
    }

    /// <summary>
    /// Returns the warp operations of a single value, as
    /// <see cref="CLIntrinsicEmitter"/> emits it.
    /// </summary>
    private static WarpUsage GetWarpUsage(Value value) =>
        value switch
        {
            Shuffle => WarpUsage.Operations | WarpUsage.Shuffles,
            SubGroupIndexValue or
            SubGroupLaneIndexValue or
            SubGroupDimensionValue or
            WarpReduce or
            WarpScan or
            Broadcast { Kind: BroadcastKind.WarpLevel } or
            Barrier { Kind: BarrierKind.WarpLevel } or
            PredicateBarrier { Kind: PredicateBarrierKind.WarpLevel } =>
                WarpUsage.Operations,
            _ => WarpUsage.None,
        };

    /// <summary>
    /// Returns true if <see cref="CLIntrinsicEmitter"/> emits the given value as
    /// a work-group function, which OpenCL C 3.0 makes optional: a group
    /// broadcast, the vote of a group predicate barrier, or a group reduction or
    /// scan that the group collective lowering keeps for the backend.
    /// </summary>
    /// <remarks>
    /// This is a predicate over the final IR of its own that has to stay in sync
    /// with the emitter and the lowering: the requirement of work-group functions
    /// is decided from the final IR in one walk, independently of which values
    /// the emitter reached and in which order, instead of from a flag that the
    /// emitter records while it emits. The test
    /// <c>UsesNativeGroupCollectives_MatchesTheWorkGroupFunctionsOfEveryKernel</c>
    /// guards that the predicate matches the work-group functions of the emitted
    /// code.
    /// </remarks>
    private static bool IsWorkGroupFunction(Value value) =>
        value is Broadcast { Kind: BroadcastKind.GroupLevel } or
            PredicateBarrier { Kind: PredicateBarrierKind.GroupLevel } or
            GroupReduce or
            GroupScan;

    /// <inheritdoc/>
    /// <remarks>
    /// OpenCL C 3.0 makes the work-group functions optional: an explicitly
    /// grouped kernel whose group reductions, scans or radix sorts use them gets
    /// a variant with the generic lowering of these collectives (sub-group
    /// functions and shared memory), which the accelerator loads on devices
    /// without <see cref="CLAcceleratorCapabilities.WorkGroupCollectives"/>.
    /// Implicitly grouped kernels use the generic lowering anyway. The variant
    /// keeps <see cref="GroupCollectiveFeatures.BallotRank"/>, which needs no
    /// work-group function: it counts and ranks the lanes of a sub-group like the
    /// kernel does.
    /// </remarks>
    protected override ArchitectureSpecification? GetFallbackVariantSpecification(
        ArchitectureSpecification specification,
        CodeGenerationResult result,
        Module module) =>
        result.UsesNativeGroupCollectives &&
        specification.AllThreadsReachGroupCollectives &&
        (specification.GroupFeatures & WorkGroupFeatures) != 0
            ? specification with
            {
                GroupFeatures = specification.GroupFeatures & ~WorkGroupFeatures,
            }
            : null;

    /// <summary>
    /// The features of the native work-group reductions and scans, which OpenCL C
    /// 3.0 makes optional.
    /// </summary>
    private const GroupCollectiveFeatures WorkGroupFeatures =
        GroupCollectiveFeatures.WorkGroupReduce |
        GroupCollectiveFeatures.WorkGroupScan;

    /// <inheritdoc/>
    /// <remarks>
    /// OpenCL C 2.0 has the work-group reductions and scans; OpenCL C 3.0 makes
    /// them optional, so kernels that use them require
    /// <see cref="CLAcceleratorCapabilities.WorkGroupCollectives"/> (see
    /// <see cref="OpenCLCompiledKernelEmitter"/>). Only explicitly grouped
    /// kernels use them, and the group broadcast and the votes of the group
    /// predicate barriers, which are work-group functions as well: their
    /// work-items all reach the group collectives (see
    /// <see cref="ArchitectureSpecification.AllThreadsReachGroupCollectives"/>).
    /// Implicitly grouped kernels lower them to the generic code.
    /// The ballot ranks count the lanes of a sub-group with <c>sub_group_ballot</c>
    /// in the source of the generic target if the device compiler defines
    /// <c>cl_khr_subgroup_ballot</c>, and with the sub-group sums and exclusive
    /// prefix sums of <c>cl_khr_subgroups</c> otherwise and in the SPIR-V of the
    /// Intel and AMD targets, whose offline compilers cannot tell what the device
    /// has (see <see cref="CLLanguageConfiguration"/>).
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
            GroupFeatures: GroupCollectiveFeatures.BallotRank |
                (clcMajor >= 2
                    ? GroupCollectiveFeatures.WorkGroupReduce |
                        GroupCollectiveFeatures.WorkGroupScan
                    : GroupCollectiveFeatures.None));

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

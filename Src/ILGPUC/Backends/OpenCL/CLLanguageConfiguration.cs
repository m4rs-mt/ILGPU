// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CLLanguageConfiguration.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPU.Resources;
using ILGPU.Runtime.OpenCL;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using System.Collections.Generic;

namespace ILGPUC.Backends.OpenCL;

/// <summary>
/// Identifies the OpenCL vendor for intrinsic selection.
/// </summary>
/// <remarks>
/// The vendor selects the family of the intrinsics: <see cref="Intel"/> the Intel
/// intrinsics of <c>cl_intel_subgroups</c>, every other value the Khronos
/// intrinsics. <see cref="Amd"/> and <see cref="Generic"/> differ only in the
/// macros that count the sub-groups.
/// </remarks>
enum CLVendor
{
    /// <summary>Intel GPU (uses cl_intel_subgroups).</summary>
    Intel,
    /// <summary>AMD GPU (uses cl_khr_subgroup_shuffle).</summary>
    Amd,
    /// <summary>
    /// Any device of the generic target (uses cl_khr_subgroup_shuffle, like AMD).
    /// </summary>
    Generic,
}

/// <summary>
/// OpenCL-specific language configuration.
/// </summary>
/// <param name="vendor">The vendor whose intrinsics the generated code uses.</param>
/// <param name="cVersion">The OpenCL C version of the generated code.</param>
/// <param name="requiredSubGroupSize">
/// The sub-group size the entry point requests from the OpenCL compiler with
/// <c>intel_reqd_sub_group_size</c>, if any.
/// </param>
sealed class CLLanguageConfiguration(
    CLVendor vendor,
    CLCVersion cVersion,
    int? requiredSubGroupSize = null)
    : LanguageConfiguration
{
    /// <summary>
    /// Returns the vendor whose intrinsics the generated code uses.
    /// </summary>
    public CLVendor Vendor => vendor;

    /// <summary>
    /// Returns the sub-group size the entry point requests from the OpenCL
    /// compiler, if any.
    /// </summary>
    public int? RequiredSubGroupSize => requiredSubGroupSize;

    /// <summary>
    /// Returns a configuration whose entry point requires the given sub-group size.
    /// </summary>
    /// <param name="subGroupSize">The sub-group size the entry point requires.</param>
    public CLLanguageConfiguration WithRequiredSubGroupSize(int subGroupSize) =>
        new(vendor, cVersion, subGroupSize);

    /// <inheritdoc/>
    public override string GetAddressSpaceKeyword(MemoryAddressSpace addressSpace) =>
        addressSpace switch
        {
            MemoryAddressSpace.Generic => "global",
            MemoryAddressSpace.Global => "global",
            MemoryAddressSpace.Shared => "local",
            MemoryAddressSpace.Local => "private",
            MemoryAddressSpace.Constant => "constant",
            _ => "global"
        };

    /// <inheritdoc/>
    public override string GetPrimitiveTypeName(BasicValueType basicType) =>
        basicType switch
        {
            BasicValueType.Int1 => "bool",
            BasicValueType.Int8 => "char",
            BasicValueType.Int16 => "short",
            BasicValueType.Int32 => "int",
            BasicValueType.Int64 => "long",
            BasicValueType.Float16 => "half",
            BasicValueType.Float32 => "float",
            BasicValueType.Float64 => "double",
            _ => "void"
        };

    /// <inheritdoc/>
    public override string GetPrimitiveTypeName(ArithmeticBasicValueType basicType) =>
        basicType switch
        {
            ArithmeticBasicValueType.UInt1 => "bool",
            ArithmeticBasicValueType.Int8 => "char",
            ArithmeticBasicValueType.Int16 => "short",
            ArithmeticBasicValueType.Int32 => "int",
            ArithmeticBasicValueType.Int64 => "long",
            ArithmeticBasicValueType.Float16 => "half",
            ArithmeticBasicValueType.Float32 => "float",
            ArithmeticBasicValueType.Float64 => "double",
            ArithmeticBasicValueType.UInt8 => "uchar",
            ArithmeticBasicValueType.UInt16 => "ushort",
            ArithmeticBasicValueType.UInt32 => "uint",
            ArithmeticBasicValueType.UInt64 => "ulong",
            _ => "void"
        };

    /// <inheritdoc/>
    public override bool UsesCStyleStructLiterals => true;

    /// <inheritdoc/>
    /// <remarks>
    /// Private memory may start at address 0, where the first thread-local
    /// object would compare equal to a null pointer.
    /// </remarks>
    public override bool OffsetsLocalArrays => true;

    /// <inheritdoc/>
    /// <remarks>get_local_id and friends return size_t.</remarks>
    public override bool HasUnsignedThreadBuiltIns => true;

    /// <inheritdoc/>
    public override string? FormatFieldAlignment(int alignment) =>
        $" __attribute__((aligned({alignment})))";

    /// <inheritdoc/>
    /// <remarks>
    /// OpenCL C is C99-based and requires the <c>struct</c> tag at every
    /// reference site (the codegen always uses the bare name). Emit a
    /// matching <c>typedef struct &lt;name&gt; &lt;name&gt;;</c> alongside
    /// every struct declaration so the bare name resolves.
    /// </remarks>
    public override bool EmitStructTypedefAlias => true;

    /// <inheritdoc/>
    public override bool SupportsFeature(LanguageFeature feature) =>
        feature switch
        {
            // Generic pointers need OpenCL C 2.0 and a device that
            // supports them; ILGPU emits explicit address spaces only.
            LanguageFeature.GenericAddressSpace => false,
            LanguageFeature.ConstantAddressSpace => true,
            LanguageFeature.LocalAddressSpace => true,
            LanguageFeature.Atomics => true,
            LanguageFeature.Barriers => true,
            LanguageFeature.InlineFunctions => true,
            // OpenCL C does not allow recursion
            LanguageFeature.Recursion => false,
            _ => false
        };

    /// <inheritdoc/>
    public override IEnumerable<string> GetHeaderIncludes()
    {
        // OpenCL doesn't require explicit includes
        yield break;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Inline functions of OpenCL C follow C99 and need an external definition
    /// unless they are static.
    /// </remarks>
    public override string HelperFunctionQualifiers => "static inline";

    /// <inheritdoc/>
    /// <remarks>
    /// The saturating conversions of OpenCL C round towards zero, clamp values
    /// beyond the range of the integer type and convert NaN to zero.
    /// </remarks>
    public override string FormatSaturatingConversion(
        GenerationContext context,
        string operand,
        ArithmeticBasicValueType sourceType,
        ArithmeticBasicValueType targetType) =>
        $"convert_{GetPrimitiveTypeName(targetType)}_sat_rtz({operand})";

    /// <inheritdoc/>
    /// <remarks>
    /// OpenCL C disallows program-scope variables in any address space
    /// other than <c>constant</c>. <c>private</c> (per-thread / Local in
    /// the IR) and <c>local</c> (work-group shared / Shared in the IR)
    /// must live inside the kernel function body — ocloc rejects
    /// file-scope ones with: <c>error: program scope variable must
    /// reside in global or constant address space</c>. The IR pass
    /// <c>LowerArrays</c> creates <c>MemoryAddressSpace.Local</c>
    /// globals for stack-allocated <c>new T[N]</c>, and shared-memory
    /// intrinsics create <c>MemoryAddressSpace.Shared</c> globals; both
    /// need to be hoisted to function scope by
    /// <c>MethodEmitter.EmitFunctionScopedGlobals</c>.
    /// </remarks>
    public override bool IsFileScopeAddressSpace(MemoryAddressSpace addressSpace) =>
        addressSpace == MemoryAddressSpace.Constant
        || addressSpace == MemoryAddressSpace.Global;

    /// <inheritdoc/>
    /// <remarks>
    /// An entry point that requires its sub-group size is marked with
    /// <c>__attribute__((intel_reqd_sub_group_size(W)))</c>, which OpenCL C front
    /// ends parse without the <c>cl_intel_required_subgroup_size</c> macro.
    /// </remarks>
    public override string KernelAttribute =>
        requiredSubGroupSize is int size
            ? $"__attribute__((intel_reqd_sub_group_size({size}))) __kernel"
            : "__kernel";

    /// <summary>
    /// The suffix of the byte-offset parameter that follows every buffer
    /// pointer parameter of a kernel entry point.
    /// </summary>
    public const string BufferOffsetSuffix = "_offset";

    /// <inheritdoc/>
    /// <remarks>
    /// A buffer argument is a <c>cl_mem</c> handle, which cannot point into
    /// the middle of a buffer, so every buffer pointer is followed by the
    /// byte offset of the view within its buffer.
    /// </remarks>
    /// <remarks>
    /// OpenCL C forbids bool kernel arguments: bools are passed as one byte
    /// and converted in the prologue. Kernel arguments pointing to pointers
    /// are forbidden as well: buffers of pointers are passed as byte
    /// pointers and converted in the prologue.
    /// </remarks>
    public override string EmitNonFlattenedKernelParam(
        TypeValue type,
        string typeName,
        string paramName,
        int bufferIndex) =>
        type switch
        {
            AddressSpaceType { ElementType: AddressSpaceType } =>
                $"global char* {paramName}{PointerBufferSuffix}, " +
                $"long {paramName}{BufferOffsetSuffix}",
            AddressSpaceType =>
                $"{typeName} {paramName}, long {paramName}{BufferOffsetSuffix}",
            PrimitiveType { BasicValueType: BasicValueType.Int1 } =>
                $"uchar {paramName}{BoolValueSuffix}",
            _ => $"{typeName} {paramName}",
        };

    /// <inheritdoc/>
    public override string? EmitKernelParamPrologue(
        TypeValue type,
        string typeName,
        string paramName) =>
        type switch
        {
            AddressSpaceType { ElementType: AddressSpaceType } =>
                $"  {typeName} {paramName} = ({typeName})" +
                $"({paramName}{PointerBufferSuffix} + " +
                $"{paramName}{BufferOffsetSuffix});",
            AddressSpaceType =>
                $"  {paramName} = ({typeName})" +
                $"((global char*){paramName} + {paramName}{BufferOffsetSuffix});",
            PrimitiveType { BasicValueType: BasicValueType.Int1 } =>
                $"  bool {paramName} = {paramName}{BoolValueSuffix} != 0;",
            _ => null,
        };

    /// <summary>
    /// The suffix of the one-byte kernel parameter carrying a bool argument.
    /// </summary>
    public const string BoolValueSuffix = "_value";

    /// <inheritdoc/>
    public override string? BoolStorageTypeName => "uchar";

    /// <inheritdoc/>
    /// <remarks>
    /// The launcher only passes the kernel's own arguments; the thread index
    /// is computed from the work-item built-ins.
    /// </remarks>
    public override bool SkipsIndexParameter => true;

    /// <inheritdoc/>
    /// <remarks>
    /// The limit of OpenCL kernel parameters depends on the device
    /// (<c>CL_DEVICE_MAX_PARAMETER_SIZE</c>); the OpenCL specification
    /// guarantees at least 1024 bytes for devices of the full profile, so larger
    /// parameters only cause a warning.
    /// </remarks>
    public override KernelParameterLimit? ParameterLimit =>
        new(
            int.MaxValue,
            1024,
            CountsBuffers: false,
            PortableDetail: ErrorMessages.KernelDiagnosticParameterSizeOpenCL);

    /// <inheritdoc/>
    /// <remarks>
    /// Buffers are passed as a buffer and a long byte offset (see
    /// <see cref="EmitNonFlattenedKernelParam"/>), bools as one byte.
    /// </remarks>
    public override (int Size, int Alignment) GetKernelParameterLayout(
        TypeValue type) =>
        type switch
        {
            PointerType => (16, 8),
            PrimitiveType { BasicValueType: BasicValueType.Int1 } => (1, 1),
            _ => base.GetKernelParameterLayout(type),
        };

    /// <inheritdoc/>
    /// <remarks>
    /// The NDRange is rounded up to whole work-groups; the extra work-items
    /// are skipped by the guard against the hidden extent parameters.
    /// </remarks>
    public override string? LaunchExtentTypeName => "long";

    /// <inheritdoc/>
    public override string? EmitIndexComputation(
        string typeName,
        string paramName,
        TypeValue indexType,
        EntryPointLaunch launch)
    {
        // Grouped launch: KernelIndex {long GridIndex, int GroupIndex} is
        // the work-group id and the work-item id within the group.
        if (launch.HasKernelIndex)
        {
            var kernelIndex = new System.Text.StringBuilder();
            kernelIndex.AppendLine($"  {typeName} {paramName};");
            kernelIndex.AppendLine(
                $"  {paramName}.Field0 = {GetGroupOffsetPrefix(launch)}" +
                "(long)get_group_id(0);");
            kernelIndex.AppendLine($"  {paramName}.Field1 = (int)get_local_id(0);");
            return kernelIndex.ToString().TrimEnd();
        }

        // Implicitly grouped indices: the work-item id offset by the launch
        // chunk; 2D and 3D indices are rebuilt from it
        if (launch.IsLinear)
        {
            return EmitLinearIndexComputation(
                launch,
                typeName,
                paramName,
                indexType,
                "(long)get_global_id(0)",
                "get_global_id(0)");
        }

        return null;
    }

    /// <inheritdoc/>
    protected override string EmitUnsignedMultiplyHigh(string left, string right) =>
        $"mul_hi({left}, {right})";

    /// <inheritdoc/>
    public override IEnumerable<string> GetPragmas(Module module)
    {
        // cl_khr_fp64 is required for any kernel that uses `double` —
        // OpenCL C disallows it without an explicit enable pragma.
        // Emitting unconditionally is safe: implementations without
        // FP64 support produce a warning (not an error) and FP64-using
        // kernels are already gated by the BackendCapability.Float64
        // skip path on devices that lack the extension.
        yield return "#pragma OPENCL EXTENSION cl_khr_fp64 : enable";
        yield return "#pragma OPENCL EXTENSION cl_khr_subgroups : enable";
        // 64-bit atomics (atom_* built-ins); like cl_khr_fp64 above, kernels
        // without 64-bit atomics are unaffected on devices lacking them.
        yield return "#pragma OPENCL EXTENSION cl_khr_int64_base_atomics : enable";
        yield return
            "#pragma OPENCL EXTENSION cl_khr_int64_extended_atomics : enable";
        if (vendor == CLVendor.Intel)
            yield return "#pragma OPENCL EXTENSION cl_intel_subgroups : enable";
        else
        {
            // The shuffles and the relative shuffles (sub_group_shuffle_up and
            // sub_group_shuffle_down) are separate extensions
            yield return "#pragma OPENCL EXTENSION cl_khr_subgroup_shuffle : enable";
            yield return
                "#pragma OPENCL EXTENSION cl_khr_subgroup_shuffle_relative : enable";
        }

        // OpenCL C disallows half variables and arithmetic without
        // cl_khr_fp16 (clang: "declaring variable of type '__private half'
        // is not allowed"). It is only enabled for modules using half, the
        // sources the launcher gates by the Float16 capability, so other
        // kernels build without a warning on devices lacking the extension.
        if (GetRequiredTypeFeatures(module).HasFlag(KernelFeatures.Float16))
            yield return "#pragma OPENCL EXTENSION cl_khr_fp16 : enable";

        // OpenCL C allows fusion by default; the pragma disables it for
        // the offline compilers and for builds of the source at runtime
        if (module.FusedMultiplyAddMode == FusedMultiplyAddMode.Off)
            yield return "#pragma OPENCL FP_CONTRACT OFF";

        // The AMD target calls the SPIR-V control barrier as its warp barrier
        if (vendor == CLVendor.Amd && UsesWarpBarrier(module))
            yield return CLIntrinsicEmitter.SpirVControlBarrierPrototype;

        if (UsesSubGroupCounts(module))
        {
            foreach (var line in vendor == CLVendor.Generic
                ? SubGroupCountMacros
                : SubGroupSumMacros)
            {
                yield return line;
            }
        }
    }

    /// <summary>
    /// The macro that counts the lanes of a sub-group whose predicate holds.
    /// </summary>
    public const string SubGroupPopCount = "ILGPU_SUB_GROUP_POPCOUNT";

    /// <summary>
    /// The macro that counts the lanes of a sub-group below the current lane whose
    /// predicate holds.
    /// </summary>
    public const string SubGroupExclusivePopCount = "ILGPU_SUB_GROUP_EXCLUSIVE_POPCOUNT";

    /// <summary>
    /// The definitions of <see cref="SubGroupPopCount"/> and
    /// <see cref="SubGroupExclusivePopCount"/> as the sum and the exclusive prefix
    /// sum of the sub-group functions of <c>cl_khr_subgroups</c> over the
    /// predicate as 1 or 0, which count the lanes that run.
    /// </summary>
    /// <remarks>
    /// The Intel and AMD targets compile the source to SPIR-V offline, where
    /// the macro of <c>cl_khr_subgroup_ballot</c> does not say what the device
    /// has: ocloc compiles for a fixed device (the broadest one), and the SPIR-V
    /// target of clang defines the macros of all extensions. A guard on the macro
    /// would always take the ballot, whose SPIR-V capability a device that lacks
    /// the extension rejects when it builds the program. These targets therefore
    /// use the sums, which need <c>cl_khr_subgroups</c> only, as kernels using
    /// sub-groups already require.
    /// </remarks>
    private static readonly string[] SubGroupSumMacros =
    [
        $"#define {SubGroupPopCount}(p) sub_group_reduce_add((p) ? 1 : 0)",
        $"#define {SubGroupExclusivePopCount}(p) " +
            "sub_group_scan_exclusive_add((p) ? 1 : 0)",
    ];

    /// <summary>
    /// The definitions of <see cref="SubGroupPopCount"/> and
    /// <see cref="SubGroupExclusivePopCount"/> of the generic target.
    /// </summary>
    /// <remarks>
    /// Whether a device has <c>cl_khr_subgroup_ballot</c> is unknown when the
    /// kernel is generated, whereas the compiler of the device defines the macro
    /// of the extension while it builds the source of the generic target. Without
    /// the extension, the counts are the sum and the exclusive prefix sum of the
    /// sub-group functions of <c>cl_khr_subgroups</c> over the predicate as 1 or
    /// 0. Both count the lanes that run only. The targets that embed SPIR-V use
    /// <see cref="SubGroupSumMacros"/> instead.
    /// </remarks>
    // Declared after SubGroupSumMacros, which it includes
    private static readonly string[] SubGroupCountMacros =
    [
        "#if defined(cl_khr_subgroup_ballot)",
        $"#define {SubGroupPopCount}(p) " +
            "((int)sub_group_ballot_bit_count(sub_group_ballot(p)))",
        $"#define {SubGroupExclusivePopCount}(p) " +
            "((int)sub_group_ballot_exclusive_scan(sub_group_ballot(p)))",
        "#else",
        .. SubGroupSumMacros,
        "#endif",
    ];

    /// <summary>
    /// Returns true if a method of the module has a warp-level barrier, which
    /// the emitter writes as <see cref="CLIntrinsicEmitter.EmitWarpBarrier"/>.
    /// </summary>
    private static bool UsesWarpBarrier(Module module)
    {
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var value in block)
                {
                    if (value.Value is Barrier { Kind: BarrierKind.WarpLevel } or
                        PredicateBarrier { Kind: PredicateBarrierKind.WarpLevel })
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Returns true if a method of the module counts the lanes of a sub-group
    /// whose predicate holds.
    /// </summary>
    private static bool UsesSubGroupCounts(Module module)
    {
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var value in block)
                {
                    if (value.Value is PredicateBarrier
                        {
                            Kind: PredicateBarrierKind.WarpLevel,
                            PredicateKind: PredicateBarrierPredicateKind.PopCount or
                                PredicateBarrierPredicateKind.ExclusivePopCount,
                        })
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The kernel requires fp64 (<c>cl_khr_fp64</c>) and fp16
    /// (<c>cl_khr_fp16</c>) if its generated code uses double or half: a value
    /// of the type or a type with fields or elements of it.
    /// </remarks>
    public override KernelFeatures GetRequiredTypeFeatures(Module module)
    {
        var features = KernelFeatures.None;
        if (UsesPrimitive(module, BasicValueType.Float16))
            features |= KernelFeatures.Float16;
        if (UsesPrimitive(module, BasicValueType.Float64))
            features |= KernelFeatures.Float64;
        return features;
    }

    /// <summary>
    /// Returns true if the generated code of the module uses the primitive
    /// type: a value of the type or a type with fields or elements of it.
    /// </summary>
    /// <remarks>
    /// Sealing a value registers a use of its type, whereas structure types do
    /// not use their field types, which are therefore visited explicitly.
    /// </remarks>
    private static bool UsesPrimitive(Module module, BasicValueType basicType)
    {
        if (module.GetPrimitiveType(basicType).HasUses)
            return true;
        foreach (var type in module.Types)
        {
            if (ContainsPrimitive(type, basicType))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns true if the type is the primitive type or contains fields or
    /// elements of it.
    /// </summary>
    private static bool ContainsPrimitive(TypeValue type, BasicValueType basicType)
    {
        switch (type)
        {
            case StructureType structure:
                foreach (var field in structure.Fields)
                {
                    if (ContainsPrimitive(field, basicType))
                        return true;
                }
                return false;
            case AddressSpaceType addressSpaceType:
                return ContainsPrimitive(addressSpaceType.ElementType, basicType);
            default:
                return type.BasicValueType == basicType;
        }
    }

    /// <inheritdoc/>
    public override IntrinsicEmitter CreateIntrinsicEmitter() =>
        new CLIntrinsicEmitter(vendor, cVersion);

    // Default EmitFlattenedKernelField works for OpenCL: just "type name" (e.g.,
    // "__global float* param_Field0", "long param_Field1") — no attributes needed.
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalLanguageConfiguration.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using System;
using System.Collections.Generic;
using System.Text;

namespace ILGPUC.Backends.Metal;

/// <summary>
/// Metal-specific language configuration.
/// </summary>
sealed class MetalLanguageConfiguration : LanguageConfiguration
{
    /// <inheritdoc/>
    public override string GetAddressSpaceKeyword(MemoryAddressSpace addressSpace) =>
        addressSpace switch
        {
            MemoryAddressSpace.Generic => "device",
            MemoryAddressSpace.Global => "device",
            MemoryAddressSpace.Shared => "threadgroup",
            MemoryAddressSpace.Local => "thread",
            MemoryAddressSpace.Constant => "constant",
            _ => "device"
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
            BasicValueType.Float64 => throw new NotSupportedException(
                $"Double precision ({basicType}) is not supported by the " +
                "Metal backend: the Metal Shading Language specification " +
                "defines no 64-bit floating-point type."),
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
            ArithmeticBasicValueType.Float64 => throw new NotSupportedException(
                $"Double precision ({basicType}) is not supported by the " +
                "Metal backend: the Metal Shading Language specification " +
                "defines no 64-bit floating-point type."),
            ArithmeticBasicValueType.UInt8 => "uchar",
            ArithmeticBasicValueType.UInt16 => "ushort",
            ArithmeticBasicValueType.UInt32 => "uint",
            ArithmeticBasicValueType.UInt64 => "ulong",
            _ => "void"
        };

    /// <inheritdoc/>
    /// <remarks>
    /// The base formatter spells negative Int64 constants as
    /// <c>(long)0x….ULL</c>, but MSL defines no <c>ULL</c> suffix. MSL's
    /// <c>long</c> is 64-bit, so the decimal spelling with a plain <c>L</c>
    /// suffix round-trips exactly. <see cref="long.MinValue"/> is spelled as
    /// a subtraction because its magnitude is not representable as a positive
    /// literal.
    /// </remarks>
    public override string FormatInt64Constant(long value)
    {
        if (value >= 0)
            return value.ToString() + "L";

        if (value == long.MinValue)
            return "(-9223372036854775807L - 1L)";

        return "(-" + (-value).ToString() + "L)";
    }

    /// <inheritdoc/>
    public override string PointerSyntax => "*";

    /// <inheritdoc/>
    public override bool SupportsFeature(LanguageFeature feature) =>
        feature switch
        {
            LanguageFeature.GenericAddressSpace => true,
            LanguageFeature.ConstantAddressSpace => true,
            LanguageFeature.LocalAddressSpace => true,
            LanguageFeature.Atomics => true,
            LanguageFeature.Barriers => true,
            LanguageFeature.InlineFunctions => true,
            _ => false
        };

    /// <inheritdoc/>
    public override IEnumerable<string> GetHeaderIncludes()
    {
        yield return "#include <metal_stdlib>";
        yield return "using namespace metal;";
        yield return GetAtomicCasHelpers();
    }

    /// <summary>
    /// Builds the compare-exchange helper block appended to every generated
    /// shader. MSL's <c>atomic_compare_exchange_*</c> family demands a
    /// writable pointer to the expected value and returns a success boolean,
    /// while generated call sites normally pass immutable expressions and
    /// expect ILGPU's <c>CompareExchange</c> semantics (the observed old
    /// value). Each helper therefore seeds a local with the expected value,
    /// lets the weak compare-exchange overwrite it with the observed value on
    /// failure, and returns that local. One overload per address space times
    /// element type combination MSL's atomic types support.
    /// </summary>
    private static string GetAtomicCasHelpers()
    {
        static string Helper(string qualifier, string atomicType, string elementType) =>
            $"inline {elementType} ilgpu_atomic_cas_{qualifier}_{elementType}" +
            $"({qualifier} {atomicType}* atomicObj, " +
            $"{elementType} expected, {elementType} desired) {{\n" +
            $"    {elementType} observed = expected;\n" +
            $"    atomic_compare_exchange_weak_explicit(atomicObj, " +
            $"&observed, desired,\n" +
            $"        memory_order_relaxed, memory_order_relaxed);\n" +
            $"    return observed;\n" +
            "}\n";

        var sb = new StringBuilder();
        sb.Append("// ILGPU atomic compare-exchange helpers " +
                  "---------------------------------\n");
        sb.Append("// MSL's atomic_compare_exchange_* family requires a " +
                  "writable pointer to\n");
        sb.Append("// the expected value; these helpers copy it into a local first.\n");
        foreach (var qualifier in new[] { "device", "threadgroup" })
        {
            sb.Append(Helper(qualifier, "atomic_int", "int"));
            sb.Append(Helper(qualifier, "atomic_uint", "uint"));
            sb.Append(Helper(qualifier, "atomic_bool", "bool"));
            // MSL admits compare-exchange on atomic<float> in the device
            // address space only; the threadgroup instantiation fails
            // semantic analysis, and non-template inline functions are
            // analyzed even when uncalled, so it must not be emitted.
            if (qualifier == "device")
                sb.Append(Helper(qualifier, "atomic<float>", "float"));
        }
        return sb.ToString();
    }

    /// <inheritdoc/>
    public override string KernelAttribute => "kernel";

    /// <inheritdoc/>
    public override IntrinsicEmitter CreateIntrinsicEmitter() =>
        new MetalIntrinsicEmitter();

    /// <inheritdoc/>
    /// <remarks>
    /// All entry-point parameters need a <c>[[buffer(n)]]</c> attribute in Metal.
    /// Pointer types (device/constant T*) are passed directly; scalar types must be
    /// wrapped as <c>constant T&amp;</c> because Metal does not allow <c>[[buffer]]</c>
    /// on plain scalar parameters.
    /// </remarks>
    public override string EmitNonFlattenedKernelParam(
        TypeValue type,
        string typeName,
        string paramName,
        int bufferIndex) =>
        type is AddressSpaceType
            ? $"{typeName} {paramName} [[buffer({bufferIndex})]]"
            : $"constant {typeName}& {paramName} [[buffer({bufferIndex})]]";

    /// <inheritdoc/>
    /// <remarks>
    /// In Metal, thread position and group index values are not pre-declared globals.
    /// They must be declared as kernel function parameters with [[attribute]] qualifiers.
    /// Each is emitted unconditionally; unused ones are silently ignored by the
    /// Metal compiler.
    /// </remarks>
    /// <inheritdoc/>
    /// <remarks>
    /// In Metal, only <c>constant</c> address space variables may appear at
    /// program scope. <c>thread</c> (local) and <c>threadgroup</c> (shared)
    /// variables must be declared inside a function.
    /// </remarks>
    /// <inheritdoc/>
    public override bool UsesCStyleStructLiterals => true;

    /// <inheritdoc/>
    public override bool SkipsIndexParameter => true;

    /// <inheritdoc/>
    public override string? EmitIndexComputation(
        string typeName, string paramName, TypeValue indexType)
    {
        // KernelIndex (grouped launch) carries {long GridIndex, int GroupIndex}
        // rather than a multi-dimensional thread index. Map the fields
        // directly to Metal's threadgroup / thread-within-threadgroup
        // builtins instead of deriving a global thread coordinate.
        if (indexType is StructureType kernelIdx
            && IsKernelIndexStructShape(kernelIdx))
        {
            var lines = new System.Text.StringBuilder();
            lines.AppendLine($"  {typeName} {paramName};");
            lines.AppendLine(
                $"  {paramName}.Field0 = (long)threadgroup_position_in_grid.x;");
            lines.AppendLine(
                $"  {paramName}.Field1 = (int)thread_position_in_threadgroup.x;");
            return lines.ToString().TrimEnd();
        }

        // For struct index types (Index2D/Index3D), take each field straight
        // from the hardware's own global coordinate.
        if (indexType is StructureType structType)
        {
            string[] axes = ["x", "y", "z"];
            var lines = new System.Text.StringBuilder();
            lines.AppendLine($"  {typeName} {paramName};");
            for (int i = 0; i < structType.NumFields && i < 3; i++)
            {
                var axis = axes[i];
                lines.AppendLine($"  {paramName}.Field{i} = " +
                    $"(int)thread_position_in_grid.{axis};");
            }
            return lines.ToString().TrimEnd();
        }

        // 1D: take the linear index straight from the hardware.
        //
        // The tempting spelling —
        //   threadgroup_position_in_grid.x * threads_per_threadgroup.x
        //       + thread_position_in_threadgroup.x
        // — is NOT an equivalent identity, however much it resembles one.
        // threads_per_threadgroup reports the size of the *current* threadgroup,
        // not the stride between consecutive groups. In a short final group the
        // multiplier collapses to that group's own size, displacing every lane in
        // the tail downward by (ngroups - 1) * (G - r) positions, where G is the
        // full group size and r the short group's. The tail then lands on
        // addresses earlier groups already wrote, and the top lanes of the launch
        // are never written at all.
        //
        // Measured on an M4 Max, where G is 512: a launch of 1023 threads leaves
        // lane 1022 permanently unwritten, and a launch of 100000 strands its top
        // 160. Worse, an abandoned lane whose expected result happens to be zero
        // reads back as a pass, since a fresh allocation is zero-filled — so the
        // loss is invisible to a naive differential test.
        //
        // thread_position_in_grid is the driver's own answer and stays
        // authoritative under any partitioning, ragged or not.
        return $"  {typeName} {paramName} = " +
            $"({typeName})thread_position_in_grid.x;";
    }

    /// <summary>
    /// Matches the flat field layout of <c>ILGPU.KernelIndex</c> —
    /// <c>{i64 GridIndex, i32 GroupIndex}</c>. Used to decide whether the
    /// first kernel parameter should be filled from Metal's group / thread
    /// builtins or treated as a multi-dim thread coordinate.
    /// </summary>
    private static bool IsKernelIndexStructShape(StructureType st) =>
        st.NumFields == 2
        && !st.HasFlags(TypeFlags.PointerDependent | TypeFlags.ViewDependent)
        && st.Fields[0] is PrimitiveType
            { BasicValueType: BasicValueType.Int64 }
        && st.Fields[1] is PrimitiveType
            { BasicValueType: BasicValueType.Int32 };

    public override bool IsFileScopeAddressSpace(MemoryAddressSpace addressSpace) =>
        addressSpace == MemoryAddressSpace.Constant;

    public override IEnumerable<string> GetKernelBuiltInParameters()
    {
        // Built-ins trail the user's parameters, and only user parameters consume
        // [[buffer(n)]] slots, so the order among these is unconstrained.
        yield return
            "uint3 thread_position_in_threadgroup [[thread_position_in_threadgroup]]";
        yield return
            "uint3 threadgroup_position_in_grid [[threadgroup_position_in_grid]]";
        yield return
            "uint3 threads_per_threadgroup [[threads_per_threadgroup]]";
        yield return
            "uint3 threadgroups_per_grid [[threadgroups_per_grid]]";
        // The driver's own global coordinate. Unlike threads_per_threadgroup, which
        // describes whichever threadgroup happens to be current, this is defined
        // per-thread and stays meaningful in a short final group.
        //
        // What no builtin supplies is the *logical* extent the caller asked for:
        // threadgroups_per_grid and threads_per_threadgroup describe the physical
        // grid, not the count of elements the launch was meant to cover.
        yield return
            "uint3 thread_position_in_grid [[thread_position_in_grid]]";
        // SIMD/warp builtins
        yield return
            "uint thread_index_in_simdgroup [[thread_index_in_simdgroup]]";
        yield return
            "uint simdgroup_index_in_threadgroup [[simdgroup_index_in_threadgroup]]";
        yield return
            "uint threads_per_simdgroup [[threads_per_simdgroup]]";
    }
}

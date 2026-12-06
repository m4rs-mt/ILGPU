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
using ILGPUC.IR.PureValues;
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
            BasicValueType.Float64 => throw DoubleNotSupported(),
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
            ArithmeticBasicValueType.Float64 => throw DoubleNotSupported(),
            ArithmeticBasicValueType.UInt8 => "uchar",
            ArithmeticBasicValueType.UInt16 => "ushort",
            ArithmeticBasicValueType.UInt32 => "uint",
            ArithmeticBasicValueType.UInt64 => "ulong",
            _ => "void"
        };

    /// <inheritdoc/>
    public override bool SupportsFeature(LanguageFeature feature) =>
        feature switch
        {
            // Metal has no generic address space; every pointer is device,
            // threadgroup, thread or constant.
            LanguageFeature.GenericAddressSpace => false,
            LanguageFeature.ConstantAddressSpace => true,
            LanguageFeature.LocalAddressSpace => true,
            LanguageFeature.Atomics => true,
            LanguageFeature.Barriers => true,
            LanguageFeature.InlineFunctions => true,
            // Metal computes wrong results for recursive functions, such as a
            // Fibonacci function calling itself twice
            LanguageFeature.Recursion => false,
            _ => false
        };

    /// <inheritdoc/>
    public override IEnumerable<string> GetHeaderIncludes()
    {
        yield return "#include <metal_stdlib>";
        yield return "using namespace metal;";

        // Scoped memory fences require Metal 3.2; older language versions
        // fall back to a threadgroup barrier with device and threadgroup
        // memory ordering.
        yield return "#if __METAL_VERSION__ >= 320";
        yield return "#define ILGPU_THREAD_FENCE(scope) atomic_thread_fence(" +
            "mem_flags::mem_device | mem_flags::mem_threadgroup, " +
            "memory_order_seq_cst, scope)";
        yield return "#else";
        yield return "#define ILGPU_THREAD_FENCE(scope) threadgroup_barrier(" +
            "mem_flags::mem_device | mem_flags::mem_threadgroup)";
        yield return "#endif";

        // Strong compare-and-swap returning the previous value. Metal only
        // provides the weak variant, which may fail spuriously and reports
        // success as a bool; retry until the comparison genuinely fails or
        // the exchange succeeds.
        foreach (var space in new[] { "device", "threadgroup" })
        {
            yield return
                $"inline int ilgpu_atomic_cas({space} atomic_int* ptr, " +
                "int compare, int value) {";
            yield return "    int expected = compare;";
            yield return "    while (!atomic_compare_exchange_weak_explicit(" +
                "ptr, &expected, value, memory_order_relaxed, " +
                "memory_order_relaxed) && expected == compare) { }";
            yield return "    return expected;";
            yield return "}";
        }

        // Float minimum and maximum with the NaN propagation and the signed zero
        // order of .NET: metal::min and metal::max return the other operand if one
        // is NaN, and either zero for zeros of opposite signs, of which .NET's max
        // returns the positive and min the negative one. Each operand is named once
        // at the call, so nested operations do not repeat each other.
        yield return "template <typename T> inline T ilgpu_min_nan(T x, T y) {";
        yield return "    return metal::isunordered(x, y) ? x + y : " +
            "(x == y ? (metal::signbit(x) ? x : y) : metal::min(x, y));";
        yield return "}";
        yield return "template <typename T> inline T ilgpu_max_nan(T x, T y) {";
        yield return "    return metal::isunordered(x, y) ? x + y : " +
            "(x == y ? (metal::signbit(x) ? y : x) : metal::max(x, y));";
        yield return "}";

        // IEEE 754 remainder, which the Metal standard library lacks. The exact
        // fmod reduces |x| below 2|y| and keeps the parity of the quotient that
        // rounds halfway cases to even; subtracting |y| at most twice from a
        // value within a factor of two of it is exact.
        yield return "inline float ilgpu_remainder(float x, float y) {";
        yield return "    float d = metal::fabs(y);";
        yield return "    float r = metal::fabs(metal::fmod(x, d + d));";
        yield return "    if (r + r > d) {";
        yield return "        r -= d;";
        yield return "        if (r + r >= d) r -= d;";
        yield return "    }";
        yield return "    return metal::signbit(x) ? -r : r;";
        yield return "}";

        // Cube root, which the Metal standard library lacks: the cube root of
        // the magnitude by pow, refined by one Newton step to within 1 ulp
        // (measured on an Apple GPU on random values with exponents from -126
        // to -101 and from -60 to 60),
        // with the sign of the value. Magnitudes below 2^-100 are scaled by
        // 2^102 (the cube of 2^34), so that the cube of the root does not
        // underflow in the Newton step.
        yield return "inline float ilgpu_cbrt(float x) {";
        yield return "    float a = metal::fabs(x);";
        yield return "    bool tiny = a < 0x1p-100f;";
        yield return "    float s = tiny ? a * 0x1p102f : a;";
        yield return "    float t = metal::pow(s, 1.0f / 3.0f);";
        yield return "    if (s != 0.0f && metal::isfinite(s))";
        yield return "        t += metal::fma(-t, t * t, s) / (3.0f * t * t);";
        yield return "    return metal::copysign(tiny ? t * 0x1p-34f : t, x);";
        yield return "}";

        // Correctly rounded half division by a constant divisor c with the
        // single-precision reciprocal r of c. The quotient in single precision
        // is corrected by its exact remainder and rounds to the correctly
        // rounded half quotient. Zeros, infinities and NaN keep the first
        // quotient, whose remainder is zero or not finite.
        yield return "inline half ilgpu_div_half(half x, float c, float r) {";
        yield return "    float a = (float)x;";
        yield return "    float q = a * r;";
        yield return "    float e = metal::fma(-q, c, a);";
        yield return "    return (half)(e != 0.0f && metal::isfinite(e) " +
            "? metal::fma(e, r, q) : q);";
        yield return "}";
    }

    /// <summary>
    /// Disables the multiply-add fusion of the Metal compiler, which fuses
    /// multiplications and additions within an expression by default, if
    /// fusion is turned off. The pragma also applies when the source is
    /// compiled at runtime.
    /// </summary>
    public override IEnumerable<string> GetPragmas(Module module)
    {
        if (module.FusedMultiplyAddMode == FusedMultiplyAddMode.Off)
            yield return "#pragma STDC FP_CONTRACT OFF";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Device output is written through <c>os_log</c>, which requires Metal
    /// 3.2; older language versions fail with an error naming the requirement.
    /// </remarks>
    public override IEnumerable<string> GetDeviceOutputIncludes()
    {
        yield return "#if __METAL_VERSION__ >= 320";
        yield return "#include <metal_logging>";
        yield return "#else";
        yield return "#error \"Interop.Write and Interop.WriteLine require Metal 3.2 " +
            "(os_log)\"";
        yield return "#endif";
    }

    /// <summary>
    /// Creates the compile-time error for 64-bit floats, which Metal does not
    /// support.
    /// </summary>
    private static NotSupportedException DoubleNotSupported() =>
        new("Metal does not support 64-bit floating-point values (double); " +
            "use float instead.");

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
    /// on plain scalar parameters. Buffers of pointers are passed as byte
    /// pointers, as a buffer cannot point to pointers.
    /// </remarks>
    public override string EmitNonFlattenedKernelParam(
        TypeValue type,
        string typeName,
        string paramName,
        int bufferIndex) =>
        type switch
        {
            AddressSpaceType { ElementType: AddressSpaceType } addressType =>
                $"{GetAddressSpaceKeyword(addressType.AddressSpace)} char* " +
                $"{paramName}{PointerBufferSuffix} [[buffer({bufferIndex})]]",
            AddressSpaceType => $"{typeName} {paramName} [[buffer({bufferIndex})]]",
            _ => $"constant {typeName}& {paramName} [[buffer({bufferIndex})]]",
        };

    /// <inheritdoc/>
    /// <remarks>
    /// Converts a buffer of pointers into the parameter of its pointer type.
    /// </remarks>
    public override string? EmitKernelParamPrologue(
        TypeValue type,
        string typeName,
        string paramName) =>
        type is AddressSpaceType { ElementType: AddressSpaceType }
            ? $"  {typeName} {paramName} = " +
                $"({typeName}){paramName}{PointerBufferSuffix};"
            : null;

    /// <inheritdoc/>
    /// <remarks>
    /// In Metal, thread position and group index values are not pre-declared globals.
    /// They must be declared as kernel function parameters with [[attribute]] qualifiers.
    /// All four are emitted unconditionally; unused ones are silently ignored by the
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
    /// <remarks>The thread position attributes are uint.</remarks>
    public override bool HasUnsignedThreadBuiltIns => true;

    /// <inheritdoc/>
    /// <remarks>
    /// At -O2 and above, Apple's GPU compiler drops the stores of a loop that
    /// moves a pointer over a small initialized <c>thread</c> array when it
    /// fully unrolls the loop and the array is read at a dynamic index
    /// afterwards, as in <c>for (int* q = p; q &lt; p + 4; ++q) *q = x;</c> on
    /// a pinned local array: the read returns the initial values. The AIR it
    /// is given is correct; volatile stores keep them.
    /// </remarks>
    public override bool VolatileIndirectLocalStores => true;

    /// <inheritdoc/>
    /// <remarks>
    /// Apple's GPU compiler crashes while creating the pipeline of a kernel
    /// (<c>XPC_ERROR_CONNECTION_INTERRUPTED</c>) that reads or writes a byte at
    /// offset 0 of an int or long <c>thread</c> local holding a value loaded
    /// from memory through a pointer selected between two locals, which are
    /// read as ints through a second pointer: the frontend splits the local
    /// into an 8-bit and a 24-bit part and loads the 24-bit part with
    /// alignment 1. Reading and writing the whole local avoids the split.
    /// Only accesses at constant offsets whose pointers lead back to integer
    /// allocas or their fields are widened. Accesses through helper
    /// parameters, of the elements of local arrays (which the backend emits
    /// as globals, not as allocas) and of non-integer locals stay narrow, so
    /// the compiler may still crash on them.
    /// </remarks>
    public override bool WidensNarrowLocalAccesses => true;

    /// <inheritdoc/>
    public override string? FormatFieldAlignment(int alignment) =>
        $" __attribute__((aligned({alignment})))";

    /// <inheritdoc/>
    public override bool SkipsIndexParameter => true;

    /// <inheritdoc/>
    /// <remarks>
    /// A Metal kernel function takes at most 31 buffer arguments (the
    /// "maximum number of entries in the buffer argument table, per graphics
    /// or kernel function" of the Metal feature set tables, on all GPU
    /// families). Every kernel parameter is one buffer.
    /// </remarks>
    public override KernelParameterLimit? ParameterLimit =>
        new(31, 31, CountsBuffers: true);

    /// <inheritdoc/>
    /// <remarks>
    /// Chunked launches dispatch whole groups, whose extra threads the guard
    /// against the extents skips; 2D and 3D indices are rebuilt from the
    /// linear index with the extents.
    /// </remarks>
    public override string? LaunchExtentTypeName => "long";

    /// <inheritdoc/>
    /// <remarks>
    /// Launches with 32-bit launch indices dispatch exactly their threads; the
    /// kernels of 2D and 3D launches receive their extents nevertheless, to
    /// turn their linear position back into the index.
    /// </remarks>
    public override bool GuardsUnchunkedLaunches => false;

    /// <inheritdoc/>
    /// <remarks>
    /// Metal allows only 31 buffers per kernel.
    /// </remarks>
    public override string? FormatPackedLaunchParameter(int bufferIndex) =>
        $"constant long* {PackedLaunchParameterName} [[buffer({bufferIndex})]]";

    /// <inheritdoc/>
    /// <remarks>
    /// Unchunked launches dispatch exactly the requested number of
    /// threads (<c>dispatchThreads</c> with non-uniform threadgroups), so the
    /// global position comes from <c>thread_position_in_grid</c>. Deriving it
    /// from the threadgroup position and <c>threads_per_threadgroup</c> is
    /// wrong for the last, smaller threadgroup.
    /// </remarks>
    public override string? EmitIndexComputation(
        string typeName,
        string paramName,
        TypeValue indexType,
        EntryPointLaunch launch)
    {
        // KernelIndex (grouped launch) carries {long GridIndex, int GroupIndex}
        // rather than a multi-dimensional thread index. Map the fields
        // directly to Metal's threadgroup / thread-within-threadgroup
        // builtins instead of deriving a global thread coordinate.
        if (launch.HasKernelIndex)
        {
            var lines = new StringBuilder();
            lines.AppendLine($"  {typeName} {paramName};");
            lines.AppendLine(
                $"  {paramName}.Field0 = {GetGroupOffsetPrefix(launch)}" +
                "(long)threadgroup_position_in_grid.x;");
            lines.AppendLine(
                $"  {paramName}.Field1 = (int)thread_position_in_threadgroup.x;");
            return lines.ToString().TrimEnd();
        }

        // Implicitly grouped indices: the linear grid position, widened
        // before the offset of the launch chunk is added; 2D and 3D indices
        // are rebuilt from it
        if (launch.IsLinear)
        {
            return EmitLinearIndexComputation(
                launch,
                typeName,
                paramName,
                indexType,
                "(long)thread_position_in_grid.x",
                "thread_position_in_grid.x");
        }

        return null;
    }

    public override bool OffsetsLocalArrays => true;

    public override bool IsFileScopeAddressSpace(MemoryAddressSpace addressSpace) =>
        addressSpace == MemoryAddressSpace.Constant;

    public override IEnumerable<string> GetKernelBuiltInParameters() =>
        GetBuiltInParameters(readsGroupThreadCount: false);

    /// <inheritdoc/>
    /// <remarks>
    /// Declares <c>threads_per_threadgroup</c> only if the kernel function reads
    /// the number of threads of its group (see
    /// <see cref="MetalIntrinsicEmitter.EmitGroupThreadCount(int)"/>). Only the
    /// group collectives of the kernel function itself read it: those of helper
    /// methods keep the init of their slots, so helpers do not receive it.
    /// </remarks>
    public override IEnumerable<string> GetEntryPointBuiltInParameters(
        Method entryPoint) =>
        GetBuiltInParameters(ReadsGroupThreadCount(entryPoint));

    /// <summary>
    /// Returns the built-in parameter declarations of a kernel.
    /// </summary>
    /// <param name="readsGroupThreadCount">
    /// True if the kernel reads the number of threads of its group.
    /// </param>
    private static IEnumerable<string> GetBuiltInParameters(
        bool readsGroupThreadCount)
    {
        yield return
            "uint3 thread_position_in_grid [[thread_position_in_grid]]";
        yield return
            "uint3 thread_position_in_threadgroup [[thread_position_in_threadgroup]]";
        yield return
            "uint3 threadgroup_position_in_grid [[threadgroup_position_in_grid]]";
        // Group.Dimension (see EmitBlockDim); MSL requires it to have the type of
        // thread_position_in_threadgroup
        yield return
            "uint3 dispatch_threads_per_threadgroup " +
            "[[dispatch_threads_per_threadgroup]]";
        // The number of threads of a group, which is smaller in the last
        // threadgroup of an implicitly grouped launch
        if (readsGroupThreadCount)
        {
            yield return
                "uint3 threads_per_threadgroup [[threads_per_threadgroup]]";
        }
        yield return
            "uint3 threadgroups_per_grid [[threadgroups_per_grid]]";
        // SIMD/warp builtins
        yield return
            "uint thread_index_in_simdgroup [[thread_index_in_simdgroup]]";
        yield return
            "uint simdgroup_index_in_threadgroup [[simdgroup_index_in_threadgroup]]";
        yield return
            "uint threads_per_simdgroup [[threads_per_simdgroup]]";
    }

    /// <summary>
    /// Returns true if the given method reads the number of threads of its group.
    /// </summary>
    private static bool ReadsGroupThreadCount(Method method)
    {
        bool reads = false;
        method.ForEachValue<GroupThreadCountValue>(_ => reads = true);
        return reads;
    }
}

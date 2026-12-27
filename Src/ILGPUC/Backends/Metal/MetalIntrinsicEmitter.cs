// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalIntrinsicEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.PureValues;
using System;

namespace ILGPUC.Backends.Metal;

/// <summary>
/// Intrinsic emitter for Apple Metal Shading Language with type-specific function
/// selection. Metal uses the metal:: namespace prefix for most math functions.
/// </summary>
sealed class MetalIntrinsicEmitter : IntrinsicEmitter
{
    #region Mathematical Operations

    // Metal math functions work for the float types MSL defines (half, float).
    // The compiler selects the appropriate overload based on argument types.
    // Note: MSL has no double-precision type, so Float64 never reaches these.

    /// <inheritdoc/>
    public override string EmitSin(string arg, ArithmeticBasicValueType type) =>
        $"metal::sin({arg})";

    /// <inheritdoc/>
    public override string EmitCos(string arg, ArithmeticBasicValueType type) =>
        $"metal::cos({arg})";

    /// <inheritdoc/>
    public override string EmitTan(string arg, ArithmeticBasicValueType type) =>
        $"metal::tan({arg})";

    /// <inheritdoc/>
    public override string EmitAsin(string arg, ArithmeticBasicValueType type) =>
        $"metal::asin({arg})";

    /// <inheritdoc/>
    public override string EmitAcos(string arg, ArithmeticBasicValueType type) =>
        $"metal::acos({arg})";

    /// <inheritdoc/>
    public override string EmitAtan(string arg, ArithmeticBasicValueType type) =>
        $"metal::atan({arg})";

    /// <inheritdoc/>
    public override string EmitAtan2(string y, string x, ArithmeticBasicValueType type) =>
        $"metal::atan2({y}, {x})";

    /// <inheritdoc/>
    public override string EmitSqrt(string arg, ArithmeticBasicValueType type) =>
        $"metal::sqrt({arg})";

    /// <inheritdoc/>
    public override string EmitRsqrt(string arg, ArithmeticBasicValueType type) =>
        $"metal::rsqrt({arg})";

    /// <inheritdoc/>
    public override string EmitExp(string arg, ArithmeticBasicValueType type) =>
        $"metal::exp({arg})";

    /// <inheritdoc/>
    public override string EmitExp2(string arg, ArithmeticBasicValueType type) =>
        $"metal::exp2({arg})";

    /// <inheritdoc/>
    public override string EmitLog(string arg, ArithmeticBasicValueType type) =>
        $"metal::log({arg})";

    /// <inheritdoc/>
    public override string EmitLog2(string arg, ArithmeticBasicValueType type) =>
        $"metal::log2({arg})";

    /// <inheritdoc/>
    public override string EmitLog10(string arg, ArithmeticBasicValueType type) =>
        $"metal::log10({arg})";

    /// <inheritdoc/>
    public override string EmitPow(string x, string y, ArithmeticBasicValueType type) =>
        $"metal::pow({x}, {y})";

    /// <inheritdoc/>
    public override string EmitAbs(string arg, ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.Float32 or
            ArithmeticBasicValueType.Float64 or
            ArithmeticBasicValueType.Float16 => $"metal::abs({arg})",
            _ => $"metal::abs({arg})"
        };

    /// <inheritdoc/>
    public override string EmitMin(string arg1, string arg2, ArithmeticBasicValueType type) =>
        $"metal::min({arg1}, {arg2})";

    /// <inheritdoc/>
    public override string EmitMax(string arg1, string arg2, ArithmeticBasicValueType type) =>
        $"metal::max({arg1}, {arg2})";

    /// <inheritdoc/>
    public override string EmitFloor(string arg, ArithmeticBasicValueType type) =>
        $"metal::floor({arg})";

    /// <inheritdoc/>
    public override string EmitCeil(string arg, ArithmeticBasicValueType type) =>
        $"metal::ceil({arg})";

    /// <inheritdoc/>
    public override string EmitTrunc(string arg, ArithmeticBasicValueType type) =>
        $"metal::trunc({arg})";

    /// <inheritdoc/>
    public override string EmitRound(string arg, ArithmeticBasicValueType type) =>
        $"metal::round({arg})";

    /// <inheritdoc/>
    public override string EmitClamp(
        string value,
        string min,
        string max,
        ArithmeticBasicValueType type) =>
        $"metal::clamp({value}, {min}, {max})";

    /// <inheritdoc/>
    public override string EmitMultiplyAdd(
        string a,
        string b,
        string c,
        ArithmeticBasicValueType type) =>
        $"metal::fma({a}, {b}, {c})";

    #endregion

    #region Atomic Operations

    /// <inheritdoc/>
    public override string EmitAtomicAdd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace)
    {
        // MSL permits atomic<float> add/sub in the device address space only
        // (through Metal 4.1); compiling atomic_fetch_add_explicit on a
        // threadgroup atomic<float> fails with "no matching function". Guard
        // here, mirroring the compare-exchange rejection further below.
        if (addressSpace == MemoryAddressSpace.Shared
            && type == ArithmeticBasicValueType.Float32)
            throw UnsupportedAtomicOperation("add", type,
                "MSL provides floating-point atomic add/sub in the device "
                + "address space only (through Metal 4.1); shared/threadgroup "
                + "atomic<float> add/sub is unsupported");
        return "atomic_fetch_add_explicit(" +
            $"{AtomicCast(addressSpace, type, "add")}{ptr}, {value}, "
            + "memory_order_relaxed)";
    }

    /// <inheritdoc/>
    public override string EmitAtomicExchange(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        "atomic_exchange_explicit(" +
        $"{AtomicCast(addressSpace, type, "exchange")}{ptr}, {value}, memory_order_relaxed)";

    /// <inheritdoc/>
    public override string EmitAtomicCAS(
        string ptr,
        string compare,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace)
    {
        // MSL's atomic_compare_exchange_* family needs a writable pointer to
        // the expected value; the generated header supplies per-address-space
        // helpers that copy the expected value into a local first.
        ValidateAtomicOperation("cas", type);
        if (addressSpace == MemoryAddressSpace.Shared
            && type == ArithmeticBasicValueType.Float32)
            throw UnsupportedAtomicOperation("cas", type,
                "MSL provides compare-exchange on atomic<float> in the device "
                + "address space only");
        // The helper NAME must carry the same qualifier that AtomicCast
        // stamps onto the pointer argument. Deriving it independently
        // (shared -> threadgroup, everything else -> device) would emit e.g.
        // ilgpu_atomic_cas_device_int((thread atomic_int*), ...) for a
        // thread-local atomic, whose parameter type then mismatches the
        // argument. AtomicCast rejects any space without a declared helper,
        // so the failure surfaces as a compiler diagnostic instead of an
        // opaque MSL semantic-analysis error.
        var qualifier = GetAddressSpaceQualifier(addressSpace);
        var suffix = type switch
        {
            ArithmeticBasicValueType.Int32 => "int",
            ArithmeticBasicValueType.UInt32 => "uint",
            ArithmeticBasicValueType.UInt1 => "bool",
            ArithmeticBasicValueType.Float32 => "float",
            _ => throw new NotSupportedException(
                $"Unsupported atomic element type {type} for compare-exchange.")
        };
        return $"ilgpu_atomic_cas_{qualifier}_{suffix}" +
            $"({AtomicCast(addressSpace, type, "cas")}{ptr}, {compare}, {value})";
    }

    /// <inheritdoc/>
    public override string EmitAtomicMin(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        "atomic_fetch_min_explicit(" +
        $"{AtomicCast(addressSpace, type, "min")}{ptr}, {value}, memory_order_relaxed)";

    /// <inheritdoc/>
    public override string EmitAtomicMax(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        "atomic_fetch_max_explicit(" +
        $"{AtomicCast(addressSpace, type, "max")}{ptr}, {value}, memory_order_relaxed)";

    /// <inheritdoc/>
    public override string EmitAtomicAnd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        "atomic_fetch_and_explicit(" +
        $"{AtomicCast(addressSpace, type, "and")}{ptr}, {value}, memory_order_relaxed)";

    /// <inheritdoc/>
    public override string EmitAtomicOr(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        "atomic_fetch_or_explicit(" +
        $"{AtomicCast(addressSpace, type, "or")}{ptr}, {value}, memory_order_relaxed)";

    /// <inheritdoc/>
    public override string EmitAtomicXor(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        "atomic_fetch_xor_explicit(" +
        $"{AtomicCast(addressSpace, type, "xor")}{ptr}, {value}, memory_order_relaxed)";

    /// <summary>
    /// Builds the leading address-space-qualified pointer cast used inside
    /// every <c>atomic_*_explicit</c> call. Mirrors
    /// <see cref="MetalLanguageConfiguration.GetAddressSpaceKeyword"/> so
    /// shared-memory atomics emit <c>(threadgroup atomic_int*)</c> instead
    /// of the cross-address-space <c>(device atomic_int*)</c> cast that
    /// Metal rejects. Validates the operation/type combination against the
    /// subset of atomics MSL actually provides before building the cast.
    /// </summary>
    private static string AtomicCast(
        MemoryAddressSpace addressSpace,
        ArithmeticBasicValueType type,
        string operation)
    {
        ValidateAtomicOperation(operation, type);
        // MSL permits atomics in the device and threadgroup address spaces
        // only. Validating HERE rather than at each call site covers every
        // atomic_*_explicit family member that funnels through this cast;
        // validating only in EmitAtomicCAS left add/exchange/min/max/and/or/xor
        // free to stamp "(thread atomic_int*)" or "(constant atomic_int*)",
        // which MSL rejects during semantic analysis with an opaque pointer
        // diagnostic instead of a named compiler error.
        var qualifier = GetAddressSpaceQualifier(addressSpace);
        if (qualifier is not ("device" or "threadgroup"))
            throw UnsupportedAtomicOperation(operation, type,
                $"MSL atomics exist in the device and threadgroup address "
                + $"spaces only; '{addressSpace}' is unsupported.");
        return $"({qualifier} {GetAtomicType(type)}*)";
    }

    private static string GetAddressSpaceQualifier(MemoryAddressSpace addressSpace) =>
        addressSpace switch
        {
            MemoryAddressSpace.Shared => "threadgroup",
            MemoryAddressSpace.Local => "thread",
            MemoryAddressSpace.Constant => "constant",
            _ => "device",
        };

    /// <summary>
    /// Rejects atomic operation/type pairs MSL cannot express. The shading
    /// language defines exactly four atomic types (<c>atomic_int</c>,
    /// <c>atomic_uint</c>, <c>atomic_bool</c>, <c>atomic&lt;float&gt;</c>):
    /// there are no <c>atomic_char</c>/<c>atomic_short</c>/<c>atomic_long</c>
    /// types, <c>atomic_ulong</c> supports only max/min modify functions
    /// (MSL 6.16.4.6), and <c>atomic&lt;float&gt;</c> omits min/max and all
    /// bitwise operations.
    /// Booleans arrive as <see cref="ArithmeticBasicValueType.UInt1"/>.
    /// </summary>
    private static void ValidateAtomicOperation(
        string operation,
        ArithmeticBasicValueType type)
    {
        switch (type)
        {
            case ArithmeticBasicValueType.UInt1
                when operation is not ("exchange" or "cas"):
                throw UnsupportedAtomicOperation(operation, type,
                    "atomic_bool provides exchange and compare-exchange only");

            case ArithmeticBasicValueType.Float32
                when operation is not ("add" or "exchange" or "cas"):
                throw UnsupportedAtomicOperation(operation, type,
                    "atomic<float> provides add, exchange, and compare-exchange only");

            case ArithmeticBasicValueType.None
                or ArithmeticBasicValueType.Int8
                or ArithmeticBasicValueType.Int16
                or ArithmeticBasicValueType.Int64
                or ArithmeticBasicValueType.Float16
                or ArithmeticBasicValueType.Float64
                or ArithmeticBasicValueType.UInt8
                or ArithmeticBasicValueType.UInt16
                or ArithmeticBasicValueType.UInt64:
                throw UnsupportedAtomicOperation(operation, type,
                    "the Metal Shading Language defines atomic_int, atomic_uint, "
                    + "atomic_bool, and atomic<float> only; narrower and 64-bit "
                    + "integer atomics have no equivalent (atomic_ulong supports "
                    + "only max/min modify functions per MSL 6.16.4.6, none of "
                    + "which ILGPU exposes)");
        }
    }

    private static NotSupportedException UnsupportedAtomicOperation(
        string operation,
        ArithmeticBasicValueType type,
        string reason) =>
        new($"Atomic '{operation}' on {type} is not supported on Metal: {reason}.");

    /// <inheritdoc/>
    private static string GetAtomicType(ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.Int32 => "atomic_int",
            ArithmeticBasicValueType.UInt32 => "atomic_uint",
            ArithmeticBasicValueType.UInt1 => "atomic_bool",
            ArithmeticBasicValueType.Float32 => "atomic<float>",
            _ => throw new NotSupportedException(
                $"Unsupported atomic element type {type}: the Metal Shading Language "
                + "defines atomic_int, atomic_uint, atomic_bool, and atomic<float> only."),
        };

    #endregion

    #region Bit-Reinterpret Casts

    /// <inheritdoc/>
    public override string EmitFloatAsInt(
        string arg,
        BasicValueType sourceType,
        BasicValueType targetType) =>
        sourceType switch
        {
            BasicValueType.Float32 => $"as_type<int>({arg})",
            // MSL defines no double-precision type, so Float64 never reaches here.
            _ => throw new NotSupportedException(
                $"Float-as-int reinterpret not supported for source {sourceType}")
        };

    /// <inheritdoc/>
    public override string EmitIntAsFloat(
        string arg,
        BasicValueType sourceType,
        BasicValueType targetType) =>
        targetType switch
        {
            BasicValueType.Float32 => $"as_type<float>({arg})",
            // MSL defines no double-precision type, so Float64 never reaches here.
            _ => throw new NotSupportedException(
                $"Int-as-float reinterpret not supported for target {targetType}")
        };

    #endregion

    #region Synchronization

    /// <inheritdoc/>
    public override string EmitBarrier() =>
        "threadgroup_barrier(mem_flags::mem_threadgroup)";

    /// <summary>
    /// Legacy scope-blind device fence. Superseded by
    /// <see cref="EmitMemoryFenceStatement"/>, which is the path the expression
    /// emitter takes; kept for callers that ask for a fence without a scope.
    /// </summary>
    public override string EmitMemoryFence() =>
        "threadgroup_barrier(mem_flags::mem_device)";

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// MSL 3.2 added a real, non-participating fence
    /// (<c>atomic_thread_fence</c>, MSL 4.1 sec. 6.16.3). It is
    /// preferred here because <c>threadgroup_barrier</c> is collective: lowering it
    /// into a divergent branch leaves the arriving threads spinning forever, which
    /// surfaces as a hung kernel. The fence is therefore selected whenever the
    /// toolchain advertises MSL 3.2 or newer, decided at compile time by the
    /// preprocessor rather than by the compiler, so the same source still builds on
    /// older toolchains - there it falls back to the collective barrier, which still
    /// requires every thread of the threadgroup to arrive.
    /// </para>
    /// <para>
    /// Scopes: a group-level barrier only needs threadgroup visibility, whereas
    /// device- and system-level barriers flush device-visible storage. MSL exposes no
    /// scope wider than <c>thread_scope_device</c>, so SystemLevel degrades to the
    /// device scope.
    /// </para>
    /// </remarks>
    public override string EmitMemoryFenceStatement(MemoryBarrierKind kind)
    {
        var groupLevel = kind == MemoryBarrierKind.GroupLevel;
        var flags = groupLevel
            ? "mem_flags::mem_threadgroup"
            : "mem_flags::mem_device";
        var scope = groupLevel
            ? "thread_scope_threadgroup"
            : "thread_scope_device";

        // MSL 6.16.3 ties atomic_thread_fence to the GPU family, not the
        // language-standard version ("All OS: Metal 3.2 and later support
        // atomic_thread_fence for Apple silicon"), so the __METAL_VERSION__
        // test above is a pragmatic approximation: an Intel-Mac host on a
        // modern toolchain satisfies the guard yet lacks the fence.
        // Architectural macros (__aarch64__ and friends) are NOT predefined
        // in Metal compilation units — verified empirically with xcrun metal
        // — so conjuncting them would silently disable the fence everywhere
        // and reinstate the collective-barrier hang hazard. The viable
        // refinement is a host-supplied -D define driven by the accelerator's
        // MetalGPUFamily, which
        // Src/ILGPU/Runtime/Metal/MetalAcceleratorCapabilities.cs already
        // exposes.
        return "#if __METAL_VERSION__ >= 320\n"
            + $"    atomic_thread_fence({flags}, memory_order_seq_cst, {scope});\n"
            + "#else\n"
            + $"    threadgroup_barrier({flags});\n"
            + "#endif";
    }

    #endregion

    #region Warp/Wave Primitives

    /// <inheritdoc/>
    public override string EmitShuffle(
        string variable,
        string origin,
        ShuffleKind kind,
        ArithmeticBasicValueType type)
    {
        // Metal uses simd_ prefix for SIMD group operations
        var intrinsic = kind switch
        {
            ShuffleKind.Generic => "simd_shuffle",
            ShuffleKind.Down => "simd_shuffle_down",
            ShuffleKind.Up => "simd_shuffle_up",
            ShuffleKind.Xor => "simd_shuffle_xor",
            _ => throw new ArgumentException($"Unknown shuffle kind: {kind}")
        };

        return $"{intrinsic}({variable}, {origin})";
    }

    /// <inheritdoc/>
    public override string EmitBroadcast(
        string variable,
        string origin,
        BroadcastKind kind,
        ArithmeticBasicValueType type)
    {
        // Broadcast at SIMD group (warp) level
        if (kind == BroadcastKind.WarpLevel)
            return $"simd_broadcast({variable}, {origin})";

        // Group-level broadcast not directly supported
        throw new NotSupportedException(
            "Group-level broadcast requires threadgroup memory and is not supported as "
            + "a direct intrinsic.");
    }

    /// <inheritdoc/>
    public override string EmitWarpReduce(
        string variable,
        BinaryArithmeticKind operation,
        WarpReduceKind kind,
        ArithmeticBasicValueType type)
    {
        // Metal simd_ reduce functions are inherently all-reduce (all lanes
        // receive the result), so both Reduce and AllReduce map to the same call.
        var intrinsic = operation switch
        {
            BinaryArithmeticKind.Add => "simd_sum",
            BinaryArithmeticKind.Min => "simd_min",
            BinaryArithmeticKind.Max => "simd_max",
            BinaryArithmeticKind.And => "simd_and",
            BinaryArithmeticKind.Or => "simd_or",
            BinaryArithmeticKind.Xor => "simd_xor",
            BinaryArithmeticKind.Mul => "simd_product",
            _ => throw new NotSupportedException(
                $"Warp reduce operation {operation} is not supported on Metal")
        };

        return $"{intrinsic}({variable})";
    }

    /// <inheritdoc/>
    public override string EmitWarpScan(
        string variable,
        BinaryArithmeticKind operation,
        WarpScanKind kind,
        ArithmeticBasicValueType type)
    {
        var prefix = kind == WarpScanKind.Inclusive
            ? "simd_prefix_inclusive"
            : "simd_prefix_exclusive";

        var intrinsic = operation switch
        {
            BinaryArithmeticKind.Add => $"{prefix}_sum",
            BinaryArithmeticKind.Mul => $"{prefix}_product",
            _ => throw new NotSupportedException(
                $"Warp scan operation {operation} is not supported on Metal")
        };

        return $"{intrinsic}({variable})";
    }

    #endregion

    #region Thread/Block Identification

    /// <inheritdoc/>
    public override string EmitLaneIdx(int dimension) =>
        dimension == 0 ? "thread_index_in_simdgroup" : "0";

    /// <inheritdoc/>
    public override string EmitWarpIdx(int dimension) =>
        dimension == 0 ? "simdgroup_index_in_threadgroup" : "0";

    /// <inheritdoc/>
    public override string EmitWarpDim(int dimension) =>
        dimension == 0 ? "threads_per_simdgroup" : "1";

    /// <inheritdoc/>
    public override string EmitThreadIdx(int dimension) =>
        $"thread_position_in_threadgroup.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    public override string EmitBlockIdx(int dimension) =>
        $"threadgroup_position_in_grid.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    public override string EmitBlockDim(int dimension) =>
        $"threads_per_threadgroup.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    public override string EmitGridDim(int dimension) =>
        $"threadgroups_per_grid.{GetDimensionChar(dimension)}";

    private static char GetDimensionChar(int dimension) => dimension switch
    {
        0 => 'x',
        1 => 'y',
        2 => 'z',
        _ => throw new ArgumentOutOfRangeException(nameof(dimension))
    };

    #endregion

    #region Debug and Utility

    /// <inheritdoc/>
    public override string EmitPrintf(string format, params string[] args) =>
        throw new NotSupportedException("Metal does not support device-side printf. " +
        "Use a device buffer for debug output.");

    /// <inheritdoc/>
    public override string EmitAssert(string condition, string? message = null)
    {
        // MSL offers no assertion facility: there is no assert macro, no trap
        // instruction, and the os_log constructors reject string literals in
        // kernel code. Assertions are therefore dropped at code-generation
        // time; SupportsAssert reports false so callers can detect the gap.
        //
        // The message rides along inside a C-style comment, so it has to be
        // neutralised first. A "*/" in the text would close the comment early
        // and spill the remainder into the shader as stray tokens, and a line
        // break would split the enclosing if-statement across lines.
        string? sanitized = message?
            .Replace("*/", "  ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');

        return sanitized is null
            ? $"if (!({condition})) {{ /* assertion dropped on Metal */ }}"
            : $"if (!({condition})) {{ /* assertion dropped on Metal: {sanitized} */ }}";
    }

    /// <inheritdoc/>
    public override bool SupportsPrintf => false;

    /// <inheritdoc/>
    public override bool SupportsAssert => false;

    #endregion

    #region Constant Emission

    /// <inheritdoc/>
    public override string EmitHalfConstant(ushort rawBits) =>
        $"as_type<half>((ushort)0x{rawBits:X4})";

    #endregion
}

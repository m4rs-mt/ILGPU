// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CUDAIntrinsicEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.PureValues;
using System;

namespace ILGPUC.Backends.Cuda;

/// <summary>
/// Intrinsic emitter for NVIDIA CUDA with type-specific function selection.
/// </summary>
sealed class CudaIntrinsicEmitter : IntrinsicEmitter
{
    #region Warp Mask

    /// <summary>
    /// The name of the device function (defined in the header of the generated
    /// source) that returns the participation mask of the calling thread's warp.
    /// </summary>
    public const string WarpMaskFunction = "ilgpu_warp_mask";

    /// <summary>
    /// The participation mask of the warp-level <c>_sync</c> intrinsics: all lanes
    /// of the calling thread's warp that exist in its block.
    /// </summary>
    /// <remarks>
    /// The mask follows from the launched block size, so it is the same for every
    /// lane of the warp: <c>0xffffffff</c> for full warps and the leading lanes
    /// for a partial last warp, e.g. blocks smaller than a warp, which
    /// auto-grouped launches of small extents produce. <c>__activemask()</c>
    /// is not an alternative: it reports the lanes that happen to be converged
    /// and does not guarantee reconvergence under independent thread scheduling
    /// (Volta and newer), so a mask derived from it can silently exclude lanes
    /// that are supposed to take part.
    /// </remarks>
    private const string WarpMask = WarpMaskFunction + "()";

    #endregion

    #region Mathematical Operations

    /// <inheritdoc/>
    public override string EmitSin(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"sin({arg})" : $"sinf({arg})";

    /// <inheritdoc/>
    public override string EmitCos(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"cos({arg})" : $"cosf({arg})";

    /// <inheritdoc/>
    public override string EmitTan(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"tan({arg})" : $"tanf({arg})";

    /// <inheritdoc/>
    public override string EmitAsin(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"asin({arg})" : $"asinf({arg})";

    /// <inheritdoc/>
    public override string EmitAcos(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"acos({arg})" : $"acosf({arg})";

    /// <inheritdoc/>
    public override string EmitAtan(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"atan({arg})" : $"atanf({arg})";

    /// <inheritdoc/>
    public override string EmitAtan2(string y, string x, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"atan2({y}, {x})" : $"atan2f({y}, {x})";

    /// <inheritdoc/>
    public override string EmitSqrt(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"sqrt({arg})" : $"sqrtf({arg})";

    /// <inheritdoc/>
    public override string EmitRsqrt(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"rsqrt({arg})" : $"rsqrtf({arg})";

    /// <inheritdoc/>
    public override string EmitExp(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"exp({arg})" : $"expf({arg})";

    /// <inheritdoc/>
    public override string EmitExp2(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"exp2({arg})" : $"exp2f({arg})";

    /// <inheritdoc/>
    public override string EmitLog(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"log({arg})" : $"logf({arg})";

    /// <inheritdoc/>
    public override string EmitLog2(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"log2({arg})" : $"log2f({arg})";

    /// <inheritdoc/>
    public override string EmitLog10(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"log10({arg})" : $"log10f({arg})";

    /// <inheritdoc/>
    public override string EmitPow(string x, string y, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"pow({x}, {y})" : $"powf({x}, {y})";

    /// <inheritdoc/>
    public override string? EmitFloatRem(
        string x,
        string y,
        ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"fmod({x}, {y})" : $"fmodf({x}, {y})";

    /// <inheritdoc/>
    public override string EmitPopCount(string arg, ArithmeticBasicValueType type) =>
        Is64BitInteger(type) ? $"__popcll({arg})" : $"__popc({arg})";

    /// <inheritdoc/>
    public override string EmitLeadingZeroCount(
        string arg,
        ArithmeticBasicValueType type) =>
        Is64BitInteger(type) ? $"__clzll({arg})" : $"__clz({arg})";

    /// <inheritdoc/>
    /// <remarks>
    /// There is no trailing-zero intrinsic; <c>__ffs</c> returns the 1-based
    /// position of the lowest set bit, or 0 for zero.
    /// </remarks>
    public override string EmitTrailingZeroCount(
        string arg,
        ArithmeticBasicValueType type) =>
        Is64BitInteger(type)
            ? $"({arg} == 0 ? 64 : __ffsll({arg}) - 1)"
            : $"({arg} == 0 ? 32 : __ffs({arg}) - 1)";

    /// <inheritdoc/>
    /// <remarks>
    /// There is no abs overload for signed char and short: their values are
    /// promoted to int, so the results are cast back to the small types.
    /// Otherwise, the Abs of a minimum value would be 128 or 32768 when it is
    /// widened or compared instead of wrapping around to the minimum value.
    /// </remarks>
    public override string EmitAbs(string arg, ArithmeticBasicValueType type) => type switch
    {
        ArithmeticBasicValueType.Float64 => $"fabs({arg})",
        ArithmeticBasicValueType.Float32 => $"fabsf({arg})",
        // Half values are widened to float before they reach the intrinsics, so a
        // half operand here is a missing widening: do not fall back to abs()
        ArithmeticBasicValueType.Float16 => throw new NotSupportedException(
            "Half values have no abs intrinsic: they are widened to float first."),
        ArithmeticBasicValueType.Int64 => $"llabs({arg})",
        ArithmeticBasicValueType.Int8 => $"(signed char)abs({arg})",
        ArithmeticBasicValueType.Int16 => $"(short)abs({arg})",
        ArithmeticBasicValueType.UInt8 or ArithmeticBasicValueType.UInt16 or
        ArithmeticBasicValueType.UInt32 or ArithmeticBasicValueType.UInt64 => arg,
        _ => $"abs({arg})"
    };

    /// <inheritdoc/>
    public override string EmitMin(string arg1, string arg2, ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.Float64 => $"fmin({arg1}, {arg2})",
            ArithmeticBasicValueType.Float32 => $"fminf({arg1}, {arg2})",
            ArithmeticBasicValueType.Int64 => $"llmin({arg1}, {arg2})",
            ArithmeticBasicValueType.UInt64 => $"ullmin({arg1}, {arg2})",
            ArithmeticBasicValueType.UInt32 => $"umin({arg1}, {arg2})",
            ArithmeticBasicValueType.UInt8 or ArithmeticBasicValueType.UInt16 =>
                EmitSmallUnsignedMinMax("min", arg1, arg2, type),
            _ => $"min({arg1}, {arg2})"
        };

    /// <inheritdoc/>
    public override string EmitMax(string arg1, string arg2, ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.Float64 => $"fmax({arg1}, {arg2})",
            ArithmeticBasicValueType.Float32 => $"fmaxf({arg1}, {arg2})",
            ArithmeticBasicValueType.Int64 => $"llmax({arg1}, {arg2})",
            ArithmeticBasicValueType.UInt64 => $"ullmax({arg1}, {arg2})",
            ArithmeticBasicValueType.UInt32 => $"umax({arg1}, {arg2})",
            ArithmeticBasicValueType.UInt8 or ArithmeticBasicValueType.UInt16 =>
                EmitSmallUnsignedMinMax("max", arg1, arg2, type),
            _ => $"max({arg1}, {arg2})"
        };

    /// <summary>
    /// Emits min or max of byte or ushort values. These values are stored in
    /// signed variables, and CUDA has no min/max overloads for the small types,
    /// so <c>min(a, b)</c> promotes them to int with their sign extended and
    /// compares signed: a byte 200 is stored as -56 and is less than 10. Both
    /// operands are cast to the unsigned type, which promotes them to int with
    /// zero extension and selects <c>min(int, int)</c>. Its int result is cast
    /// back to the signed storage type, so that a conversion that extends the
    /// sign, such as <c>(sbyte)Math.Max(a, b)</c>, sees -56 instead of 200.
    /// </summary>
    private static string EmitSmallUnsignedMinMax(
        string function,
        string arg1,
        string arg2,
        ArithmeticBasicValueType type)
    {
        var (typeName, storageTypeName) = type == ArithmeticBasicValueType.UInt8
            ? ("unsigned char", "signed char")
            : ("unsigned short", "short");
        return $"({storageTypeName}){function}(({typeName})({arg1}), " +
            $"({typeName})({arg2}))";
    }

    /// <inheritdoc/>
    public override string EmitFloor(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"floor({arg})" : $"floorf({arg})";

    /// <inheritdoc/>
    public override string EmitCeil(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"ceil({arg})" : $"ceilf({arg})";

    /// <inheritdoc/>
    public override string EmitTruncate(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"trunc({arg})" : $"truncf({arg})";

    /// <inheritdoc/>
    public override string EmitRoundToEven(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"rint({arg})" : $"rintf({arg})";

    /// <inheritdoc/>
    public override string EmitRoundAwayFromZero(
        string arg,
        ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"round({arg})" : $"roundf({arg})";

    /// <inheritdoc/>
    public override string EmitCbrt(string arg, ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"cbrt({arg})" : $"cbrtf({arg})";

    /// <inheritdoc/>
    public override string? EmitSinCos(
        string arg,
        string sinVariable,
        string cosVariable,
        ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64
            ? $"sincos({arg}, &{sinVariable}, &{cosVariable});"
            : $"sincosf({arg}, &{sinVariable}, &{cosVariable});";

    /// <inheritdoc/>
    public override string EmitMultiplyAdd(
        string a,
        string b,
        string c,
        ArithmeticBasicValueType type) =>
        type == ArithmeticBasicValueType.Float64 ? $"fma({a}, {b}, {c})" : $"fmaf({a}, {b}, {c})";

    #endregion

    #region Atomic Operations

    // Unsigned values are stored in signed variables; the bitwise atomics
    // operate on the same bits for both. Min/max select the unsigned
    // overloads explicitly. Atomics without a native instruction (e.g. float
    // min/max) are lowered to compare-and-swap loops before code generation.

    /// <inheritdoc/>
    public override string EmitAtomicAdd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        type switch
        {
            ArithmeticBasicValueType.Float32 => $"atomicAdd((float*)({ptr}), {value})",
            ArithmeticBasicValueType.Float64 => $"atomicAdd((double*)({ptr}), {value})",
            _ => EmitIntegerAtomic("atomicAdd", ptr, value, type, "add"),
        };

    /// <inheritdoc/>
    public override string EmitAtomicExchange(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        type switch
        {
            ArithmeticBasicValueType.Float32 => $"atomicExch((float*)({ptr}), {value})",
            _ => EmitIntegerAtomic("atomicExch", ptr, value, type, "exchange"),
        };

    /// <inheritdoc/>
    public override string EmitAtomicCAS(
        string ptr,
        string compare,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        type switch
        {
            ArithmeticBasicValueType.Float32 =>
                $"__int_as_float(atomicCAS((int*)({ptr}), " +
                $"__float_as_int({compare}), __float_as_int({value})))",
            ArithmeticBasicValueType.Float64 =>
                "__longlong_as_double((long long)atomicCAS(" +
                $"(unsigned long long*)({ptr}), " +
                $"(unsigned long long)__double_as_longlong({compare}), " +
                $"(unsigned long long)__double_as_longlong({value})))",
            ArithmeticBasicValueType.Int32 or ArithmeticBasicValueType.UInt32 =>
                $"atomicCAS((int*)({ptr}), {compare}, {value})",
            ArithmeticBasicValueType.Int64 or ArithmeticBasicValueType.UInt64 =>
                $"atomicCAS((unsigned long long*)({ptr}), " +
                $"(unsigned long long)({compare}), (unsigned long long)({value}))",
            _ => throw new NotSupportedException(
                $"Atomic compare-exchange is not supported for type {type} in CUDA")
        };

    /// <inheritdoc/>
    public override string EmitAtomicMin(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("atomicMin", ptr, value, type, "min", signed: true);

    /// <inheritdoc/>
    public override string EmitAtomicMax(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("atomicMax", ptr, value, type, "max", signed: true);

    /// <inheritdoc/>
    public override string EmitAtomicAnd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("atomicAnd", ptr, value, type, "and");

    /// <inheritdoc/>
    public override string EmitAtomicOr(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("atomicOr", ptr, value, type, "or");

    /// <inheritdoc/>
    public override string EmitAtomicXor(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("atomicXor", ptr, value, type, "xor");

    /// <summary>
    /// Emits an integer atomic. 64-bit operations use the
    /// <c>unsigned long long</c> overloads, except for signed min/max which
    /// use <c>long long</c>; unsigned 32-bit min/max use <c>unsigned int</c>.
    /// </summary>
    private static string EmitIntegerAtomic(
        string function,
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        string operation,
        bool signed = false)
    {
        var typeName = type switch
        {
            ArithmeticBasicValueType.Int32 => "int",
            ArithmeticBasicValueType.UInt32 => signed ? "unsigned int" : "int",
            ArithmeticBasicValueType.Int64 =>
                signed ? "long long" : "unsigned long long",
            ArithmeticBasicValueType.UInt64 => "unsigned long long",
            _ => throw new NotSupportedException(
                $"Atomic {operation} is not supported for type {type} in CUDA")
        };
        return $"{function}(({typeName}*)({ptr}), ({typeName})({value}))";
    }

    #endregion

    #region Bit-Reinterpret Casts

    /// <inheritdoc/>
    public override string EmitFloatAsInt(
        string arg,
        BasicValueType sourceType,
        BasicValueType targetType) =>
        sourceType switch
        {
            BasicValueType.Float16 => $"__half_as_short({arg})",
            BasicValueType.Float32 => $"__float_as_int({arg})",
            BasicValueType.Float64 => $"__double_as_longlong({arg})",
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
            BasicValueType.Float16 => $"__short_as_half({arg})",
            BasicValueType.Float32 => $"__int_as_float({arg})",
            BasicValueType.Float64 => $"__longlong_as_double({arg})",
            _ => throw new NotSupportedException(
                $"Int-as-float reinterpret not supported for target {targetType}")
        };

    #endregion

    #region Synchronization

    /// <inheritdoc/>
    public override string EmitBarrier() => "__syncthreads()";

    /// <inheritdoc/>
    public override string EmitMemoryFence() => "__threadfence()";

    /// <inheritdoc/>
    public override string EmitWarpBarrier() => "__syncwarp()";

    /// <inheritdoc/>
    public override string EmitMemoryFence(MemoryBarrierKind kind) =>
        kind switch
        {
            MemoryBarrierKind.GroupLevel => "__threadfence_block()",
            MemoryBarrierKind.SystemLevel => "__threadfence_system()",
            _ => "__threadfence()",
        };

    /// <inheritdoc/>
    /// <remarks>
    /// The warp votes synchronize the lanes but do not order memory, so the warp
    /// forms put the warp barrier in front of the vote. Every lane of the warp
    /// calls a <c>Warp</c> predicate barrier, so after <c>__syncwarp()</c> every
    /// lane that has not exited executes the vote, and the vote names the lanes of
    /// the warp that exist in the block (see <see cref="WarpMask"/>) instead of
    /// the lanes that <c>__activemask()</c> reports as converged. The votes that
    /// the compiler creates go through <see cref="EmitWarpVote"/>.
    /// </remarks>
    public override string EmitPredicateBarrier(
        string predicate,
        PredicateBarrierKind kind,
        PredicateBarrierPredicateKind predicateKind)
    {
        if (kind == PredicateBarrierKind.GroupLevel)
        {
            return predicateKind switch
            {
                PredicateBarrierPredicateKind.PopCount =>
                    $"__syncthreads_count({predicate})",
                PredicateBarrierPredicateKind.And =>
                    $"(__syncthreads_and({predicate}) != 0)",
                _ => $"(__syncthreads_or({predicate}) != 0)",
            };
        }
        var vote = predicateKind switch
        {
            PredicateBarrierPredicateKind.PopCount =>
                $"__popc(__ballot_sync({WarpMask}, {predicate}))",
            PredicateBarrierPredicateKind.And =>
                $"(__all_sync({WarpMask}, {predicate}) != 0)",
            _ => $"(__any_sync({WarpMask}, {predicate}) != 0)",
        };
        return $"({EmitWarpBarrier()}, {vote})";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The compiler also votes in partial warps and over the lanes that execute
    /// the lowered operation, so its votes name the lanes of <c>__activemask()</c>:
    /// a full-warp mask is undefined if a lane that has not exited does not execute
    /// the vote. The votes order no memory, so no warp barrier comes first.
    /// </remarks>
    public override string EmitWarpVote(
        string predicate,
        PredicateBarrierPredicateKind predicateKind) =>
        predicateKind switch
        {
            PredicateBarrierPredicateKind.PopCount =>
                $"__popc(__ballot_sync(__activemask(), {predicate}))",
            // The lanes below this lane, which the X thread index does not give
            // in blocks of several rows
            PredicateBarrierPredicateKind.ExclusivePopCount =>
                $"__popc(__ballot_sync(__activemask(), {predicate}) & " +
                $"{CudaLanguageConfiguration.LaneMaskLt}())",
            PredicateBarrierPredicateKind.And =>
                $"(__all_sync(__activemask(), {predicate}) != 0)",
            _ => $"(__any_sync(__activemask(), {predicate}) != 0)",
        };

    #endregion

    #region Warp/Wave Primitives

    /// <inheritdoc/>
    public override string EmitShuffle(
        string variable,
        string origin,
        ShuffleKind kind,
        ArithmeticBasicValueType type)
    {
        // CUDA uses __shfl_sync variants, whose mask names the participating lanes
        var intrinsic = kind switch
        {
            ShuffleKind.Generic => "__shfl_sync",
            ShuffleKind.Down => "__shfl_down_sync",
            ShuffleKind.Up => "__shfl_up_sync",
            ShuffleKind.Xor => "__shfl_xor_sync",
            _ => throw new ArgumentException($"Unknown shuffle kind: {kind}")
        };

        // The mask holds the lanes of the warp that exist in the block: a mask
        // with lanes of a partial-warp block (block size < warpSize, common with
        // auto-grouped launches at small extents) that do not exist is undefined
        // behaviour (see WarpMask)
        return $"{intrinsic}({WarpMask}, {variable}, {origin})";
    }

    /// <inheritdoc/>
    public override string EmitBroadcast(
        string variable,
        string origin,
        BroadcastKind kind,
        ArithmeticBasicValueType type)
    {
        // Broadcast is shuffle with all threads reading from the same source
        // For warp-level: use __shfl_sync
        // For group-level: would need shared memory (not commonly supported as intrinsic)
        if (kind == BroadcastKind.WarpLevel)
            return $"__shfl_sync({WarpMask}, {variable}, {origin})";

        // Group-level broadcast not directly supported in CUDA
        throw new NotSupportedException(
            "Group-level broadcast requires shared memory and is not supported as a "
            + "direct intrinsic.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// <c>__reduce_*_sync</c> (sm_80 and newer) of 32-bit integers, which gives
    /// every lane the result: the minimum and maximum have signed and unsigned
    /// overloads, the bitwise operations only unsigned ones. The other
    /// reductions are lowered to shuffles before code generation.
    /// </remarks>
    public override string EmitWarpReduce(
        string variable,
        BinaryArithmeticKind operation,
        WarpReduceKind kind,
        ArithmeticBasicValueType type)
    {
        var name = operation switch
        {
            BinaryArithmeticKind.Add => "add",
            BinaryArithmeticKind.Min => "min",
            BinaryArithmeticKind.Max => "max",
            BinaryArithmeticKind.And => "and",
            BinaryArithmeticKind.Or => "or",
            BinaryArithmeticKind.Xor => "xor",
            _ => null,
        };
        if (name is null ||
            type is not (ArithmeticBasicValueType.Int32 or
                ArithmeticBasicValueType.UInt32))
        {
            throw new NotSupportedException(
                "Warp reduce/scan must be lowered to shuffles before codegen");
        }

        // The block warp mask names the lanes of the warp, as the shuffles do:
        // __activemask() would name only the lanes that happen to be converged
        var call = $"__reduce_{name}_sync({WarpMask}, ";
        bool unsigned = type == ArithmeticBasicValueType.UInt32 ||
            operation is BinaryArithmeticKind.And or BinaryArithmeticKind.Or or
                BinaryArithmeticKind.Xor;
        return unsigned
            ? $"((int){call}(unsigned int)({variable})))"
            : $"{call}{variable})";
    }

    /// <inheritdoc/>
    public override string EmitWarpScan(
        string variable,
        BinaryArithmeticKind operation,
        WarpScanKind kind,
        ArithmeticBasicValueType type) =>
        throw new NotSupportedException(
            "Warp reduce/scan must be lowered to shuffles before codegen");

    #endregion

    #region Thread/Block Identification

    /// <inheritdoc/>
    /// <remarks>
    /// CUDA has no <c>__lane_id()</c> built-in (that is a HIP/ROCm
    /// extension). The portable CUDA expression for the lane index
    /// within a warp is <c>(threadIdx.x &amp; (warpSize - 1))</c>,
    /// which assumes the warp lies on the x dimension — true for every
    /// kernel ILGPU currently supports.
    /// </remarks>
    public override string EmitLaneIdx(int dimension) =>
        dimension == 0 ? "(threadIdx.x & (warpSize - 1))" : "0";

    /// <inheritdoc/>
    public override string EmitWarpIdx(int dimension) =>
        dimension == 0 ? "(threadIdx.x / warpSize)" : "0";

    /// <inheritdoc/>
    public override string EmitWarpDim(int dimension) =>
        dimension == 0 ? "warpSize" : "1";

    /// <inheritdoc/>
    public override string EmitThreadIdx(int dimension) =>
        $"threadIdx.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    public override string EmitBlockIdx(int dimension) =>
        $"blockIdx.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    public override string EmitBlockDim(int dimension) =>
        $"blockDim.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    public override string EmitGridDim(int dimension) =>
        $"gridDim.{GetDimensionChar(dimension)}";

    /// <inheritdoc/>
    private static char GetDimensionChar(int dimension) => dimension switch
    {
        0 => 'x',
        1 => 'y',
        2 => 'z',
        _ => throw new ArgumentOutOfRangeException(nameof(dimension))
    };

    #endregion

    #region Inline Assembly

    /// <inheritdoc/>
    public override bool SupportsInlinePTX => true;

    #endregion

    #region Constant Emission

    /// <inheritdoc/>
    public override string EmitHalfConstant(ushort rawBits) =>
        $"__ushort_as_half(0x{rawBits:X4})";

    #endregion
}

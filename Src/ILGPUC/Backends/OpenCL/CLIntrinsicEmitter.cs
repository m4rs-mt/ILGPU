// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CLIntrinsicEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPU.Runtime.OpenCL;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.PureValues;
using System;

namespace ILGPUC.Backends.OpenCL;

/// <summary>
/// Intrinsic emitter for OpenCL C with type-specific function selection.
/// OpenCL uses overloaded built-in functions that work for all float types.
/// </summary>
/// <param name="vendor">The vendor whose intrinsics the generated code uses.</param>
/// <param name="cVersion">
/// The OpenCL C version of the generated code. Below OpenCL C 2.0, the built-in
/// functions that OpenCL C 2.0 introduced are not used.
/// </param>
sealed class CLIntrinsicEmitter(CLVendor vendor, CLCVersion cVersion) : IntrinsicEmitter
{
    /// <summary>
    /// True if the generated code may use the built-in functions of OpenCL C 2.0.
    /// </summary>
    private readonly bool _hasCL20BuiltIns = cVersion >= CLCVersion.CL20;

    #region Mathematical Operations

    // OpenCL math functions are overloaded for all float types

    /// <inheritdoc/>
    public override string EmitSin(string arg, ArithmeticBasicValueType type) => $"sin({arg})";

    /// <inheritdoc/>
    public override string EmitCos(string arg, ArithmeticBasicValueType type) => $"cos({arg})";

    /// <inheritdoc/>
    public override string EmitTan(string arg, ArithmeticBasicValueType type) => $"tan({arg})";

    /// <inheritdoc/>
    public override string EmitAsin(string arg, ArithmeticBasicValueType type) => $"asin({arg})";

    /// <inheritdoc/>
    public override string EmitAcos(string arg, ArithmeticBasicValueType type) => $"acos({arg})";

    /// <inheritdoc/>
    public override string EmitAtan(string arg, ArithmeticBasicValueType type) => $"atan({arg})";

    /// <inheritdoc/>
    public override string EmitAtan2(string y, string x, ArithmeticBasicValueType type) =>
        $"atan2({y}, {x})";

    /// <inheritdoc/>
    public override string EmitSqrt(string arg, ArithmeticBasicValueType type) => $"sqrt({arg})";

    /// <inheritdoc/>
    public override string EmitRsqrt(string arg, ArithmeticBasicValueType type) => $"rsqrt({arg})";

    /// <inheritdoc/>
    public override string EmitExp(string arg, ArithmeticBasicValueType type) => $"exp({arg})";

    /// <inheritdoc/>
    public override string EmitExp2(string arg, ArithmeticBasicValueType type) => $"exp2({arg})";

    /// <inheritdoc/>
    public override string EmitLog(string arg, ArithmeticBasicValueType type) => $"log({arg})";

    /// <inheritdoc/>
    public override string EmitLog2(string arg, ArithmeticBasicValueType type) => $"log2({arg})";

    /// <inheritdoc/>
    public override string EmitLog10(string arg, ArithmeticBasicValueType type) => $"log10({arg})";

    /// <inheritdoc/>
    public override string EmitPow(string x, string y, ArithmeticBasicValueType type) =>
        $"pow({x}, {y})";

    /// <inheritdoc/>
    public override string? EmitFloatRem(
        string x,
        string y,
        ArithmeticBasicValueType type) =>
        $"fmod({x}, {y})";

    /// <inheritdoc/>
    public override string EmitPopCount(string arg, ArithmeticBasicValueType type) =>
        $"(int)popcount({arg})";

    /// <inheritdoc/>
    public override string EmitLeadingZeroCount(
        string arg,
        ArithmeticBasicValueType type) =>
        $"(int)clz({arg})";

    /// <inheritdoc/>
    /// <remarks>
    /// <c>ctz</c> is an OpenCL C 2.0 built-in. Below OpenCL C 2.0, the trailing
    /// zeros are the set bits of <c>~x &amp; (x - 1)</c>, computed on the unsigned
    /// type: all bits for zero, as <c>ctz</c> returns the bit width for zero. The
    /// argument is always the name of a variable, so evaluating it several times
    /// in the expression has no side effects.
    /// </remarks>
    public override string EmitTrailingZeroCount(
        string arg,
        ArithmeticBasicValueType type)
    {
        if (_hasCL20BuiltIns)
            return $"(int)ctz({arg})";

        var (typeName, one) =
            type is ArithmeticBasicValueType.Int64 or ArithmeticBasicValueType.UInt64
            ? ("ulong", "1ul")
            : ("uint", "1u");
        return $"((int)popcount(~({typeName}){arg} & (({typeName}){arg} - {one})))";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The integer abs functions of OpenCL C return the unsigned type of their
    /// operand, so their results are cast back to the signed type: otherwise
    /// they would be divided, compared and widened as unsigned values. Abs of
    /// a minimum value wraps around to the minimum value.
    /// </remarks>
    public override string EmitAbs(string arg, ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.Float16 or
            ArithmeticBasicValueType.Float32 or
            ArithmeticBasicValueType.Float64 => $"fabs({arg})",
            ArithmeticBasicValueType.Int8 => $"(char)abs({arg})",
            ArithmeticBasicValueType.Int16 => $"(short)abs({arg})",
            ArithmeticBasicValueType.Int32 => $"(int)abs({arg})",
            ArithmeticBasicValueType.Int64 => $"(long)abs({arg})",
            _ => $"abs({arg})"
        };

    /// <inheritdoc/>
    public override string EmitMin(
        string arg1,
        string arg2,
        ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.Float16 or
            ArithmeticBasicValueType.Float32 or
            ArithmeticBasicValueType.Float64 => $"fmin({arg1}, {arg2})",
            ArithmeticBasicValueType.UInt8 or
            ArithmeticBasicValueType.UInt16 or
            ArithmeticBasicValueType.UInt32 or
            ArithmeticBasicValueType.UInt64 =>
                EmitUnsignedCall("min", arg1, arg2, type),
            _ => $"min({arg1}, {arg2})"
        };

    /// <inheritdoc/>
    public override string EmitMax(
        string arg1,
        string arg2,
        ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.Float16 or
            ArithmeticBasicValueType.Float32 or
            ArithmeticBasicValueType.Float64 => $"fmax({arg1}, {arg2})",
            ArithmeticBasicValueType.UInt8 or
            ArithmeticBasicValueType.UInt16 or
            ArithmeticBasicValueType.UInt32 or
            ArithmeticBasicValueType.UInt64 =>
                EmitUnsignedCall("max", arg1, arg2, type),
            _ => $"max({arg1}, {arg2})"
        };

    /// <summary>
    /// OpenCL C defines fmin(x, y) as "y if y &lt; x, otherwise x" and fmax
    /// likewise, which returns the first operand if the operands compare
    /// equal, so fmin(+0, -0) may be +0 and fmax(-0, +0) may be -0.
    /// </summary>
    public override bool MinMaxOrdersSignedZeros => false;

    /// <summary>
    /// Emits a binary integer builtin on unsigned operands. Unsigned values
    /// are stored in signed variables, so both operands are cast to the
    /// unsigned type to select the unsigned overload. The uchar and ushort
    /// results are cast back to the char and short storage types, so that a
    /// conversion that extends the sign, such as <c>(sbyte)Math.Max(a, b)</c>,
    /// sees -56 instead of 200.
    /// </summary>
    private static string EmitUnsignedCall(
        string function,
        string arg1,
        string arg2,
        ArithmeticBasicValueType type)
    {
        var (typeName, storageCast) = type switch
        {
            ArithmeticBasicValueType.UInt8 => ("uchar", "(char)"),
            ArithmeticBasicValueType.UInt16 => ("ushort", "(short)"),
            ArithmeticBasicValueType.UInt32 => ("uint", string.Empty),
            _ => ("ulong", string.Empty),
        };
        return $"{storageCast}{function}(({typeName})({arg1}), ({typeName})({arg2}))";
    }

    /// <inheritdoc/>
    public override string EmitFloor(string arg, ArithmeticBasicValueType type) => $"floor({arg})";

    /// <inheritdoc/>
    public override string EmitCeil(string arg, ArithmeticBasicValueType type) => $"ceil({arg})";

    /// <inheritdoc/>
    public override string EmitTruncate(string arg, ArithmeticBasicValueType type) =>
        $"trunc({arg})";

    /// <inheritdoc/>
    public override string EmitRoundToEven(string arg, ArithmeticBasicValueType type) =>
        $"rint({arg})";

    /// <inheritdoc/>
    /// <remarks>
    /// Some OpenCL implementations (Apple's) return +0 from <c>round</c> for -0
    /// and for negative values that round to zero; the sign of the value
    /// restores the sign of the zero.
    /// </remarks>
    public override string EmitRoundAwayFromZero(
        string arg,
        ArithmeticBasicValueType type) =>
        $"copysign(round({arg}), {arg})";

    /// <inheritdoc/>
    public override string EmitCbrt(string arg, ArithmeticBasicValueType type) =>
        $"cbrt({arg})";

    /// <inheritdoc/>
    public override string? EmitSinCos(
        string arg,
        string sinVariable,
        string cosVariable,
        ArithmeticBasicValueType type) =>
        $"{sinVariable} = sincos({arg}, &{cosVariable});";

    /// <inheritdoc/>
    public override string EmitMultiplyAdd(
        string a,
        string b,
        string c,
        ArithmeticBasicValueType type) =>
        $"fma({a}, {b}, {c})";

    #endregion

    #region Atomic Operations

    // Unsigned values are stored in signed variables; the bitwise atomics
    // operate on the same bits for both. Min/max select the unsigned
    // overloads explicitly. 64-bit atomics use the atom_* built-ins of the
    // cl_khr_int64_*_atomics extensions. Atomics without a native built-in
    // (e.g. float add) are lowered to compare-and-swap loops before code
    // generation.

    /// <inheritdoc/>
    public override string EmitAtomicAdd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("add", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicExchange(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        type == ArithmeticBasicValueType.Float32
            ? $"atomic_xchg({AtomicCast("float", addressSpace)}({ptr}), {value})"
            : EmitIntegerAtomic("xchg", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicCAS(
        string ptr,
        string compare,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace)
    {
        if (type is ArithmeticBasicValueType.Float64
            or ArithmeticBasicValueType.Int64
            or ArithmeticBasicValueType.UInt64)
        {
            Require(KernelFeatures.Int64Atomics);
        }
        return type switch
        {
            ArithmeticBasicValueType.Float32 =>
                $"as_float(atomic_cmpxchg({AtomicCast("int", addressSpace)}({ptr}), " +
                $"as_int({compare}), as_int({value})))",
            ArithmeticBasicValueType.Float64 =>
                $"as_double(atom_cmpxchg({AtomicCast("long", addressSpace)}({ptr}), " +
                $"as_long({compare}), as_long({value})))",
            ArithmeticBasicValueType.Int32 or ArithmeticBasicValueType.UInt32 =>
                $"atomic_cmpxchg({AtomicCast("int", addressSpace)}({ptr}), " +
                $"{compare}, {value})",
            ArithmeticBasicValueType.Int64 or ArithmeticBasicValueType.UInt64 =>
                $"atom_cmpxchg({AtomicCast("long", addressSpace)}({ptr}), " +
                $"{compare}, {value})",
            _ => throw new NotSupportedException(
                $"Atomic compare-exchange is not supported for type {type} in OpenCL")
        };
    }

    /// <inheritdoc/>
    public override string EmitAtomicMin(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("min", ptr, value, type, addressSpace, signed: true);

    /// <inheritdoc/>
    public override string EmitAtomicMax(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("max", ptr, value, type, addressSpace, signed: true);

    /// <inheritdoc/>
    public override string EmitAtomicAnd(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("and", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicOr(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("or", ptr, value, type, addressSpace);

    /// <inheritdoc/>
    public override string EmitAtomicXor(
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace) =>
        EmitIntegerAtomic("xor", ptr, value, type, addressSpace);

    /// <summary>
    /// Emits an integer atomic built-in: <c>atomic_op</c> for 32-bit and
    /// <c>atom_op</c> for 64-bit operands. Unsigned operands use the unsigned
    /// overloads when the operation is sign-sensitive.
    /// </summary>
    private string EmitIntegerAtomic(
        string operation,
        string ptr,
        string value,
        ArithmeticBasicValueType type,
        MemoryAddressSpace addressSpace,
        bool signed = false)
    {
        var (prefix, typeName) = type switch
        {
            ArithmeticBasicValueType.Int32 => ("atomic", "int"),
            ArithmeticBasicValueType.UInt32 => ("atomic", signed ? "uint" : "int"),
            ArithmeticBasicValueType.Int64 => ("atom", "long"),
            ArithmeticBasicValueType.UInt64 => ("atom", signed ? "ulong" : "long"),
            _ => throw new NotSupportedException(
                $"Atomic {operation} is not supported for type {type} in OpenCL")
        };
        if (prefix == "atom")
            Require(KernelFeatures.Int64Atomics);
        return $"{prefix}_{operation}({AtomicCast(typeName, addressSpace)}({ptr}), " +
            $"({typeName})({value}))";
    }

    /// <summary>
    /// Returns the pointer cast to the atomic operand type in the address
    /// space of the target (local for shared memory, global for global memory).
    /// Generic pointers are global pointers: the backend rejects every generic
    /// pointer that can point into shared or local memory at compile time
    /// (<c>Backend.VerifyNoGenericAddressSpaces</c>) and declares the others
    /// global, such as the targets of atomics without optimizations, which infer
    /// no address space. Atomics on pointers into any other address space are
    /// rejected.
    /// </summary>
    private static string AtomicCast(string typeName, MemoryAddressSpace addressSpace)
    {
        var space = addressSpace switch
        {
            MemoryAddressSpace.Shared => "local",
            MemoryAddressSpace.Global or MemoryAddressSpace.Generic => "global",
            _ => throw new NotSupportedException(
                $"Atomic operations on {addressSpace} pointers are not " +
                "supported in OpenCL; the pointer must point to global or " +
                "shared memory")
        };
        return $"(volatile {space} {typeName}*)";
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
            BasicValueType.Float16 => $"as_short({arg})",
            BasicValueType.Float32 => $"as_int({arg})",
            BasicValueType.Float64 => $"as_long({arg})",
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
            BasicValueType.Float16 => $"as_half({arg})",
            BasicValueType.Float32 => $"as_float({arg})",
            BasicValueType.Float64 => $"as_double({arg})",
            _ => throw new NotSupportedException(
                $"Int-as-float reinterpret not supported for target {targetType}")
        };

    #endregion

    #region Synchronization

    /// <inheritdoc/>
    public override string EmitBarrier() =>
        "barrier(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE)";

    /// <inheritdoc/>
    public override string EmitMemoryFence() =>
        "mem_fence(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE)";

    /// <summary>
    /// The call of the SPIR-V control barrier that the AMD target uses as its
    /// warp barrier: execution scope Subgroup (3), memory scope Subgroup (3) and
    /// the semantics AcquireRelease (0x8) | WorkgroupMemory (0x100) |
    /// CrossWorkgroupMemory (0x200) = 0x308, which match the fence flags of
    /// <c>sub_group_barrier(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE)</c>.
    /// </summary>
    public const string SpirVSubGroupBarrier = "__spirv_ControlBarrier(3, 3, 0x308)";

    /// <summary>
    /// The prototype of <c>__spirv_ControlBarrier</c> that the generated source
    /// declares if it calls <see cref="SpirVSubGroupBarrier"/>.
    /// </summary>
    /// <remarks>
    /// The function is <c>overloadable</c>, so that clang mangles its name
    /// (<c>_Z22__spirv_ControlBarrieriii</c>), the form that both the Khronos
    /// translator (llvm-spirv) and the SPIR-V backend of LLVM recognize as the
    /// built-in.
    /// </remarks>
    public const string SpirVControlBarrierPrototype =
        "void __attribute__((overloadable)) __spirv_ControlBarrier(int, int, int);";

    /// <inheritdoc/>
    /// <remarks>
    /// The AMD target compiles the source to SPIR-V with clang. The SPIR-V
    /// backend of clang 20 and newer does not lower <c>sub_group_barrier</c>
    /// and leaves it as an unresolved import, so the AMD target calls the SPIR-V
    /// control barrier instead (see <see cref="SpirVSubGroupBarrier"/>). The
    /// Intel target compiles with ocloc, and the generic target is built by the
    /// driver, so both keep <c>sub_group_barrier</c>.
    /// </remarks>
    public override string EmitWarpBarrier()
    {
        Require(KernelFeatures.SubGroups);
        return vendor == CLVendor.Amd
            ? SpirVSubGroupBarrier
            : "sub_group_barrier(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE)";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// System-level fences use the device scope, the widest scope available
    /// without shared virtual memory.
    /// </remarks>
    public override string EmitMemoryFence(MemoryBarrierKind kind)
    {
        bool isGroupLevel = kind == MemoryBarrierKind.GroupLevel;
        if (!_hasCL20BuiltIns)
        {
            // Below OpenCL C 2.0, fences have no scope (atomic_work_item_fence is
            // an OpenCL C 2.0 built-in)
            return isGroupLevel
                ? EmitMemoryFence()
                : "mem_fence(CLK_GLOBAL_MEM_FENCE)";
        }
        return isGroupLevel
            ? "atomic_work_item_fence(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE, " +
                "memory_order_seq_cst, memory_scope_work_group)"
            : "atomic_work_item_fence(CLK_GLOBAL_MEM_FENCE, " +
                "memory_order_seq_cst, memory_scope_device)";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The sub-group counts call the macros that
    /// <see cref="CLLanguageConfiguration.GetPragmas"/> defines, which count the
    /// lanes of a ballot in the source of the generic target if the device compiler
    /// defines <c>cl_khr_subgroup_ballot</c>, and sum the lanes of the sub-group
    /// otherwise and for the Intel and AMD targets.
    /// </remarks>
    public override string EmitPredicateBarrier(
        string predicate,
        PredicateBarrierKind kind,
        PredicateBarrierPredicateKind predicateKind)
    {
        if (kind == PredicateBarrierKind.GroupLevel)
            ThrowIfNoWorkGroupFunctions();
        var (prefix, barrier) = kind == PredicateBarrierKind.GroupLevel
            ? ("work_group", EmitBarrier())
            : ("sub_group", EmitWarpBarrier());
        var vote = predicateKind switch
        {
            PredicateBarrierPredicateKind.PopCount
                when kind == PredicateBarrierKind.WarpLevel =>
                $"{CLLanguageConfiguration.SubGroupPopCount}({predicate})",
            PredicateBarrierPredicateKind.ExclusivePopCount
                when kind == PredicateBarrierKind.WarpLevel =>
                $"{CLLanguageConfiguration.SubGroupExclusivePopCount}({predicate})",
            PredicateBarrierPredicateKind.PopCount =>
                $"{prefix}_reduce_add(({predicate}) ? 1 : 0)",
            PredicateBarrierPredicateKind.And =>
                $"({prefix}_all({predicate}) != 0)",
            PredicateBarrierPredicateKind.Or => $"({prefix}_any({predicate}) != 0)",
            _ => base.EmitPredicateBarrier(predicate, kind, predicateKind),
        };
        return $"({barrier}, {vote})";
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
        Require(KernelFeatures.SubGroups);
        if (vendor == CLVendor.Intel)
        {
            var intrinsic = kind switch
            {
                ShuffleKind.Generic => "intel_sub_group_shuffle",
                ShuffleKind.Down => "intel_sub_group_shuffle_down",
                ShuffleKind.Up => "intel_sub_group_shuffle_up",
                ShuffleKind.Xor => "intel_sub_group_shuffle_xor",
                _ => throw new ArgumentException($"Unknown shuffle kind: {kind}")
            };
            // Intel down/up take (current, next/prev, delta) — pass variable for both
            return kind is ShuffleKind.Down or ShuffleKind.Up
                ? $"{intrinsic}({variable}, {variable}, {origin})"
                : $"{intrinsic}({variable}, {origin})";
        }
        else
        {
            var intrinsic = kind switch
            {
                ShuffleKind.Generic => "sub_group_shuffle",
                ShuffleKind.Down => "sub_group_shuffle_down",
                ShuffleKind.Up => "sub_group_shuffle_up",
                ShuffleKind.Xor => "sub_group_shuffle_xor",
                _ => throw new ArgumentException($"Unknown shuffle kind: {kind}")
            };
            return $"{intrinsic}({variable}, {origin})";
        }
    }

    /// <inheritdoc/>
    public override string EmitBroadcast(
        string variable,
        string origin,
        BroadcastKind kind,
        ArithmeticBasicValueType type)
    {
        if (kind == BroadcastKind.GroupLevel)
            ThrowIfNoWorkGroupFunctions();

        // OpenCL supports both sub-group (warp) and work-group level broadcasts
        if (kind == BroadcastKind.WarpLevel)
            Require(KernelFeatures.SubGroups);
        return kind switch
        {
            BroadcastKind.WarpLevel => $"sub_group_broadcast({variable}, {origin})",
            BroadcastKind.GroupLevel => $"work_group_broadcast({variable}, {origin})",
            _ => throw new NotSupportedException("Unknown broadcast kind."),
        };
    }

    /// <summary>
    /// Throws if the generated code may not use the work-group functions of
    /// OpenCL C 2.0. Group broadcasts and group predicate barriers are lowered
    /// without them for OpenCL C below 2.0 and never reach the emitter.
    /// </summary>
    private void ThrowIfNoWorkGroupFunctions()
    {
        if (!_hasCL20BuiltIns)
        {
            throw new NotSupportedException(
                "Work-group functions require OpenCL C 2.0, but the code is " +
                $"generated for OpenCL C {cVersion.Major}.{cVersion.Minor}");
        }
    }

    /// <inheritdoc/>
    public override string EmitWarpReduce(
        string variable,
        BinaryArithmeticKind operation,
        WarpReduceKind kind,
        ArithmeticBasicValueType type)
    {
        Require(KernelFeatures.SubGroups);
        var intrinsic = operation switch
        {
            BinaryArithmeticKind.Add => "sub_group_reduce_add",
            BinaryArithmeticKind.Min => "sub_group_reduce_min",
            BinaryArithmeticKind.Max => "sub_group_reduce_max",
            _ => throw new NotSupportedException(
                $"Warp reduce operation {operation} is not supported on OpenCL")
        };

        return $"{intrinsic}({EmitUnsignedOperand(variable, type)})";
    }

    /// <summary>
    /// Casts the operand of a sub-group function to its unsigned type, if the
    /// function works with an unsigned type: unsigned values are stored in signed
    /// variables, and the minimum and maximum functions select their overload by
    /// the type.
    /// </summary>
    private static string EmitUnsignedOperand(
        string variable,
        ArithmeticBasicValueType type) =>
        type switch
        {
            ArithmeticBasicValueType.UInt8 => $"(uchar)({variable})",
            ArithmeticBasicValueType.UInt16 => $"(ushort)({variable})",
            ArithmeticBasicValueType.UInt32 => $"(uint)({variable})",
            ArithmeticBasicValueType.UInt64 => $"(ulong)({variable})",
            _ => variable
        };

    /// <inheritdoc/>
    /// <remarks>
    /// A group reduction whose result only the first thread uses is the same
    /// work-group reduction, whose result is valid in every work-item.
    /// </remarks>
    public override string EmitGroupReduce(
        string variable,
        BinaryArithmeticKind operation,
        GroupReduceKind kind,
        ArithmeticBasicValueType type)
    {
        var intrinsic = operation switch
        {
            BinaryArithmeticKind.Add => "work_group_reduce_add",
            BinaryArithmeticKind.Min => "work_group_reduce_min",
            BinaryArithmeticKind.Max => "work_group_reduce_max",
            _ => throw new NotSupportedException(
                $"Group reduce operation {operation} is not supported on OpenCL")
        };
        return $"{intrinsic}({EmitUnsignedOperand(variable, type)})";
    }

    /// <inheritdoc/>
    public override string EmitGroupScan(
        string variable,
        BinaryArithmeticKind operation,
        GroupScanKind kind,
        ArithmeticBasicValueType type)
    {
        var prefix = kind == GroupScanKind.Inclusive
            ? "work_group_scan_inclusive"
            : "work_group_scan_exclusive";
        var intrinsic = operation switch
        {
            BinaryArithmeticKind.Add => $"{prefix}_add",
            BinaryArithmeticKind.Min => $"{prefix}_min",
            BinaryArithmeticKind.Max => $"{prefix}_max",
            _ => throw new NotSupportedException(
                $"Group scan operation {operation} is not supported on OpenCL")
        };
        return $"{intrinsic}({EmitUnsignedOperand(variable, type)})";
    }

    /// <inheritdoc/>
    public override string EmitWarpScan(
        string variable,
        BinaryArithmeticKind operation,
        WarpScanKind kind,
        ArithmeticBasicValueType type)
    {
        Require(KernelFeatures.SubGroups);
        var prefix = kind == WarpScanKind.Inclusive
            ? "sub_group_scan_inclusive"
            : "sub_group_scan_exclusive";

        var intrinsic = operation switch
        {
            BinaryArithmeticKind.Add => $"{prefix}_add",
            BinaryArithmeticKind.Min => $"{prefix}_min",
            BinaryArithmeticKind.Max => $"{prefix}_max",
            _ => throw new NotSupportedException(
                $"Warp scan operation {operation} is not supported on OpenCL")
        };

        return $"{intrinsic}({EmitUnsignedOperand(variable, type)})";
    }

    #endregion

    #region Thread/Block Identification

    /// <inheritdoc/>
    public override string EmitLaneIdx(int dimension) =>
        dimension == 0 ? SubGroupQuery("get_sub_group_local_id()") : "0";

    /// <inheritdoc/>
    public override string EmitWarpIdx(int dimension) =>
        dimension == 0 ? SubGroupQuery("get_sub_group_id()") : "0";

    /// <inheritdoc/>
    /// <remarks>
    /// The maximum sub-group size of the kernel is the same in every sub-group of a
    /// group, whereas the size of the current sub-group is smaller in the last
    /// sub-group of a group whose size is not a multiple of the maximum. Only the
    /// generic target emits this call: the other targets fold their warp size.
    /// </remarks>
    public override string EmitWarpDim(int dimension) =>
        dimension == 0 ? SubGroupQuery("get_max_sub_group_size()") : "1";

    /// <summary>
    /// Returns a sub-group built-in query, which requires sub-group support.
    /// </summary>
    private string SubGroupQuery(string query)
    {
        Require(KernelFeatures.SubGroups);
        return query;
    }

    /// <inheritdoc/>
    public override string EmitThreadIdx(int dimension) =>
        $"get_local_id({dimension})";

    /// <inheritdoc/>
    public override string EmitBlockIdx(int dimension) =>
        $"get_group_id({dimension})";

    /// <inheritdoc/>
    /// <remarks>
    /// From OpenCL C 2.0 on, implicitly grouped launches may run non-uniform
    /// work-groups. They run a 1D NDRange for every index dimension, so only X has
    /// a smaller last work-group, which reports its own size with
    /// <c>get_local_size</c>. <c>get_enqueued_local_size</c> reports the nominal
    /// size there and the same value in all other work-groups.
    /// </remarks>
    public override string EmitBlockDim(int dimension) =>
        cVersion >= ILGPU.Runtime.OpenCL.CLCVersion.CL20
            ? $"get_enqueued_local_size({dimension})"
            : $"get_local_size({dimension})";

    /// <inheritdoc/>
    public override string EmitGridDim(int dimension) =>
        $"get_num_groups({dimension})";

    #endregion

    #region Device Output

    /// <inheritdoc/>
    /// <remarks>OpenCL's <c>long</c> is a 64-bit integer.</remarks>
    protected override string PrintFInt64Modifier => "l";

    #endregion

    #region Constant Emission

    /// <inheritdoc/>
    public override string EmitHalfConstant(ushort rawBits) =>
        $"as_half((ushort)0x{rawBits:X4})";

    #endregion
}

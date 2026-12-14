// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Atomic.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;

namespace ILGPUC.Frontend.Intrinsic;

partial class Intrinsics
{
    /// <summary>
    /// Determines atomic flags for internal operations.
    /// </summary>
    private static AtomicFlags DetermineAtomicFlags(ref InvocationContext context) =>
        context.HasUnsignedArguments
        ? AtomicFlags.Unsigned
        : AtomicFlags.None;

    /// <summary>
    /// Bridges atomic flags onto the arithmetic flags of the post-operation
    /// computation so the bridged value preserves the location's
    /// unsignedness. The two enums encode the concept with DIFFERENT bit
    /// values (<c>AtomicFlags.Unsigned = 1</c> versus
    /// <c>ArithmeticFlags.Unsigned = 2</c>), so the mapping must be explicit.
    /// </summary>
    /// <param name="flags">The atomic flags derived for the operation.</param>
    /// <returns>The matching arithmetic flags.</returns>
    private static ArithmeticFlags BridgeArithmeticFlags(AtomicFlags flags) =>
        flags == AtomicFlags.Unsigned
        ? ArithmeticFlags.Unsigned
        : ArithmeticFlags.None;

    /// <summary>
    /// Handles atomic operations.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <param name="kind">Atomic kind to be used.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Atomic_Operation(
        ref InvocationContext context,
        GenericAtomicKind kind)
    {
        var flags = DetermineAtomicFlags(ref context);
        return context.Builder.CreateAtomic(
            context.Location,
            context.Pull(),
            context.Pull(),
            kind,
            flags);
    }

    /// <summary>
    /// Handles atomic ands.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Atomic_CompareExchange(ref InvocationContext context)
    {
        var flags = DetermineAtomicFlags(ref context);
        // Pull arguments in declaration order: (ref T target, T comparand, T value).
        // CreateAtomicCAS expects (target, value, compareValue), so the middle
        // two pulls must be handed over in reversed order.
        var target = context.Pull();
        var comparand = context.Pull();
        var value = context.Pull();
        return context.Builder.CreateAtomicCAS(
            context.Location,
            target,
            value,
            comparand,
            flags);
    }

    /// <summary>
    /// Handles <c>System.Threading.Interlocked.Add</c> calls
    /// remapped onto <c>PlatformSupport.Interlocked.Add</c>.
    /// </summary>
    /// <remarks>
    /// Mirrors the shim body (<c>Atomic.Add(ref location, value) + value</c>):
    /// the atomic yields the OLD value, so the same delta is added to bridge
    /// to the NEW value demanded by the CLR contract. The bridging addition
    /// carries the atomic's unsignedness so the post-operation value keeps
    /// the location's unsigned semantics. The pulled delta is validated
    /// against the location's element type so an implicitly-widened constant
    /// raises a named diagnostic instead of tripping
    /// <c>CreateAtomic</c>'s raw pointer-element assertion.
    /// </remarks>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The summed value.</returns>
    private static Value? Interlocked_Add(ref InvocationContext context)
    {
        var flags = DetermineAtomicFlags(ref context);
        var target = context.Pull();  // ref T location
        var delta = context.Pull();   // T value

        var elementType = RequirePrimitiveElementType(
            ref context, "Interlocked.Add", target);
        RequireOperandElementType(
            ref context, elementType, "Interlocked.Add", delta, "delta");

        var oldValue = context.Builder.CreateAtomic(
            context.Location, target, delta, GenericAtomicKind.Add, flags);
        return context.Builder.CreateArithmetic(
            context.Location, oldValue, delta, BinaryArithmeticKind.Add,
            BridgeArithmeticFlags(flags));
    }

    /// <summary>
    /// Handles <c>System.Threading.Interlocked.And</c> calls
    /// remapped onto <c>PlatformSupport.Interlocked.And</c>.
    /// </summary>
    /// <remarks>
    /// Mirrors the shim body (<c>Atomic.And(ref location, mask)</c>). The CLR
    /// contract for <c>Interlocked.And</c> is "the original value in location1",
    /// which is exactly what the atomic yields, so no compensating arithmetic is
    /// applied. Contrast <see cref="Interlocked_Add"/>, whose contract demands
    /// the NEW value and therefore recomposes; folding the mask back in here
    /// would invert the contract and discard the original.
    /// </remarks>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The original value.</returns>
    private static Value? Interlocked_And(ref InvocationContext context)
    {
        var flags = DetermineAtomicFlags(ref context);
        var target = context.Pull();  // ref T location
        var mask = context.Pull();    // T value

        var elementType = RequirePrimitiveElementType(
            ref context, "Interlocked.And", target);
        RequireOperandElementType(
            ref context, elementType, "Interlocked.And", mask, "mask");

        return context.Builder.CreateAtomic(
            context.Location, target, mask, GenericAtomicKind.And, flags);
    }

    /// <summary>
    /// Handles <c>System.Threading.Interlocked.CompareExchange</c> calls
    /// remapped onto <c>PlatformSupport.Interlocked.CompareExchange</c>.
    /// </summary>
    /// <remarks>
    /// The CLR contract is (ref location, value = NEW, comparand = EXPECTED) —
    /// the reverse of ILGPU's <c>Atomic.CompareExchange</c> declaration order —
    /// hence the pulls map straight onto
    /// <c>CreateAtomicCAS(location, target, value, compareValue)</c> without the
    /// reversal performed by <see cref="Atomic_CompareExchange"/>. Both operands
    /// are type-checked against the location's element type, as the arithmetic
    /// handlers do: a widened comparand would otherwise reach the backend as a
    /// mismatched pair and resurface as an opaque code-generation error.
    /// </remarks>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Interlocked_CompareExchange(ref InvocationContext context)
    {
        var flags = DetermineAtomicFlags(ref context);
        var target = context.Pull();     // ref T location
        var value = context.Pull();      // T value (new value)
        var comparand = context.Pull();  // T comparand (expected value)

        var elementType = RequirePrimitiveElementType(
            ref context, "Interlocked.CompareExchange", target);
        RequireOperandElementType(
            ref context, elementType, "Interlocked.CompareExchange",
            value, "value");
        RequireOperandElementType(
            ref context, elementType, "Interlocked.CompareExchange",
            comparand, "comparand");

        return context.Builder.CreateAtomicCAS(
            context.Location,
            target,
            value,
            comparand,
            flags);
    }

    /// <summary>
    /// Handles <c>System.Threading.Interlocked.Decrement</c> calls
    /// remapped onto <c>PlatformSupport.Interlocked.Decrement</c>.
    /// </summary>
    /// <remarks>
    /// Mirrors the shim body (<c>Atomic.Add(ref value, -1) - 1</c>): the
    /// atomic yields the OLD value, so the compensating subtraction bridges
    /// to the NEW value demanded by the CLR contract.
    /// </remarks>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The decremented value.</returns>
    private static Value? Interlocked_Decrement(ref InvocationContext context) =>
        Interlocked_Adjust(ref context, "Interlocked.Decrement", -1);

    /// <summary>
    /// Handles <c>System.Threading.Interlocked.Increment</c> calls
    /// remapped onto <c>PlatformSupport.Interlocked.Increment</c>.
    /// </summary>
    /// <remarks>
    /// Mirrors the shim body (<c>Atomic.Add(ref value, 1) + 1</c>): the
    /// atomic yields the OLD value, so the compensating addition bridges
    /// to the NEW value demanded by the CLR contract.
    /// </remarks>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The incremented value.</returns>
    private static Value? Interlocked_Increment(ref InvocationContext context) =>
        Interlocked_Adjust(ref context, "Interlocked.Increment", 1);

    /// <summary>
    /// Handles <c>System.Threading.Interlocked.Or</c> calls
    /// remapped onto <c>PlatformSupport.Interlocked.Or</c>.
    /// </summary>
    /// <remarks>
    /// Mirrors the shim body (<c>Atomic.Or(ref location, mask)</c>). The CLR
    /// contract for <c>Interlocked.Or</c> is "the original value in location1",
    /// which is exactly what the atomic yields, so no compensating arithmetic is
    /// applied. Contrast <see cref="Interlocked_Add"/>, whose contract demands
    /// the NEW value and therefore recomposes; folding the mask back in here
    /// would invert the contract and discard the original.
    /// </remarks>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The original value.</returns>
    private static Value? Interlocked_Or(ref InvocationContext context)
    {
        var flags = DetermineAtomicFlags(ref context);
        var target = context.Pull();  // ref T location
        var mask = context.Pull();    // T value

        var elementType = RequirePrimitiveElementType(
            ref context, "Interlocked.Or", target);
        RequireOperandElementType(
            ref context, elementType, "Interlocked.Or", mask, "mask");

        return context.Builder.CreateAtomic(
            context.Location, target, mask, GenericAtomicKind.Or, flags);
    }

    /// <summary>
    /// Emits an atomic add of <paramref name="adjustment"/> on the location
    /// and bridges the old-valued atomic result to the new value demanded by
    /// the CLR <c>Interlocked</c> contract.
    /// </summary>
    /// <remarks>
    /// <c>Atomic.Add</c> yields the OLD value, so the same delta is added to
    /// the atomic result to obtain the NEW value. The delta constant adopts
    /// the location's element type so that <c>CreateAtomic</c>'s assertion —
    /// the pointer's element type equals the value's type — holds. Note that
    /// <c>BasicValueType</c> carries WIDTH only: it declares no unsigned
    /// members, so a <c>uint</c>/<c>ulong</c> location shares
    /// <c>Int32</c>/<c>Int64</c> with its signed twin. Signedness travels
    /// through <c>AtomicFlags</c>, not through the delta's type, and modular
    /// add is sign-insensitive, so the two's-complement bits are correct
    /// regardless of which of the two spells the location.
    /// </remarks>
    /// <param name="context">The current invocation context.</param>
    /// <param name="operation">
    /// The calling operation's name, threaded through from the thin wrapper so
    /// a rejected element type blames the increment or decrement the user
    /// actually wrote rather than a lumped-together pair.
    /// </param>
    /// <param name="adjustment">The signed delta applied to the location.</param>
    /// <returns>The updated value.</returns>
    private static Value? Interlocked_Adjust(
        ref InvocationContext context, string operation, int adjustment)
    {
        var flags = DetermineAtomicFlags(ref context);
        var target = context.Pull();  // ref T location

        // The delta constant must carry the location's OWN element type:
        // CreateAtomic asserts
        // `target.Type is PointerType t && t.ElementType.Equals(value.Type)`,
        // so a differently-spelled delta on a uint/ulong location trips it.
        // BasicValueType records width only — it has no unsigned members — so
        // this mirrors the location's spelling either way round; the raw bits
        // are widened to long, which the BasicValueType/rawValue overload
        // accepts for every width. Modular addition ignores the sign bit.
        var deltaType = RequirePrimitiveElementType(
            ref context, operation, target)
            .BasicValueType;

        PrimitiveValue delta = context.Builder.CreatePrimitiveValue(
            context.Location, deltaType, adjustment);

        var oldValue = context.Builder.CreateAtomic(
            context.Location, target, delta, GenericAtomicKind.Add, flags);
        return context.Builder.CreateArithmetic(
            context.Location, oldValue, delta, BinaryArithmeticKind.Add,
            BridgeArithmeticFlags(flags));
    }

    /// <summary>
    /// Validates that the target denotes a pointer to a primitive-typed
    /// location and returns its element type.
    /// </summary>
    /// <remarks>
    /// Shared by every <c>Interlocked</c> handler — the arithmetic family
    /// (Add/Increment/Decrement), the bitwise family (And/Or) and
    /// CompareExchange alike: the location must be a primitive-typed pointer
    /// for <c>CreateAtomic</c>'s element-type assertion to hold.
    /// </remarks>
    /// <param name="context">The current invocation context.</param>
    /// <param name="operation">Diagnostic name of the calling handler, so a
    /// rejection points at the construct the user actually wrote.</param>
    /// <param name="target">The pulled ref-T location value.</param>
    /// <returns>The location's element type.</returns>
    private static PrimitiveType RequirePrimitiveElementType(
        ref InvocationContext context, string operation, Value target)
    {
        var pointerType = target.Type as PointerType;
        if (pointerType is null)
            throw context.Location.GetNotSupportedException(
                $"{operation} requires a pointer-typed " +
                $"location, but the target's type " +
                $"'{target.Type.GetType().Name}' is not a PointerType.");
        var elementType = pointerType.ElementType as PrimitiveType;
        if (elementType is null)
            throw context.Location.GetNotSupportedException(
                $"{operation} requires a primitive-typed " +
                $"location, but the target's element type " +
                $"'{pointerType.ElementType.GetType().Name}' is not a " +
                "PrimitiveType.");
        return elementType;
    }

    /// <summary>
    /// Validates that a pulled operand (an additive delta, a bitmask, or a
    /// compare-exchange value/comparand) carries the location's element type.
    /// </summary>
    /// <remarks>
    /// <c>CreateAtomic</c> asserts that the pointer's element type equals the
    /// value's type; a mismatch there surfaces as a raw location assertion.
    /// Checking here turns an implicitly-widened constant or an
    /// <c>Unsafe.As</c>-reinterpreted target into a named diagnostic.
    /// <c>PrimitiveType.Equals</c> compares <c>BasicValueType</c> — width
    /// only — so equally-wide signed/unsigned spellings still match, matching
    /// the tolerance of the underlying assertion.
    /// </remarks>
    /// <param name="context">The current invocation context.</param>
    /// <param name="elementType">The location's element type.</param>
    /// <param name="operation">Diagnostic name of the calling handler.</param>
    /// <param name="operand">The pulled delta, mask or comparand value.</param>
    /// <param name="operandName">Diagnostic name of the operand.</param>
    private static void RequireOperandElementType(
        ref InvocationContext context,
        PrimitiveType elementType,
        string operation,
        Value operand,
        string operandName)
    {
        if (!elementType.Equals(operand.Type))
            throw context.Location.GetNotSupportedException(
                $"{operation} requires the {operandName}'s type " +
                $"'{operand.Type}' to match the location's element type " +
                $"'{elementType}'.");
    }

    /// <summary>
    /// Handles <see cref="ILGPU.Atomic.MakeAtomic{T}"/>. Resolves the
    /// user's binary operation delegate to an IR method and constructs a
    /// <see cref="IR.BasicBlockValues.CustomAtomic"/> node. The user's
    /// <c>CompareExchangeOperation&lt;T&gt;</c> delegate is consumed but
    /// unused — the lowering pass always emits
    /// <see cref="IR.BasicBlockValues.AtomicCAS"/> which every backend
    /// handles natively.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Atomic_MakeAtomic(ref InvocationContext context)
    {
        var flags = DetermineAtomicFlags(ref context);
        var target = context.Pull();                  // ref T target
        var value = context.Pull();                   // T value
        var operation = context.PullDelegateMethod(); // MakeAtomicOperation<T>
        _ = context.Pull();                 // CompareExchangeOperation<T> — unused
        return context.Builder.CreateCustomAtomic(
            context.Location, target, value, (Value?)operation, flags);
    }
}

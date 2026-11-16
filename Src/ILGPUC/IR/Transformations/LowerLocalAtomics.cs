// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LowerLocalAtomics.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Util;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Util;
using System.Runtime.CompilerServices;

namespace ILGPUC.IR.Transformations;

/// <summary>
/// Lowers atomic operations on thread-local memory into plain read-modify-write
/// sequences that yield the old value.
/// </summary>
/// <remarks>
/// <para>
/// Memory in the <see cref="MemoryAddressSpace.Local"/> address space is private
/// to one thread, so nothing can interleave with an atomic operation on it and a
/// load, an operation and a store are equivalent. The accelerators have no atomic
/// instructions on such memory: nvcc compiles an atomic on a local address to a
/// trap, and Metal rejects atomics on pointers to <c>thread</c> memory. Lowering
/// them once in the IR gives every backend the same semantics and keeps the
/// backends free of special cases.
/// </para>
/// <para>
/// A compare-exchange stores the new value if the old value equals the
/// comparison value. Floating-point values are compared by their bits, like the
/// compare-and-swap instructions of the accelerators do.
/// </para>
/// <para>
/// The pass runs after the arrays and custom atomics have been lowered and the
/// address spaces have been inferred, so that it sees the address space of every
/// element address of a local array. An atomic on a generic pointer stays an
/// atomic operation.
/// </para>
/// </remarks>
/// <param name="args">The transformation args.</param>
sealed class LowerLocalAtomics(TransformationArgs args) : Transformation(args)
{
    /// <summary>
    /// Returns true if the given module contains an atomic operation on
    /// thread-local memory.
    /// </summary>
    /// <param name="module">The module to test.</param>
    public static bool HasLocalAtomics(Module module) =>
        HasAtomic(module, MemoryAddressSpace.Local);

    /// <summary>
    /// Returns true if the given module contains an atomic operation on a generic
    /// pointer.
    /// </summary>
    /// <param name="module">The module to test.</param>
    public static bool HasGenericAtomics(Module module) =>
        HasAtomic(module, MemoryAddressSpace.Generic);

    /// <summary>
    /// Returns true if the given module contains an atomic operation on a pointer
    /// of the given address space.
    /// </summary>
    private static bool HasAtomic(Module module, MemoryAddressSpace addressSpace)
    {
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var value in block.Values)
                {
                    if (value is GenericAtomic or AtomicCAS &&
                        ((AtomicValue)value).TargetAddressSpace == addressSpace)
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Returns true if the given value is an atomic operation on thread-local
    /// memory that this pass lowers.
    /// </summary>
    private static bool IsLocalAtomic(Value value) =>
        value is GenericAtomic or AtomicCAS &&
        ((AtomicValue)value).TargetAddressSpace == MemoryAddressSpace.Local;

    /// <inheritdoc/>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        // The load, the operation and the store are a sequence of memory accesses
        // with an order of their own
        DeferBlockValueMapping = true;
        MapBasicBlockValue<GenericAtomic>(Lower);
        MapBasicBlockValue<AtomicCAS>(Lower);
    }

    /// <summary>
    /// Lowers a generic atomic operation on thread-local memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Value? Lower(BasicBlockTransform transform, GenericAtomic atomic)
    {
        if (!IsLocalAtomic(atomic))
            return atomic;

        var location = atomic.Location;
        var target = transform.Rewrite(atomic.Target).AsNotNull();
        var value = transform.Rewrite(atomic.Value).AsNotNull();
        var old = transform.CreateLoad(location, target).AsNotNull();

        Value result;
        if (atomic.Kind == GenericAtomicKind.Exchange)
        {
            result = value;
        }
        else
        {
            var kind = atomic.Kind switch
            {
                GenericAtomicKind.Add => BinaryArithmeticKind.Add,
                GenericAtomicKind.And => BinaryArithmeticKind.And,
                GenericAtomicKind.Or => BinaryArithmeticKind.Or,
                GenericAtomicKind.Xor => BinaryArithmeticKind.Xor,
                GenericAtomicKind.Max => BinaryArithmeticKind.Max,
                _ => BinaryArithmeticKind.Min,
            };
            var flags = atomic.IsUnsigned
                ? ArithmeticFlags.Unsigned
                : ArithmeticFlags.None;
            result = transform.CreateArithmetic(
                location,
                old,
                value,
                kind,
                flags).AsNotNull();
        }
        transform.CreateStore(location, target, result);
        return old;
    }

    /// <summary>
    /// Lowers an atomic compare-exchange on thread-local memory.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Value? Lower(BasicBlockTransform transform, AtomicCAS cas)
    {
        if (!IsLocalAtomic(cas))
            return cas;

        var location = cas.Location;
        var target = transform.Rewrite(cas.Target).AsNotNull();
        var value = transform.Rewrite(cas.Value).AsNotNull();
        var compare = transform.Rewrite(cas.Compare).AsNotNull();
        var old = transform.CreateLoad(location, target).AsNotNull();

        // Compare floating-point values by their bits
        Value oldBits = old;
        Value compareBits = compare;
        if (cas.BasicValueType.IsFloat())
        {
            oldBits = transform.CreateFloatAsIntCast(location, old).AsNotNull();
            compareBits = transform.CreateFloatAsIntCast(
                location,
                compare).AsNotNull();
        }
        var matches = transform.CreateCompare(
            location,
            oldBits,
            compareBits,
            CompareKind.Equal).AsNotNull();
        var result = transform.CreatePredicate(
            location,
            matches,
            value,
            old).AsNotNull();
        transform.CreateStore(location, target, result);
        return old;
    }
}

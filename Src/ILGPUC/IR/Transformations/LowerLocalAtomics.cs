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

namespace ILGPUC.IR.Transformations;

/// <summary>
/// Lowers atomic operations on thread-local memory into plain loads and stores.
/// </summary>
/// <remarks>
/// <para>
/// Local memory is private to a thread, so no other thread can observe or race on an
/// atomic operation on it, and a plain read-modify-write has the same effect. Targets
/// have no atomics on such memory: Metal defines atomic functions on the device and
/// threadgroup address spaces only, and the atomics of the other targets operate on
/// global or shared memory. All backends therefore see the same code for atomics on
/// local memory.
/// </para>
/// <para>
/// The pass runs after the address spaces of the pointers are known and the custom
/// atomics have been lowered to compare-and-swap loops, whose compare-and-swap
/// operations on local memory it lowers like any other, so the loop succeeds in
/// its first iteration. Atomics on pointers into the generic address space stay
/// untouched, as the memory they address is not known.
/// </para>
/// </remarks>
/// <param name="args">The transformation args.</param>
sealed class LowerLocalAtomics(TransformationArgs args) : Transformation(args)
{
    /// <inheritdoc/>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        // The lowering emits several values, a load, the operation and a store, whose
        // order relative to the neighbouring values must be kept
        DeferBlockValueMapping = true;
        MapBasicBlockValue<GenericAtomic>(LowerGeneric);
        MapBasicBlockValue<AtomicCAS>(LowerCAS);
    }

    /// <summary>
    /// Returns true if the given atomic operates on thread-local memory.
    /// </summary>
    private static bool IsLocal(AtomicValue atomic) =>
        atomic.TargetAddressSpace == MemoryAddressSpace.Local;

    /// <summary>
    /// Lowers a generic atomic to a load of the previous value, the operation and a
    /// store of its result.
    /// </summary>
    private static Value? LowerGeneric(
        BasicBlockTransform transform,
        GenericAtomic atomic)
    {
        if (!IsLocal(atomic))
            return atomic;

        var location = atomic.Location;
        var target = transform.Rewrite(atomic.Target).AsNotNull();
        var value = transform.Rewrite(atomic.Value).AsNotNull();

        var previous = (Value)transform.CreateLoad(location, target).AsNotNull();
        var result = LowerAtomicSites.ComputeGenericAtomicValue(
            transform,
            location,
            atomic,
            previous,
            value);
        transform.CreateStore(location, target, result);
        return previous;
    }

    /// <summary>
    /// Lowers a compare-and-swap to a load of the previous value and a store of the
    /// new value if the previous value equals the comparison value.
    /// </summary>
    private static Value? LowerCAS(
        BasicBlockTransform transform,
        AtomicCAS atomic)
    {
        if (!IsLocal(atomic))
            return atomic;

        var location = atomic.Location;
        var target = transform.Rewrite(atomic.Target).AsNotNull();
        var value = transform.Rewrite(atomic.Value).AsNotNull();
        var compare = transform.Rewrite(atomic.Compare).AsNotNull();

        var previous = (Value)transform.CreateLoad(location, target).AsNotNull();

        // Compare floating-point values by their bits, like the hardware does
        Value previousBits = previous;
        Value compareBits = compare;
        if (atomic.BasicValueType.IsFloat())
        {
            previousBits = transform.CreateFloatAsIntCast(
                location,
                previous).AsNotNull();
            compareBits = transform.CreateFloatAsIntCast(
                location,
                compare).AsNotNull();
        }
        var matches = transform.CreateCompare(
            location,
            previousBits,
            compareBits,
            CompareKind.Equal,
            CompareFlags.None).AsNotNull();
        var result = transform.CreatePredicate(
            location,
            matches,
            value,
            previous).AsNotNull();
        transform.CreateStore(location, target, result);
        return previous;
    }
}

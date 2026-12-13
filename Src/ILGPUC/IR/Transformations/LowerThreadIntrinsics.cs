// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LowerThreadIntrinsics.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPU.Runtime;
using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace ILGPUC.IR.Transformations;

/// <summary>
/// Lowers internal high-level thread intrinsics.
/// </summary>
/// <param name="args">The transformation args.</param>
/// <param name="specification">
/// The architecture specification, which makes every shuffle return the own
/// value of a lane whose source lane lies outside the warp. It is required, so
/// that no caller skips these semantics silently.
/// </param>
sealed class LowerThreadIntrinsics(
    TransformationArgs args,
    ArchitectureSpecification specification) : Transformation(args)
{
    /// <summary>
    /// True to select the own value of a lane whose source lane of a down or up
    /// shuffle lies outside the warp. The native down and up shuffles of CUDA,
    /// ROCm and Metal return the own value of such a lane already; OpenCL leaves
    /// it undefined, and the shuffle helpers of the CPU return a default value.
    /// </summary>
    private readonly bool _selectDownUpResults =
        specification.AcceleratorType is AcceleratorType.OpenCL or
            AcceleratorType.CPU;

    /// <summary>
    /// The warp size the accelerator specialization folds the warp dimension
    /// to, if it is known.
    /// </summary>
    private readonly int? _warpSize = specification.WarpSize;

    /// <summary>
    /// Maps IR values that need lowering.
    /// </summary>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        // A lowered value is a pure value, such as a structure of the lowered
        // fields or the narrowing of a widened value, whose operands are the new
        // collectives: only a deferred mapping places them in the block
        DeferBlockValueMapping = true;

        // Register value mappings for thread values that need lowering
        MapBasicBlockValue<Broadcast>(LowerBroadcast);
        MapBasicBlockValue<Shuffle>(LowerShuffle);
        MapBasicBlockValue<WarpReduce>(LowerWarpReduce);
        MapBasicBlockValue<WarpScan>(LowerWarpScan);
        MapBasicBlockValue<GroupReduce>(LowerGroupReduce);
        MapBasicBlockValue<GroupScan>(LowerGroupScan);
    }

    /// <summary>
    /// Lowers a primitive type.
    /// </summary>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="transform">The basic block transform.</param>
    /// <param name="sourceValue">The source value to get the values from.</param>
    /// <param name="variable">The source variable.</param>
    /// <param name="identity">
    /// The identity of the same type as the variable, or null.
    /// </param>
    /// <param name="handler">
    /// The lowering handler, which gets the variable and the identity.
    /// </param>
    /// <returns>The lowered thread value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Value? LowerPrimitive<TValue>(
        BasicBlockTransform transform,
        TValue sourceValue,
        Value? variable,
        Value? identity,
        Func<BasicBlockTransform, TValue, Value, Value?, Value?> handler)
        where TValue : ThreadValue
    {
        if (variable?.Type is not PrimitiveType primitiveType)
        {
            // Returning null from a converter deletes the value (see the
            // converter contract) — never a valid outcome here. Reject leaf
            // types that are neither structures nor primitives explicitly, such
            // as a pointer or a pointer field of a structure: no backend can
            // exchange an address with its shuffles and broadcasts.
            throw CollectiveDiagnostics.UnsupportedType(sourceValue, variable?.Type);
        }
        Value value = variable;
        bool isUnsigned = IsUnsignedOperation(sourceValue);
        if (primitiveType.BasicValueType < BasicValueType.Int32)
        {
            // Widen the identity with the variable, so that both have one type.
            // The values of an unsigned operation are zero-extended, so that
            // they compare in 32 bits as they do in their own type.
            var int32Type = transform.ModuleBuilder.GetPrimitiveType(
                BasicValueType.Int32);
            var widenFlags = isUnsigned
                ? ConvertFlags.SourceUnsigned
                : ConvertFlags.None;
            value = transform.CreateConvert(
                sourceValue.Location,
                value,
                int32Type,
                widenFlags);
            if (identity is not null)
            {
                identity = transform.CreateConvert(
                    sourceValue.Location,
                    identity,
                    int32Type,
                    widenFlags);
            }
        }

        var result = handler(transform, sourceValue, value, identity);
        if (primitiveType.BasicValueType < BasicValueType.Int32)
        {
            // Narrow unsigned results as conv.u1 and conv.u2 do: uses of the
            // narrowed result extend it with the signedness of this conversion,
            // such as a byte broadcast widened to int, which extends with zeros
            result = transform.CreateConvert(
                sourceValue.Location,
                result,
                variable.Type,
                isUnsigned
                    ? ConvertFlags.SourceUnsigned | ConvertFlags.TargetUnsigned
                    : ConvertFlags.None);
        }
        return result;
    }

    /// <summary>
    /// Returns true if the given thread value works on unsigned values: a
    /// broadcast or shuffle of unsigned values, or an unsigned operation, an
    /// unsigned minimum or maximum. These are the only operations of byte and
    /// ushort values that reductions and scans recognize.
    /// </summary>
    private static bool IsUnsignedOperation(ThreadValue value) =>
        value switch
        {
            Broadcast broadcast => broadcast.IsUnsigned,
            Shuffle shuffle => shuffle.IsUnsigned,
            WarpReduce reduce => reduce.IsUnsigned,
            WarpScan scan => scan.IsUnsigned,
            GroupReduce reduce => reduce.IsUnsigned,
            GroupScan scan => scan.IsUnsigned,
            _ => false
        };

    /// <summary>
    /// Lowers a structure value recursively.
    /// </summary>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="transform">The basic block transform.</param>
    /// <param name="sourceValue">The source value.</param>
    /// <param name="variable">The variable to lower.</param>
    /// <param name="identity">
    /// The identity of the same type as the variable, or null. It is split into
    /// its fields together with the variable, so that the handler gets the
    /// identity of each field.
    /// </param>
    /// <param name="handler">
    /// The lowering handler, which gets each field of the variable and the
    /// matching field of the identity.
    /// </param>
    /// <returns>The lowered value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Value? LowerStructure<TValue>(
        BasicBlockTransform transform,
        TValue sourceValue,
        Value? variable,
        Value? identity,
        Func<BasicBlockTransform, TValue, Value, Value?, Value?> handler)
        where TValue : ThreadValue
    {
        if (variable?.Type is not StructureType structureType)
            return LowerPrimitive(transform, sourceValue, variable, identity, handler);

        var instance = transform.CreateDynamicStructure(
            sourceValue.Location,
            structureType.NumFields);
        for (int i = 0; i < structureType.NumFields; ++i)
        {
            var fieldValue = transform.CreateGetField(
                sourceValue.Location,
                variable,
                new FieldSpan(i));
            var fieldIdentity = identity is null
                ? null
                : transform.CreateGetField(
                    sourceValue.Location,
                    identity,
                    new FieldSpan(i));
            var loweredField = LowerStructure(
                transform,
                sourceValue,
                fieldValue,
                fieldIdentity,
                handler);
            instance.Add(loweredField);
        }
        return instance.Seal();
    }

    /// <summary>
    /// Lowers a broadcast value.
    /// </summary>
    private static Value? LowerBroadcast(BasicBlockTransform transform, Broadcast value)
    {
        // Only lower non-built-in broadcasts; returning the same reference
        // means "leave unchanged" (returning null would delete the value).
        if (value.IsBuiltIn)
            return value;

        var variable = transform.Rewrite(value.Variable)!;
        var origin = transform.Rewrite(value.Origin)!;

        return LowerStructure(
            transform,
            value,
            variable,
            null,
            (transform, source, var, _) =>
                transform.CreateBroadcast(
                    source.Location,
                    var,
                    origin,
                    source.Kind));
    }

    /// <summary>
    /// Lowers a shuffle value. Structures are shuffled field by field, and every
    /// shuffle whose source lane lies outside the warp returns the own value of
    /// the lane on all accelerators.
    /// </summary>
    private Value? LowerShuffle(BasicBlockTransform transform, Shuffle value)
    {
        var location = value.Location;
        var variable = transform.Rewrite(value.Variable)!;
        var shuffleOrigin = transform.Rewrite(value.Origin)!;
        var origin = shuffleOrigin;
        Value? resultInWarp = null;
        switch (value.Kind)
        {
            case ShuffleKind.Down or ShuffleKind.Up when _selectDownUpResults:
                resultInWarp = CreateDownUpInWarp(transform, value, origin);
                break;
            case ShuffleKind.Xor or ShuffleKind.Generic:
                // No accelerator returns the own value of a lane whose source
                // lane lies outside the warp natively: they wrap the source
                // lane around, or leave the result undefined
                var originInWarp = CreateOriginInWarp(
                    transform,
                    value,
                    origin,
                    out resultInWarp);

                // A source lane outside the warp, known at compile time, makes the
                // shuffle return the own value of every lane
                if (originInWarp is PrimitiveValue { Int1Value: false })
                    return variable;

                // Otherwise, a mask outside the warp becomes 0 and a source lane
                // outside the warp becomes the own lane, so every lane reads a
                // lane of the warp
                if (originInWarp is not null and not PrimitiveValue)
                {
                    var ownOrigin = value.Kind == ShuffleKind.Xor
                        ? transform.CreatePrimitiveValue(location, 0)
                        : transform.CreateSubGroupLaneIndexValue(location);
                    origin = transform.CreatePredicate(
                        location,
                        originInWarp,
                        origin,
                        ownOrigin)!;
                }
                break;
        }

        // Only lower non-built-in shuffles and shuffles with a new origin or
        // result; returning the same reference means "leave unchanged"
        // (returning null would delete the value).
        if (value.IsBuiltIn && resultInWarp is null && origin == shuffleOrigin)
        {
            return value;
        }

        return LowerStructure(
            transform,
            value,
            variable,
            null,
            (transform, source, var, _) =>
            {
                var shuffle = transform.CreateShuffle(
                    source.Location,
                    var,
                    origin,
                    source.Kind);

                // All lanes execute the shuffle; only its result is selected
                return resultInWarp is null
                    ? shuffle
                    : transform.CreatePredicate(
                        source.Location,
                        resultInWarp,
                        shuffle,
                        var);
            });
    }

    /// <summary>
    /// Creates the warp dimension, a constant if the warp size is known.
    /// </summary>
    private Value CreateWarpDimension(BasicBlockTransform transform, Location location) =>
        _warpSize is int warpSize
            ? transform.CreatePrimitiveValue(location, warpSize)
            : transform.CreateSubGroupDimensionValue(location);

    /// <summary>
    /// Creates the condition that the source lane of a down or up shuffle, the
    /// lane plus or minus the delta, lies in the warp. It covers deltas in
    /// [0, warp dimension - 1].
    /// </summary>
    private Value CreateDownUpInWarp(
        BasicBlockTransform transform,
        Shuffle source,
        Value delta)
    {
        var location = source.Location;
        var laneIndex = transform.CreateSubGroupLaneIndexValue(location);
        return (source.Kind == ShuffleKind.Down
            ? transform.CreateCompare(
                location,
                transform.CreateArithmetic(
                    location,
                    laneIndex,
                    delta,
                    BinaryArithmeticKind.Add),
                CreateWarpDimension(transform, location),
                CompareKind.LessThan)
            : transform.CreateCompare(
                location,
                laneIndex,
                delta,
                CompareKind.GreaterEqual))!;
    }

    /// <summary>
    /// Creates the condition that the mask of a xor shuffle or the source lane of
    /// a generic shuffle lies in the warp, [0, warp dimension - 1], which the
    /// shuffle origin is selected by. For a power-of-two warp size, the source
    /// lane of a xor shuffle, the lane xor the mask, lies in the warp if and only
    /// if the mask does. Otherwise, it depends on the lane, and the result is
    /// selected instead of the mask, which needs to be uniform.
    /// </summary>
    /// <param name="transform">The basic block transform.</param>
    /// <param name="source">The xor or generic shuffle.</param>
    /// <param name="origin">The rewritten mask or source lane.</param>
    /// <param name="resultInWarp">
    /// The condition to select the result of the shuffle by, or null.
    /// </param>
    /// <returns>
    /// The condition to select the origin by, a constant, or null.
    /// </returns>
    private Value? CreateOriginInWarp(
        BasicBlockTransform transform,
        Shuffle source,
        Value origin,
        out Value? resultInWarp)
    {
        var location = source.Location;
        resultInWarp = null;
        var sourceLane = origin;
        if (source.Kind == ShuffleKind.Xor &&
            (_warpSize is not int warpSize || !BitOperations.IsPow2(warpSize)))
        {
            sourceLane = transform.CreateArithmetic(
                location,
                transform.CreateSubGroupLaneIndexValue(location),
                origin,
                BinaryArithmeticKind.Xor);
        }
        var inWarp = transform.CreateCompare(
            location,
            sourceLane,
            CreateWarpDimension(transform, location),
            CompareKind.LessThan,
            CompareFlags.UnsignedOrUnordered);
        if (sourceLane == origin)
            return inWarp;
        resultInWarp = inWarp;
        return null;
    }

    /// <summary>
    /// Lowers a warp reduce value. Decomposes struct types into per-field
    /// reductions; leaves built-in types for later shuffle expansion.
    /// </summary>
    private static Value? LowerWarpReduce(
        BasicBlockTransform transform,
        WarpReduce value)
    {
        // Only lower non-built-in (struct) types here; builtin types are
        // expanded to shuffles by LowerWarpCollectives after specialization.
        if (value.IsBuiltIn)
            return value;

        var variable = transform.Rewrite(value.Variable)!;

        return LowerStructure(
            transform,
            value,
            variable,
            null,
            (transform, source, field, _) =>
                source.HasIntrinsicOperation
                ? transform.CreateWarpReduce(
                    source.Location, field, source.IntrinsicOp!.Value,
                    source.IntrinsicFlags, source.Kind)
                : transform.CreateWarpReduce(
                    source.Location, field,
                    transform.Rewrite(source.Operation!), source.Kind));
    }

    /// <summary>
    /// Lowers a warp scan value. Decomposes struct types into per-field
    /// scans; leaves built-in types for later shuffle expansion.
    /// </summary>
    private static Value? LowerWarpScan(
        BasicBlockTransform transform,
        WarpScan value)
    {
        // Only lower non-built-in (struct) types here; builtin types are
        // expanded to shuffles by LowerWarpCollectives after specialization.
        if (value.IsBuiltIn)
            return value;

        var variable = transform.Rewrite(value.Variable)!;

        // An exclusive scan splits its identity into fields with the variable
        return LowerStructure(
            transform,
            value,
            variable,
            RewriteOrNull(transform, value.Identity),
            (transform, source, field, fieldIdentity) =>
                source.HasIntrinsicOperation
                ? transform.CreateWarpScan(
                    source.Location, field,
                    source.IntrinsicOp!.Value, source.IntrinsicFlags, source.Kind,
                    fieldIdentity)
                : transform.CreateWarpScan(
                    source.Location, field,
                    transform.Rewrite(source.Operation!), source.Kind,
                    fieldIdentity));
    }

    /// <summary>
    /// Lowers a group reduce value. Decomposes struct types into per-field
    /// reductions; leaves built-in types for LowerGroupCollectives.
    /// </summary>
    private static Value? LowerGroupReduce(
        BasicBlockTransform transform,
        GroupReduce value)
    {
        if (value.IsBuiltIn)
            return value;

        var variable = transform.Rewrite(value.Variable)!;

        return LowerStructure(
            transform,
            value,
            variable,
            transform.Rewrite(value.Identity),
            (transform, source, field, fieldIdentity) =>
                source.HasIntrinsicOperation
                ? transform.CreateGroupReduce(
                    source.Location, field, source.IntrinsicOp!.Value,
                    source.IntrinsicFlags, source.Kind, fieldIdentity)
                : transform.CreateGroupReduce(
                    source.Location, field, transform.Rewrite(source.Operation!),
                    source.Kind, fieldIdentity));
    }

    /// <summary>
    /// Lowers a group scan value. Decomposes struct types into per-field
    /// scans; leaves built-in types for LowerGroupCollectives.
    /// </summary>
    private static Value? LowerGroupScan(
        BasicBlockTransform transform,
        GroupScan value)
    {
        if (value.IsBuiltIn)
            return value;

        var variable = transform.Rewrite(value.Variable)!;

        return LowerStructure(
            transform,
            value,
            variable,
            transform.Rewrite(value.Identity),
            (transform, source, field, fieldIdentity) =>
                source.HasIntrinsicOperation
                ? transform.CreateGroupScan(
                    source.Location, field, source.IntrinsicOp!.Value,
                    source.IntrinsicFlags, source.Kind, fieldIdentity)
                : transform.CreateGroupScan(
                    source.Location, field, transform.Rewrite(source.Operation!),
                    source.Kind, fieldIdentity));
    }

    /// <summary>
    /// Resolves an optional operand into the current generation, preserving null.
    /// </summary>
    /// <param name="transform">The block transform.</param>
    /// <param name="value">The operand, or null.</param>
    /// <returns>The resolved operand, or null.</returns>
    private static Value? RewriteOrNull(BasicBlockTransform transform, Value? value) =>
        value is null ? null : transform.Rewrite(value);

}

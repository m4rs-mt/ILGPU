// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LowerWarpCollectives.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime;
using ILGPU.Util;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ILGPUC.IR.Transformations;

/// <summary>
/// Lowers <see cref="WarpReduce"/> and <see cref="WarpScan"/> nodes into unrolled
/// shuffle-based sequences for backends without native warp collective support.
/// Runs before <see cref="AcceleratorSpecializer"/> — twice, around
/// <see cref="LowerGroupCollectives"/> (which emits fresh warp collective nodes) —
/// with the warp size provided by the injected
/// <see cref="ArchitectureSpecification"/>.
/// </summary>
/// <remarks>
/// The <see cref="ArchitectureSpecification.GroupFeatures"/> of CUDA and ROCm keep
/// the nodes that the target reduces or scans natively. Targets with ballot ranks
/// (CUDA, ROCm, Metal and OpenCL) turn sums and prefix sums of values that are 0 or
/// 1 into counts of a warp ballot (warp predicate barriers, which Metal emits as
/// SIMD-group sums and prefix sums, and OpenCL as a ballot or as sub-group sums and
/// prefix sums, see <c>CLLanguageConfiguration</c>), and rank the lanes of a warp
/// radix sort with them, which then moves the values of a warp through shared
/// memory. The native forms combine the active lanes only, which is correct for the
/// full warps and the partial last warp of a group (a prefix of active lanes) that
/// the warp collectives support.
/// </remarks>
/// <param name="args">The transformation args.</param>
/// <param name="specification">The target architecture specification.</param>
sealed class LowerWarpCollectives(
    TransformationArgs args,
    ArchitectureSpecification specification) : Transformation(args)
{
    /// <summary>
    /// The number of bits of the digits that a warp radix sort on a target with
    /// ballot ranks sorts the values of a warp by in one pass.
    /// </summary>
    private const int BallotRadixDigitBits = 2;

    private readonly int? _warpSize = specification.WarpSize;

    /// <summary>
    /// Returns true if the given type is a 64-bit type.
    /// </summary>
    private static bool Is64Bit(BasicValueType type) =>
        type is BasicValueType.Int64 or BasicValueType.Float64;

    /// <summary>
    /// Returns true if the target backend supports native emission for the
    /// given warp reduce operation, meaning the node should NOT be lowered.
    /// </summary>
    private bool SupportsNativeWarpReduce(
        BinaryArithmeticKind op,
        BasicValueType type) =>
        specification.AcceleratorType switch
        {
            // Metal: simd_sum, simd_min, simd_max, simd_and, simd_or,
            // simd_xor, simd_product (32-bit and smaller types only), with
            // unsigned operands for an unsigned minimum or maximum
            AcceleratorType.Metal => !Is64Bit(type) && op is
                BinaryArithmeticKind.Add or BinaryArithmeticKind.Min or
                BinaryArithmeticKind.Max or BinaryArithmeticKind.And or
                BinaryArithmeticKind.Or or BinaryArithmeticKind.Xor or
                BinaryArithmeticKind.Mul,
            // OpenCL: sub_group_reduce_add, sub_group_reduce_min,
            // sub_group_reduce_max, with unsigned operands for an unsigned
            // minimum or maximum
            AcceleratorType.OpenCL => op is
                BinaryArithmeticKind.Add or BinaryArithmeticKind.Min or
                BinaryArithmeticKind.Max,
            // CPU uses a direct masked-reduce helper so inactive lanes
            // (for partial SIMD groups in the last launch chunk)
            // contribute the identity instead of polluting the result.
            AcceleratorType.CPU => true,
            // CUDA (sm_80 and newer): __reduce_{add,min,max}_sync for 32-bit
            // integers and __reduce_{and,or,xor}_sync on their bits
            _ when specification.HasGroupFeatures(
                GroupCollectiveFeatures.WarpReduceSync) =>
                type == BasicValueType.Int32 && op is
                    BinaryArithmeticKind.Add or BinaryArithmeticKind.Min or
                    BinaryArithmeticKind.Max or BinaryArithmeticKind.And or
                    BinaryArithmeticKind.Or or BinaryArithmeticKind.Xor,
            // ROCm: __ockl_wfred_<op>_<type> of the device library
            _ when specification.HasGroupFeatures(
                GroupCollectiveFeatures.WaveReduceDpp) =>
                SupportsWaveOperation(op, type),
            // CUDA before sm_80: no native warp reduce, must be lowered
            _ => false
        };

    /// <summary>
    /// Returns true if the given operation and type use a wavefront reduction
    /// and scan (<c>__ockl_wfred_*</c>, <c>__ockl_wfscan_*</c>) of the ROCm
    /// device library: add, min, max and the bitwise operations of 32-bit and
    /// 64-bit integers.
    /// </summary>
    /// <remarks>
    /// Floats keep the shuffles: the minimum and maximum of the device library
    /// return the other operand if one operand is NaN, where the shuffles
    /// return NaN, and its sums fill the lanes that a step shifts out with
    /// +0.0, which turns a sum of -0.0 into +0.0.
    /// </remarks>
    private static bool SupportsWaveOperation(
        BinaryArithmeticKind op,
        BasicValueType type) =>
        type is BasicValueType.Int32 or BasicValueType.Int64 && op is
            BinaryArithmeticKind.Add or BinaryArithmeticKind.Min or
            BinaryArithmeticKind.Max or BinaryArithmeticKind.And or
            BinaryArithmeticKind.Or or BinaryArithmeticKind.Xor;

    /// <summary>
    /// Returns true if the target backend supports native emission for the
    /// given warp scan. The native exclusive scans of Metal and OpenCL give the
    /// first lane a fixed value instead of the identity of the scan, so an
    /// exclusive scan is native there only if its identity is that value (see
    /// <see cref="IsNativeExclusiveIdentity(WarpScan, Value?)"/>).
    /// </summary>
    /// <param name="scan">The warp scan.</param>
    /// <param name="identity">
    /// The identity to check instead of the identity of the scan, if any.
    /// </param>
    private bool SupportsNativeWarpScan(WarpScan scan, Value? identity = null)
    {
        var op = scan.IntrinsicOp!.Value;
        var type = scan.BasicValueType;
        return specification.AcceleratorType switch
        {
            // Metal: simd_prefix_{inclusive,exclusive}_{sum,product}
            // (32-bit and smaller types only)
            AcceleratorType.Metal => !Is64Bit(type) && op is
                BinaryArithmeticKind.Add or BinaryArithmeticKind.Mul &&
                IsNativeExclusiveIdentity(scan, identity),
            // OpenCL: sub_group_scan_{inclusive,exclusive}_add etc.
            AcceleratorType.OpenCL => op is
                BinaryArithmeticKind.Add or BinaryArithmeticKind.Min or
                BinaryArithmeticKind.Max &&
                IsNativeExclusiveIdentity(scan, identity),
            // CPU uses a direct masked-scan helper, which starts exclusive
            // scans at their identity.
            AcceleratorType.CPU => true,
            // ROCm: __ockl_wfscan_<op>_<type> of the device library, whose
            // exclusive form gives the first lane the neutral element
            _ when specification.HasGroupFeatures(
                GroupCollectiveFeatures.WaveReduceDpp) =>
                SupportsWaveOperation(op, type) &&
                (scan.Kind == WarpScanKind.Inclusive ||
                    HasNeutralScanIdentity(scan, identity)),
            _ => false
        };
    }

    /// <summary>
    /// Returns true if the given scan is inclusive, or exclusive with the
    /// constant identity that the native exclusive scan of Metal or OpenCL
    /// gives the first lane, which is the neutral element of the operation (see
    /// <see cref="GetNeutralElement"/>): 0 for an integer addition, 1 for a
    /// multiplication, the largest value of the type for an integer minimum
    /// and the smallest value for an integer maximum. A float addition gives
    /// the first lane -0.0 on Metal (measured on Apple silicon) and +0.0 on
    /// OpenCL (the value that the OpenCL specification gives the work-group
    /// scans, which has not been verified on an OpenCL device, as none was
    /// available). Exclusive minimums and maximums of floats are never native:
    /// the value that the native scan gives the first lane (presumably
    /// infinity or minus infinity) has been verified on no device either.
    /// </summary>
    /// <param name="scan">The warp scan.</param>
    /// <param name="scanIdentity">
    /// The identity to check instead of the identity of the scan, if any.
    /// </param>
    private bool IsNativeExclusiveIdentity(WarpScan scan, Value? scanIdentity = null)
    {
        if (scan.Kind == WarpScanKind.Inclusive)
            return true;
        bool native = (scan.IntrinsicOp!.Value, scan.BasicValueType) switch
        {
            (BinaryArithmeticKind.Add, BasicValueType.Int8 or
                BasicValueType.Int16 or BasicValueType.Int32 or
                BasicValueType.Int64 or BasicValueType.Float16 or
                BasicValueType.Float32 or BasicValueType.Float64) => true,
            (BinaryArithmeticKind.Mul, BasicValueType.Int8 or
                BasicValueType.Int16 or BasicValueType.Int32 or
                BasicValueType.Float16 or BasicValueType.Float32) => true,
            (BinaryArithmeticKind.Min or BinaryArithmeticKind.Max,
                BasicValueType.Int32 or BasicValueType.Int64) => true,
            _ => false
        };
        if (!native || !HasNeutralScanIdentity(scan, scanIdentity))
            return false;
        // The first lane of a float addition is -0.0 on Metal and +0.0 on OpenCL
        return scan.BasicValueType is not (BasicValueType.Float16 or
                BasicValueType.Float32 or BasicValueType.Float64) ||
            scan.IntrinsicOp!.Value != BinaryArithmeticKind.Add ||
            ((PrimitiveValue)(scanIdentity ?? scan.Identity!)).IsNegativeZero ==
                (specification.AcceleratorType == AcceleratorType.Metal);
    }

    /// <summary>
    /// Returns the neutral element of the operation of the given scan, which an
    /// exclusive scan with another identity starts from before it applies its
    /// identity once (see <see cref="LowerScan"/>), or null if the operation has
    /// none for the type. A float addition starts from -0.0, which is neutral
    /// for every value, except on OpenCL, whose native scans start from +0.0.
    /// </summary>
    private PrimitiveValueBox? GetNeutralElement(WarpScan scan)
    {
        var type = scan.BasicValueType;
        var op = scan.IntrinsicOp!.Value;
        if (type is BasicValueType.Float16 or BasicValueType.Float32 or
            BasicValueType.Float64)
        {
            double? neutral = op switch
            {
                BinaryArithmeticKind.Add =>
                    specification.AcceleratorType == AcceleratorType.OpenCL
                        ? 0.0
                        : -0.0,
                BinaryArithmeticKind.Mul => 1.0,
                BinaryArithmeticKind.Min => double.PositiveInfinity,
                BinaryArithmeticKind.Max => double.NegativeInfinity,
                _ => null,
            };
            return neutral is not double value
                ? null
                : new PrimitiveValueBox(type, type switch
                {
                    BasicValueType.Float16 =>
                        BitConverter.HalfToUInt16Bits((Half)value),
                    BasicValueType.Float32 =>
                        BitConverter.SingleToInt32Bits((float)value),
                    _ => BitConverter.DoubleToInt64Bits(value),
                });
        }

        int bits = GetIntBits(type);
        if (bits == 0 || bits == 1 && op is
            BinaryArithmeticKind.Add or BinaryArithmeticKind.Mul)
        {
            return null;
        }
        // Raw values are sign-extended to long, and a bool is unsigned
        bool unsigned = scan.IsUnsigned;
        long largest = bits == 1 ? 1 : long.MaxValue >> (64 - bits);
        long? raw = op switch
        {
            BinaryArithmeticKind.Add or BinaryArithmeticKind.Or or
                BinaryArithmeticKind.Xor => 0,
            BinaryArithmeticKind.Mul => 1,
            BinaryArithmeticKind.And => bits == 1 ? 1 : -1,
            BinaryArithmeticKind.Min => unsigned && bits > 1 ? -1 : largest,
            BinaryArithmeticKind.Max => unsigned || bits == 1 ? 0 : ~largest,
            _ => null,
        };
        return raw is long rawValue ? new PrimitiveValueBox(type, rawValue) : null;
    }

    /// <summary>
    /// Returns the number of bits of the given integer type, or 0 for any
    /// other type.
    /// </summary>
    private static int GetIntBits(BasicValueType type) =>
        type switch
        {
            BasicValueType.Int1 => 1,
            BasicValueType.Int8 => 8,
            BasicValueType.Int16 => 16,
            BasicValueType.Int32 => 32,
            BasicValueType.Int64 => 64,
            _ => 0,
        };

    /// <summary>
    /// Returns true if the identity of the given scan is a constant and the
    /// neutral element of its operation (either zero for a float addition), so
    /// that the scan does not have to apply it to the values of the lanes.
    /// </summary>
    /// <param name="scan">The warp scan.</param>
    /// <param name="scanIdentity">
    /// The identity to check instead of the identity of the scan, if any.
    /// </param>
    private bool HasNeutralScanIdentity(WarpScan scan, Value? scanIdentity = null)
    {
        if ((scanIdentity ?? scan.Identity) is not PrimitiveValue identity ||
            GetNeutralElement(scan) is not PrimitiveValueBox neutral)
        {
            return false;
        }
        int shift = 64 - GetIntBits(neutral.BasicValueType);
        return neutral.BasicValueType switch
        {
            // Compares -0.0 and +0.0 as equal
            BasicValueType.Float16 => identity.Float16Value == neutral.Float16Value,
            BasicValueType.Float32 => identity.Float32Value == neutral.Float32Value,
            BasicValueType.Float64 => identity.Float64Value == neutral.Float64Value,
            BasicValueType.Int1 => identity.Int1Value == neutral.Int1Value,
            _ => identity.RawValue << shift == neutral.RawValue << shift,
        };
    }

    /// <summary>
    /// Returns the condition of a sum or prefix sum whose 32-bit operand is 1
    /// if the condition holds and 0 otherwise, which a warp ballot counts, or
    /// null if the target has no ballot ranks or the operand has another form.
    /// </summary>
    private Value? TryGetBallotCondition(
        BasicBlockTransform transform,
        BinaryArithmeticKind op,
        Value variable)
    {
        if (!specification.HasGroupFeatures(GroupCollectiveFeatures.BallotRank) ||
            op != BinaryArithmeticKind.Add ||
            variable is not Predicate
            {
                BasicValueType: BasicValueType.Int32,
                TrueValue: PrimitiveValue trueValue,
                FalseValue: PrimitiveValue falseValue,
            } predicate)
        {
            return null;
        }

        var condition = transform.Rewrite(predicate.Condition).AsNotNull();
        return (trueValue.Int32Value, falseValue.Int32Value) switch
        {
            (1, 0) => condition,
            (0, 1) => transform.CreateArithmetic(
                predicate.Location,
                condition,
                UnaryArithmeticKind.Not).AsNotNull(),
            _ => null
        };
    }

    /// <summary>
    /// Maps IR values that need lowering.
    /// </summary>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        DeferBlockValueMapping = true;
        MapBasicBlockValue<WarpReduce>(LowerReduce);
        MapBasicBlockValue<WarpScan>(LowerScan);
        MapBasicBlockValue<WarpRadixSort>(LowerRadixSort);
    }

    #region Loops

    /// <summary>
    /// Lowers the collectives of the module, and then the collectives whose
    /// lowering splits their block: the reductions without native support of a
    /// known warp size (see <see cref="LowerReduceSites(Module)"/>), or, if the
    /// warp size is unknown at compile time, the loops (see
    /// <see cref="LowerLoopSites(Module)"/>).
    /// </summary>
    protected override Module TransformInternal(Module module)
    {
        var current = base.TransformInternal(module);
        return _warpSize.HasValue
            ? LowerReduceSites(current)
            : LowerLoopSites(current);
    }

    /// <summary>
    /// If the warp size is unknown at compile time, such as the sub-group size of
    /// the generic OpenCL target, lowers a reduction or scan without a native
    /// function to a loop over the shuffle offsets 1, 2, 4, ... below the number
    /// of lanes of the warp, and a radix sort to loops over the bits of its keys
    /// and the lanes of the warp. The loops split the block of a collective, so
    /// every pass over the module lowers the first of them in every block, and the
    /// next pass the collectives that its split moved to a new block, until none
    /// is left.
    /// </summary>
    private Module LowerLoopSites(Module module)
    {
        var current = module;
        for (int sites = CountLoopSites(current); sites > 0;)
        {
            current = Transformer.Create(
                transformArgs => new LowerWarpCollectiveLoops(transformArgs, this))
                .Apply(Properties, TypeInformationManager, current);

            // Every pass lowers at least one collective and adds none
            int remaining = CountLoopSites(current);
            if (remaining >= sites)
            {
                throw new InvalidOperationException(
                    "The lowering of warp collectives to loops made no progress");
            }
            sites = remaining;
        }
        return current;
    }

    /// <summary>
    /// Returns the number of collectives in the module that are lowered to loops.
    /// </summary>
    private int CountLoopSites(Module module)
    {
        int count = 0;
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var value in block.Values)
                {
                    if (IsLoopSite(value))
                        ++count;
                }
            }
        }
        return count;
    }

    /// <summary>
    /// Returns true if the given value is a reduction or scan without a native
    /// function, or a radix sort, which is lowered to a loop as the warp size is
    /// unknown at compile time. The loops count with sub-group counts, a ballot or
    /// a sum depending on the target (see
    /// <see cref="LowerReduceLoop"/> and <see cref="LowerRadixSortLoop"/>).
    /// </summary>
    internal bool IsLoopSite(Value value) =>
        !_warpSize.HasValue && value switch
        {
            WarpReduce reduce => reduce.HasIntrinsicOperation &&
                !SupportsNativeWarpReduce(
                    reduce.IntrinsicOp!.Value,
                    reduce.BasicValueType),
            WarpScan scan => scan.HasIntrinsicOperation &&
                !SupportsNativeWarpScan(scan),
            WarpRadixSort => true,
            _ => false,
        };

    /// <summary>
    /// Lowers a reduction, scan or radix sort of a warp size unknown at compile
    /// time: splits its block at the collective, emits the loop in new blocks, and
    /// continues with the rest of the block after the last of them.
    /// </summary>
    internal void LowerLoopSite(
        MethodTransform transform,
        BasicBlockValue site)
    {
        var location = site.Location;
        var oldBlock = site.BasicBlock;
        var preHeader = transform.GetBasicBlockTransform(oldBlock);
        var current = transform.CreateBasicBlock(location, "warpCollective")
            .AsNotNullCast<BasicBlockTransform>();
        var exit = transform.CreateBasicBlock(location, "warpCollectiveExit")
            .AsNotNullCast<BasicBlockTransform>();

        // Move the values after the collective to the exit block
        preHeader.UpdateLastByTerminatingAfter(site);
        transform.AppendTo(exit, toAppend: site.Next);
        preHeader.CreateUnconditionalTermination(current.BasicBlock);

        var result = site switch
        {
            WarpReduce reduce => LowerReduceLoop(transform, ref current, reduce),
            WarpScan scan => LowerScanLoop(transform, ref current, scan),
            WarpRadixSort sort => LowerRadixSortLoop(transform, ref current, sort),
            _ => throw new NotSupportedException(),
        };
        current.CreateUnconditionalTermination(exit.BasicBlock);

        transform.CompleteBlockSplit(preHeader, exit, oldBlock);
        transform.Replace(site, result);
    }

    /// <summary>
    /// Lowers a reduction of a warp size unknown at compile time to a loop: in the
    /// step with offset k, every lane i whose lane i + k runs combines its value
    /// with the value of that lane, so lane i holds the reduction of the lanes
    /// [i, i + 2k), and after the last step, whose offset is below the number of
    /// lanes, lane 0 holds the reduction of the warp. An all-reduce broadcasts it.
    /// </summary>
    /// <remarks>
    /// The number of running lanes is a native reduction, as the warp dimension
    /// can be more than the number of lanes that run, such as in the last warp of
    /// an implicitly grouped launch, whose threads beyond its extent return. The
    /// steps ignore the values of lanes that do not run, so constants, whose
    /// shuffles are folded, are reduced over the running lanes as well.
    /// </remarks>
    private Value LowerReduceLoop(
        MethodTransform method,
        ref BasicBlockTransform transform,
        WarpReduce reduce)
    {
        var location = reduce.Location;
        var data = transform.Rewrite(reduce.Variable).AsNotNull();
        var laneCount = CreateRunningLaneCount(transform, location);
        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);

        var value = CreateOffsetLoop(
            method,
            ref transform,
            location,
            data,
            laneCount,
            (loop, offset, current) => CreateRunningLaneReduceStep(
                loop, location, reduce, current, offset, laneIdx, laneCount));
        return CreateReduceResult(transform, location, reduce, value);
    }

    /// <summary>
    /// Lowers a scan of a warp size unknown at compile time to a loop: in the step
    /// with offset k, every lane i &gt;= k combines the value of lane i - k with its
    /// own (Hillis-Steele), until the offset reaches the warp dimension. An
    /// exclusive scan shifts the inclusive scan up by one lane and gives the first
    /// lane the identity.
    /// </summary>
    private Value LowerScanLoop(
        MethodTransform method,
        ref BasicBlockTransform transform,
        WarpScan scan)
    {
        var location = scan.Location;
        var data = transform.Rewrite(scan.Variable).AsNotNull();
        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);

        // A short last warp runs the same steps: its lanes read lower lanes only
        var inclusive = CreateOffsetLoop(
            method,
            ref transform,
            location,
            data,
            transform.CreateSubGroupDimensionValue(location),
            (loop, offset, current) =>
            {
                var shuffled = loop.CreateShuffle(
                    location,
                    current,
                    offset,
                    ShuffleKind.Up).AsNotNull();
                var applied = InlineApply(loop, location, scan, current, shuffled);
                var inRange = loop.CreateCompare(
                    location,
                    laneIdx,
                    offset,
                    CompareKind.GreaterEqual).AsNotNull();
                return loop.CreatePredicate(location, inRange, applied, current)
                    .AsNotNull();
            });

        if (scan.Kind == WarpScanKind.Inclusive)
            return inclusive;
        var identity = CreateFirstLaneIdentity(transform, scan, out var scanIdentity);
        return CreateExclusiveScan(
            transform,
            scan,
            location,
            inclusive,
            identity,
            scanIdentity);
    }

    /// <summary>
    /// Emits a loop whose steps have the offsets 1, 2, 4, ... below the given
    /// number of lanes, at least one, and continues <paramref name="transform"/> in
    /// the block after it.
    /// </summary>
    /// <remarks>
    /// The number of lanes is the same in every lane of a warp, so all lanes run
    /// the same steps. The offset and the value that a step passes to the next
    /// live in local variables, which <see cref="SSAConstruction"/> turns into phi
    /// values.
    /// </remarks>
    /// <param name="method">The method that the loop is added to.</param>
    /// <param name="transform">The current block.</param>
    /// <param name="location">The location of the collective.</param>
    /// <param name="data">The value of the current lane.</param>
    /// <param name="laneCount">The number of lanes.</param>
    /// <param name="step">
    /// Emits a step in the given block, given its offset and the value of the
    /// previous step, and returns the value of the step.
    /// </param>
    /// <returns>The value of the last step.</returns>
    private static BasicBlockValue CreateOffsetLoop(
        MethodTransform method,
        ref BasicBlockTransform transform,
        Location location,
        Value data,
        Value laneCount,
        Func<BasicBlockTransform, Value, Value, Value> step)
    {
        var intType = transform.ModuleBuilder.GetPrimitiveType(BasicValueType.Int32);
        var offsetVariable = transform.CreateAlloca(location, intType).AsNotNull();
        transform.CreateStore(
            location,
            offsetVariable,
            transform.CreatePrimitiveValue(location, 1));
        var valueVariable = transform.CreateAlloca(location, data.Type).AsNotNull();
        transform.CreateStore(location, valueVariable, data);

        var loop = method.CreateBasicBlock(location, "warpCollectiveStep")
            .AsNotNullCast<BasicBlockTransform>();
        var exit = method.CreateBasicBlock(location, "warpCollectiveStepsDone")
            .AsNotNullCast<BasicBlockTransform>();
        transform.CreateUnconditionalTermination(loop.BasicBlock);

        var offset = loop.CreateLoad(location, offsetVariable).AsNotNull();
        var current = loop.CreateLoad(location, valueVariable).AsNotNull();
        loop.CreateStore(location, valueVariable, step(loop, offset, current));

        // The next step, if its offset is below the number of lanes
        var nextOffset = loop.CreateArithmetic(
            location,
            offset,
            offset,
            BinaryArithmeticKind.Add).AsNotNull();
        loop.CreateStore(location, offsetVariable, nextOffset);
        var hasNextStep = loop.CreateCompare(
            location,
            nextOffset,
            laneCount,
            CompareKind.LessThan).AsNotNull();
        loop.CreateConditionalTermination(
            hasNextStep,
            loop.BasicBlock,
            exit.BasicBlock);

        transform = exit;
        return exit.CreateLoad(location, valueVariable).AsNotNull();
    }

    /// <summary>
    /// Lowers a radix sort of a warp size unknown at compile time to two nested
    /// loops: one step per bit of the key, from the lowest bit up, and in every
    /// step a loop over the running lanes, from which every lane takes the value
    /// whose new lane it is.
    /// </summary>
    /// <remarks>
    /// Every step sorts the values stably by one bit: a value with the bit 0
    /// moves to the lane given by the number of such values in lower lanes, a
    /// value with the bit 1 behind all values with the bit 0, at the number of
    /// values with the bit 1 in lower lanes. These numbers are sub-group counts (a
    /// ballot or a sum, depending on the target) of the running lanes, and so is
    /// the number of running lanes, which may be less than the warp dimension, such
    /// as in the last warp of an implicitly grouped launch, whose threads beyond
    /// its extent return.
    /// </remarks>
    private static Value LowerRadixSortLoop(
        MethodTransform method,
        ref BasicBlockTransform transform,
        WarpRadixSort sort)
    {
        var location = sort.Location;
        var data = transform.Rewrite(sort.Variable).AsNotNull();

        // A key without bits keeps the order of the lanes
        if (sort.NumBits <= 0)
            return data;
        var defaultValue = transform.Rewrite(sort.DefaultValue).AsNotNull();
        var extract = transform.Rewrite(sort.ExtractRadixBitsMethod)
            .AsNotNullCast<Method>();
        var zero = transform.CreatePrimitiveValue(location, 0);
        var one = transform.CreatePrimitiveValue(location, 1);
        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
        var laneCount = transform.CreateWarpReduce(
            location,
            one,
            BinaryArithmeticKind.Add,
            ArithmeticFlags.None,
            WarpReduceKind.AllReduce).AsNotNull();

        // The bit, the lane and the values that a step passes to the next live
        // in local variables, which SSAConstruction turns into phi values
        var intType = transform.ModuleBuilder.GetPrimitiveType(BasicValueType.Int32);
        var bitVariable = transform.CreateAlloca(location, intType).AsNotNull();
        var laneVariable = transform.CreateAlloca(location, intType).AsNotNull();
        var valueVariable = transform.CreateAlloca(location, data.Type).AsNotNull();
        var sortedVariable = transform.CreateAlloca(location, data.Type).AsNotNull();
        transform.CreateStore(location, bitVariable, zero);
        transform.CreateStore(location, valueVariable, data);

        var bitStep = method.CreateBasicBlock(location, "warpRadixSortBit")
            .AsNotNullCast<BasicBlockTransform>();
        var laneStep = method.CreateBasicBlock(location, "warpRadixSortLane")
            .AsNotNullCast<BasicBlockTransform>();
        var lanesDone = method.CreateBasicBlock(location, "warpRadixSortLanesDone")
            .AsNotNullCast<BasicBlockTransform>();
        var exit = method.CreateBasicBlock(location, "warpRadixSortDone")
            .AsNotNullCast<BasicBlockTransform>();
        transform.CreateUnconditionalTermination(bitStep.BasicBlock);

        // The new lane of the value of this lane
        var bit = bitStep.CreateLoad(location, bitVariable).AsNotNull();
        var value = bitStep.CreateLoad(location, valueVariable).AsNotNull();
        var call = bitStep.CreateCall(location, extract);
        call.Add(value);
        call.Add(bit);
        call.Add(one);
        var isZero = bitStep.CreateCompare(
            location,
            call.Seal(),
            zero,
            CompareKind.Equal).AsNotNull();
        var zeroCount = bitStep.CreatePredicate(location, isZero, one, zero)
            .AsNotNull();
        var zerosUpToLane = bitStep.CreateWarpScan(
            location,
            zeroCount,
            BinaryArithmeticKind.Add,
            ArithmeticFlags.None,
            WarpScanKind.Inclusive).AsNotNull();
        var zeros = bitStep.CreateWarpReduce(
            location,
            zeroCount,
            BinaryArithmeticKind.Add,
            ArithmeticFlags.None,
            WarpReduceKind.AllReduce).AsNotNull();
        // A value with the bit 1 moves behind the zeros, past the ones below it:
        // zeros + (laneIdx - zerosUpToLane)
        var zeroTarget = bitStep.CreateArithmetic(
            location,
            zerosUpToLane,
            one,
            BinaryArithmeticKind.Sub).AsNotNull();
        var onesBelow = bitStep.CreateArithmetic(
            location,
            laneIdx,
            zerosUpToLane,
            BinaryArithmeticKind.Sub).AsNotNull();
        var oneTarget = bitStep.CreateArithmetic(
            location,
            zeros,
            onesBelow,
            BinaryArithmeticKind.Add).AsNotNull();
        var target = bitStep.CreatePredicate(location, isZero, zeroTarget, oneTarget)
            .AsNotNull();
        bitStep.CreateStore(location, laneVariable, zero);
        bitStep.CreateStore(location, sortedVariable, defaultValue);
        bitStep.CreateUnconditionalTermination(laneStep.BasicBlock);

        // Take the value of the lane whose new lane is this lane
        var lane = laneStep.CreateLoad(location, laneVariable).AsNotNull();
        var sorted = laneStep.CreateLoad(location, sortedVariable).AsNotNull();
        var laneTarget = laneStep.CreateShuffle(
            location,
            target,
            lane,
            ShuffleKind.Generic).AsNotNull();
        var laneValue = laneStep.CreateShuffle(
            location,
            value,
            lane,
            ShuffleKind.Generic).AsNotNull();
        var isTarget = laneStep.CreateCompare(
            location,
            laneTarget,
            laneIdx,
            CompareKind.Equal).AsNotNull();
        laneStep.CreateStore(
            location,
            sortedVariable,
            laneStep.CreatePredicate(location, isTarget, laneValue, sorted)
                .AsNotNull());
        var nextLane = laneStep.CreateArithmetic(
            location,
            lane,
            one,
            BinaryArithmeticKind.Add).AsNotNull();
        laneStep.CreateStore(location, laneVariable, nextLane);
        laneStep.CreateConditionalTermination(
            laneStep.CreateCompare(
                location,
                nextLane,
                laneCount,
                CompareKind.LessThan).AsNotNull(),
            laneStep.BasicBlock,
            lanesDone.BasicBlock);

        // The next bit, if any
        lanesDone.CreateStore(
            location,
            valueVariable,
            lanesDone.CreateLoad(location, sortedVariable).AsNotNull());
        var nextBit = lanesDone.CreateArithmetic(
            location,
            lanesDone.CreateLoad(location, bitVariable).AsNotNull(),
            one,
            BinaryArithmeticKind.Add).AsNotNull();
        lanesDone.CreateStore(location, bitVariable, nextBit);
        lanesDone.CreateConditionalTermination(
            lanesDone.CreateCompare(
                location,
                nextBit,
                lanesDone.CreatePrimitiveValue(location, sort.NumBits),
                CompareKind.LessThan).AsNotNull(),
            bitStep.BasicBlock,
            exit.BasicBlock);

        transform = exit;
        return exit.CreateLoad(location, valueVariable).AsNotNull();
    }

    #endregion

    /// <summary>
    /// Inlines the intrinsic binary operation of a reduce node, producing a
    /// single <see cref="BinaryArithmeticValue"/>. A custom operation is rejected
    /// before the node is lowered.
    /// </summary>
    private static Value InlineApply(
        BasicBlockTransform transform,
        Location location,
        WarpReduce source,
        Value left,
        Value right) =>
        transform.CreateArithmetic(
            location,
            left,
            right,
            source.IntrinsicOp!.Value,
            source.IntrinsicFlags).AsNotNull();

    /// <summary>
    /// Inlines the intrinsic binary operation of a scan node. A custom operation
    /// is rejected before the node is lowered.
    /// </summary>
    private static Value InlineApply(
        BasicBlockTransform transform,
        Location location,
        WarpScan source,
        Value left,
        Value right) =>
        transform.CreateArithmetic(
            location,
            left,
            right,
            source.IntrinsicOp!.Value,
            source.IntrinsicFlags).AsNotNull();

    /// <summary>
    /// Attempts late recognition of a custom WarpReduce's operation.
    /// At frontend time, the lambda Method body may not be compiled yet,
    /// so TryRecognizeOperation deferred. By backend transform time, all
    /// methods are compiled and the body can be inspected.
    /// </summary>
    private static WarpReduce? TryConvertToIntrinsic(
        BasicBlockTransform transform,
        WarpReduce reduce)
    {
        if (reduce.HasIntrinsicOperation)
            return reduce;

        // Try late recognition of the custom operation
        var op = BasicBlockBuilder.TryRecognizeOperation(
            reduce.Operation,
            out var flags);
        if (op.HasValue)
        {
            // Create intrinsic variant to replace the custom one
            return transform.CreateWarpReduce(
                reduce.Location,
                transform.Rewrite(reduce.Variable),
                op.Value,
                flags,
                reduce.Kind) as WarpReduce;
        }

        return null;
    }

    /// <summary>
    /// Creates the number of lanes of the current warp that run, which every lane of
    /// the warp receives: a native warp sum of 1 on OpenCL
    /// (<c>sub_group_reduce_add</c>), and the population count of a ballot (a
    /// warp-level <see cref="PredicateBarrier"/>) on the other targets.
    /// </summary>
    /// <remarks>
    /// Every lowered reduction counts the lanes, so the count is on the path of
    /// every reduction of a full warp: on Metal, the ballot (<c>simd_ballot</c>)
    /// costs less than a sum (<c>simd_sum</c>).
    /// </remarks>
    private Value CreateRunningLaneCount(
        BasicBlockTransform transform,
        Location location)
    {
        if (specification.AcceleratorType == AcceleratorType.OpenCL)
        {
            return transform.CreateWarpReduce(
                location,
                transform.CreatePrimitiveValue(location, 1),
                BinaryArithmeticKind.Add,
                ArithmeticFlags.None,
                WarpReduceKind.AllReduce).AsNotNull();
        }
        return transform.CreateBarrier(
            location,
            PredicateBarrierKind.WarpLevel,
            transform.CreatePrimitiveValue(location, true),
            PredicateBarrierPredicateKind.PopCount).AsNotNull();
    }

    /// <summary>
    /// Maps a <see cref="WarpReduce"/>: a sum of values that are 0 or 1 becomes the
    /// population count of a ballot, a reduction that the backend supports natively
    /// stays as it is, and every other reduction is lowered after the values of the
    /// module are mapped, by <see cref="LowerReduceSite"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Value? LowerReduce(BasicBlockTransform transform, WarpReduce reduce)
    {
        // Try late recognition for custom operations whose Method body
        // wasn't compiled at frontend time
        reduce = TryConvertToIntrinsic(transform, reduce)
            ?? throw CollectiveDiagnostics.UnsupportedOperation(reduce);

        // A sum of values that are 0 or 1 is the number of lanes of a ballot,
        // which both kinds give every lane
        if (TryGetBallotCondition(
            transform,
            reduce.IntrinsicOp!.Value,
            reduce.Variable) is Value condition)
        {
            return transform.CreateBarrier(
                reduce.Location,
                PredicateBarrierKind.WarpLevel,
                condition,
                PredicateBarrierPredicateKind.PopCount);
        }

        // If the backend supports this operation natively, leave the node
        // for the ExpressionEmitter to emit via IntrinsicEmitter.
        if (reduce.HasIntrinsicOperation
            && SupportsNativeWarpReduce(
                reduce.IntrinsicOp!.Value,
                reduce.BasicValueType))
        {
            return reduce;
        }

        // A target without a known warp size is lowered to a loop (see
        // TransformInternal); every other reduction is lowered after the values of
        // the module are mapped, as its lowering splits the block (see
        // LowerReduceSite)
        return reduce;
    }

    #region Reduction sites

    /// <summary>
    /// Lowers the reductions without native support of a known warp size (see
    /// <see cref="LowerReduceSite"/>) in a single pass over the module: a block
    /// with several reductions is split at every one of them, in order.
    /// </summary>
    private Module LowerReduceSites(Module module)
    {
        var current = module;
        if (!HasReduceSites(current))
            return current;

        current = Transformer.Create(
            transformArgs => new LowerWarpReduceSites(transformArgs, this))
            .Apply(Properties, TypeInformationManager, current);
        if (HasReduceSites(current))
        {
            throw new InvalidOperationException(
                "The lowering of warp reductions left a reduction");
        }
        return current;
    }

    /// <summary>
    /// Returns true if the module has a reduction that is lowered to shuffles.
    /// </summary>
    private bool HasReduceSites(Module module)
    {
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var value in block.Values)
                {
                    if (IsReduceSite(value))
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Returns true if the given value is a reduction without native support of a
    /// known warp size, which is lowered to shuffles.
    /// </summary>
    internal bool IsReduceSite(Value value) =>
        _warpSize.HasValue &&
        value is WarpReduce reduce &&
        reduce.HasIntrinsicOperation &&
        !SupportsNativeWarpReduce(reduce.IntrinsicOp!.Value, reduce.BasicValueType);

    /// <summary>
    /// Lowers a <see cref="WarpReduce"/> without native support to shuffles: splits
    /// its block at the reduction, branches on the number of running lanes of the
    /// warp to the reduction of a full warp or the reduction of the running lanes,
    /// and continues with the rest of the block after them.
    /// </summary>
    /// <remarks>
    /// A warp can run fewer lanes than the warp size, such as the last warp of a
    /// group or of an implicitly grouped launch, whose threads beyond the extent
    /// return, and a shuffle from a lane that does not run is undefined. As every
    /// lane of the warp counts the same running lanes, all lanes take the same
    /// branch: a full warp reduces with the shuffles of every lane (a butterfly for
    /// an all-reduce), and a warp with fewer running lanes with the shuffles of
    /// running lanes only (see <see cref="CreateRunningLaneReduce"/>).
    /// </remarks>
    internal void LowerReduceSite(MethodTransform transform, WarpReduce site)
    {
        var location = site.Location;
        var oldBlock = site.BasicBlock;
        var fullWarp = CreateBlock(transform, location, "fullWarpReduce");
        var partialWarp = CreateBlock(transform, location, "partialWarpReduce");
        var reduced = CreateBlock(transform, location, "warpReduceDone");
        var exit = CreateBlock(transform, location, "warpReduceExit");

        // Move the values after the reduction to the exit block
        var preHeader = transform.BeginBlockSplit(
            site,
            exit,
            [site.Variable]);

        int ws = _warpSize!.Value;
        var data = transform.Rewrite(site.Variable).AsNotNull();
        var resultVariable = preHeader.CreateAlloca(location, data.Type).AsNotNull();
        var laneCount = CreateRunningLaneCount(preHeader, location);
        var isFullWarp = preHeader.CreateCompare(
            location,
            laneCount,
            preHeader.CreatePrimitiveValue(location, ws),
            CompareKind.Equal).AsNotNull();
        preHeader.CreateConditionalTermination(
            isFullWarp,
            fullWarp.BasicBlock,
            partialWarp.BasicBlock);

        fullWarp.CreateStore(
            location,
            resultVariable,
            CreateFullWarpReduce(fullWarp, location, site, data, ws));
        fullWarp.CreateUnconditionalTermination(reduced.BasicBlock);

        partialWarp.CreateStore(
            location,
            resultVariable,
            CreateRunningLaneReduce(partialWarp, location, site, data, ws, laneCount));
        partialWarp.CreateUnconditionalTermination(reduced.BasicBlock);

        var result = reduced.CreateLoad(location, resultVariable).AsNotNull();
        reduced.CreateUnconditionalTermination(exit.BasicBlock);

        transform.CompleteBlockSplit(preHeader, exit, oldBlock);
        transform.Replace(site, result);
    }

    /// <summary>
    /// Creates a new block of the given method.
    /// </summary>
    private static BasicBlockTransform CreateBlock(
        MethodTransform transform,
        Location location,
        string name) =>
        transform.CreateBasicBlock(location, name)
            .AsNotNullCast<BasicBlockTransform>();

    /// <summary>
    /// Creates the reduction of a full warp: in the step with offset k (the warp
    /// size / 2, ..., 2, 1), every lane combines its value with the value of lane
    /// i ^ k for an all-reduce (a butterfly, after which every lane holds the
    /// reduction), and with the value of lane i + k for a reduction, after which
    /// lane 0 holds it.
    /// </summary>
    private static Value CreateFullWarpReduce(
        BasicBlockTransform transform,
        Location location,
        WarpReduce reduce,
        Value data,
        int warpSize)
    {
        var shuffleKind = reduce.Kind == WarpReduceKind.AllReduce
            ? ShuffleKind.Xor
            : ShuffleKind.Down;
        var value = data;
        for (int offset = warpSize / 2; offset >= 1; offset >>= 1)
        {
            var offsetValue = transform.CreatePrimitiveValue(location, offset);
            var shuffled = transform.CreateShuffle(
                location, value, offsetValue, shuffleKind).AsNotNull();
            value = InlineApply(transform, location, reduce, value, shuffled);
        }
        return value;
    }

    /// <summary>
    /// Creates the reduction of the running lanes of a warp, which are a prefix of
    /// the warp of the given number of lanes (see <see cref="LowerReduceSite"/>).
    /// </summary>
    /// <remarks>
    /// A warp can run fewer lanes than the warp size, such as the last warp of a
    /// group or of an implicitly grouped launch, whose threads beyond the extent
    /// return, and a shuffle from a lane that does not run is undefined. The
    /// sequence assumes that the running lanes are a prefix of the warp (lanes 0 to
    /// n - 1), as they are in these cases; warps whose running lanes are not a
    /// prefix, such as those of divergent collectives, are not supported. In the
    /// step with offset k (the warp size / 2, ..., 2, 1), every lane i whose lane
    /// i + k runs combines its value with the value of that lane, so lane 0
    /// receives the reduction of the running lanes, and an all-reduce broadcasts it
    /// to every lane. As the steps combine only running lanes, the result of a
    /// value that the shuffles fold (a constant or a kernel parameter) is the
    /// reduction over the running lanes as well. A full warp, whose lanes all run,
    /// takes a branch to the shuffles of every lane instead.
    /// </remarks>
    private static Value CreateRunningLaneReduce(
        BasicBlockTransform transform,
        Location location,
        WarpReduce reduce,
        Value data,
        int warpSize,
        Value laneCount)
    {
        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
        var value = data;
        for (int offset = warpSize / 2; offset >= 1; offset >>= 1)
        {
            value = CreateRunningLaneReduceStep(
                transform,
                location,
                reduce,
                value,
                transform.CreatePrimitiveValue(location, offset),
                laneIdx,
                laneCount);
        }
        return CreateReduceResult(transform, location, reduce, value);
    }

    /// <summary>
    /// Creates a step of the reduction of the running lanes, whose offset is the
    /// given value: every lane whose lane at the offset below it runs combines its
    /// value with that of the lane, and the other lanes keep their value.
    /// </summary>
    private static Value CreateRunningLaneReduceStep(
        BasicBlockTransform transform,
        Location location,
        WarpReduce reduce,
        Value value,
        Value offset,
        Value laneIdx,
        Value laneCount)
    {
        var shuffled = transform.CreateShuffle(
            location, value, offset, ShuffleKind.Down).AsNotNull();
        var applied = InlineApply(transform, location, reduce, value, shuffled);
        var source = transform.CreateArithmetic(
            location,
            laneIdx,
            offset,
            BinaryArithmeticKind.Add).AsNotNull();
        var inRange = transform.CreateCompare(
            location,
            source,
            laneCount,
            CompareKind.LessThan).AsNotNull();
        return transform.CreatePredicate(location, inRange, applied, value)
            .AsNotNull();
    }

    /// <summary>
    /// Returns the result of a reduction whose lane 0 holds the reduction of the
    /// warp: lane 0 for a reduce, and every lane for an all-reduce.
    /// </summary>
    private static Value CreateReduceResult(
        BasicBlockTransform transform,
        Location location,
        WarpReduce reduce,
        Value value)
    {
        if (reduce.Kind != WarpReduceKind.AllReduce)
            return value;
        return transform.CreateBroadcast(
            location,
            value,
            transform.CreatePrimitiveValue(location, 0),
            BroadcastKind.WarpLevel).AsNotNull();
    }

    #endregion

    /// <summary>
    /// Lowers a <see cref="WarpScan"/> to an unrolled shuffle sequence.
    /// Skips lowering when the backend supports native emission. An exclusive
    /// scan whose identity is not the neutral element of its operation scans
    /// from the neutral element, natively if the backend can, and combines its
    /// identity with the result of every lane: the first lane receives the
    /// identity and lane i the identity combined with the values of lanes 0 to
    /// i - 1.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Value? LowerScan(BasicBlockTransform transform, WarpScan scan)
    {
        if (!scan.HasIntrinsicOperation)
            throw CollectiveDiagnostics.UnsupportedOperation(scan);

        // A prefix sum of values that are 0 or 1 counts the lanes of a ballot
        // below the current lane (0 in the first lane, so the identity of an
        // exclusive scan must be 0), plus the own value of an inclusive scan
        if ((scan.Kind == WarpScanKind.Inclusive ||
            HasNeutralScanIdentity(scan)) &&
            TryGetBallotCondition(
                transform,
                scan.IntrinsicOp!.Value,
                scan.Variable) is Value condition)
        {
            var exclusive = transform.CreateBarrier(
                scan.Location,
                PredicateBarrierKind.WarpLevel,
                condition,
                PredicateBarrierPredicateKind.ExclusivePopCount).AsNotNull();
            return scan.Kind == WarpScanKind.Exclusive
                ? exclusive
                : transform.CreateArithmetic(
                    scan.Location,
                    exclusive,
                    transform.Rewrite(scan.Variable).AsNotNull(),
                    BinaryArithmeticKind.Add);
        }

        if (SupportsNativeWarpScan(scan))
            return scan;

        // A non-neutral identity is applied once, to the native scan of the
        // neutral element if the backend has one
        var location = scan.Location;
        var identity = CreateFirstLaneIdentity(transform, scan, out var scanIdentity);
        if (scanIdentity is not null && SupportsNativeWarpScan(scan, identity))
        {
            var nativeScan = transform.CreateWarpScan(
                location,
                transform.Rewrite(scan.Variable).AsNotNull(),
                scan.IntrinsicOp!.Value,
                scan.IntrinsicFlags,
                WarpScanKind.Exclusive,
                identity).AsNotNull();
            return ApplyScanIdentity(transform, scan, scanIdentity, nativeScan);
        }

        if (!_warpSize.HasValue)
            return scan;

        var data = transform.Rewrite(scan.Variable)!;
        int ws = _warpSize.Value;

        if (scan.Kind == WarpScanKind.Inclusive)
            return LowerInclusiveScan(transform, scan, location, data, ws);

        // Exclusive scan: compute inclusive scan, then shift right by 1
        // and insert identity at lane 0 using Predicate (select).
        var inclusive = LowerInclusiveScan(transform, scan, location, data, ws);
        return CreateExclusiveScan(
            transform,
            scan,
            location,
            inclusive,
            identity,
            scanIdentity);
    }

    /// <summary>
    /// Shifts an inclusive scan up by one lane, gives lane 0 the given first-lane
    /// identity and applies the identity of the scan once, if there is one (see
    /// <see cref="CreateFirstLaneIdentity"/>).
    /// </summary>
    private static Value CreateExclusiveScan(
        BasicBlockTransform transform,
        WarpScan scan,
        Location location,
        Value inclusive,
        Value? identity,
        Value? scanIdentity)
    {
        var one = transform.CreatePrimitiveValue(location, 1);
        var shifted = transform.CreateShuffle(
            location, inclusive, one, ShuffleKind.Up)!;

        if (identity is not null)
        {
            // Lane 0 receives identity, all others receive shifted value.
            var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
            var zero = transform.CreatePrimitiveValue(location, 0);
            var isFirstLane = transform.CreateCompare(
                location, laneIdx, zero, CompareKind.Equal);
            shifted = transform.CreatePredicate(
                location, isFirstLane, identity, shifted).AsNotNull();
        }

        return scanIdentity is null
            ? shifted
            : ApplyScanIdentity(transform, scan, scanIdentity, shifted);
    }

    /// <summary>
    /// Returns the value that the first lane of the scan of the lanes receives:
    /// the identity of the scan, or the neutral element of its operation for an
    /// exclusive scan whose identity is not the neutral element. Such a scan
    /// applies its identity once, to the result of every lane (see
    /// <see cref="ApplyScanIdentity"/>), as CUB and std::exclusive_scan do.
    /// </summary>
    /// <param name="transform">The current transform.</param>
    /// <param name="scan">The warp scan.</param>
    /// <param name="scanIdentity">
    /// The identity to apply to the result, or null if there is none.
    /// </param>
    private Value? CreateFirstLaneIdentity(
        BasicBlockTransform transform,
        WarpScan scan,
        out Value? scanIdentity)
    {
        scanIdentity = null;
        if (scan.Identity is null)
            return null;
        var identity = transform.Rewrite(scan.Identity).AsNotNull();
        if (scan.Kind != WarpScanKind.Exclusive ||
            HasNeutralScanIdentity(scan) ||
            GetNeutralElement(scan) is not PrimitiveValueBox neutral)
        {
            return identity;
        }
        scanIdentity = identity;
        return transform.CreatePrimitiveValue(scan.Location, neutral);
    }

    /// <summary>
    /// Returns the identity of the given exclusive scan combined with the result
    /// of its scan from the neutral element, which applies the identity once.
    /// </summary>
    private static Value ApplyScanIdentity(
        BasicBlockTransform transform,
        WarpScan scan,
        Value scanIdentity,
        Value result) =>
        InlineApply(transform, scan.Location, scan, scanIdentity, result);

    /// <summary>
    /// Lowers an inclusive scan using the Hillis-Steele algorithm with ShuffleUp.
    /// Uses <see cref="Predicate"/> (select) to guard lanes below the current
    /// delta from applying the operation with undefined shuffle results.
    /// </summary>
    /// <remarks>
    /// Every lane reads lower lanes only, which run if the lane runs, as the running
    /// lanes are a prefix of the warp, so a warp with fewer running lanes needs no
    /// count of them.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Value LowerInclusiveScan(
        BasicBlockTransform transform,
        WarpScan scan,
        Location location,
        Value data,
        int warpSize)
    {
        // Hillis-Steele: for delta in [1, 2, 4, ..., warpSize/2]:
        //   other = ShuffleUp(value, delta)
        //   applied = op(value, other)
        //   value = (laneIdx >= delta) ? applied : value
        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
        var value = data;

        for (int delta = 1; delta < warpSize; delta <<= 1)
        {
            var deltaValue = transform.CreatePrimitiveValue(location, delta);
            var other = transform.CreateShuffle(
                location, value, deltaValue, ShuffleKind.Up)!;
            var applied = InlineApply(transform, location, scan, value, other);

            // Guard: only apply on lanes where laneIdx >= delta
            var cmp = transform.CreateCompare(
                location, laneIdx, deltaValue, CompareKind.GreaterEqual);
            value = transform.CreatePredicate(location, cmp, applied, value)!;
        }

        return value;
    }

    /// <summary>
    /// Lowers a <see cref="WarpRadixSort"/> into an unrolled shuffle-based
    /// radix sort sequence. The algorithm processes one bit at a time,
    /// performing an inclusive scan and per-lane scatter via shuffles. Targets
    /// with ballot ranks sort by 2-bit digits instead, which they rank with warp
    /// ballots and scatter through shared memory (see
    /// <see cref="LowerRadixSortWithBallots"/>).
    /// </summary>
    /// <remarks>
    /// A warp can run fewer lanes than the warp size, such as the last warp of a
    /// group or of an implicitly grouped launch, whose threads beyond the extent
    /// return. The sequence assumes that the running lanes are a prefix of the warp
    /// (lanes 0 to n - 1), as they are in these cases, and sorts the values of these
    /// lanes: the scans read lower lanes only, the last running lane provides the
    /// number of 0-bits, and the scatter reads the targets and values of all lanes,
    /// those of the lanes that do not run being undefined, from the last lane to the
    /// first, so that the running lane that moves to a lane, which is below every
    /// lane that does not run, is applied last.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Value? LowerRadixSort(
        BasicBlockTransform transform,
        WarpRadixSort sort)
    {
        // No warp size known: lowered to loops (see TransformInternal)
        if (!_warpSize.HasValue)
            return sort;

        var location = sort.Location;
        int ws = _warpSize.Value;
        int numBits = sort.NumBits;
        var extractMethod = transform.Rewrite(sort.ExtractRadixBitsMethod)
            .AsNotNull();

        var laneIdx = transform.CreateSubGroupLaneIndexValue(location);
        var value = transform.Rewrite(sort.Variable).AsNotNull();
        var extractTarget = (ModuleValues.Method)extractMethod;
        bool ballots =
            specification.HasGroupFeatures(GroupCollectiveFeatures.BallotRank);

        if (ballots)
        {
            return LowerRadixSortWithBallots(
                transform,
                location,
                value,
                extractTarget,
                laneIdx,
                ws,
                numBits);
        }

        var defaultValue = transform.Rewrite(sort.DefaultValue).AsNotNull();
        var zero = transform.CreatePrimitiveValue(location, 0);
        var one = transform.CreatePrimitiveValue(location, 1);
        Value? lastLane = null;
        var bitMaskOne = transform.CreatePrimitiveValue(location, 1);

        // Outer loop: one bit at a time (fully unrolled)
        for (int bitIdx = 0; bitIdx < numBits; ++bitIdx)
        {
            var bitIdxValue = transform.CreatePrimitiveValue(location, bitIdx);

            // key = ExtractRadixBits(value, bitIdx, 1)
            var callBuilder = transform.CreateCall(location, extractTarget);
            callBuilder.Add(value);
            callBuilder.Add(bitIdxValue);
            callBuilder.Add(bitMaskOne);
            Value key = callBuilder.Seal();

            // key0 = (key == 0) ? 1 : 0
            var keyIsZero = transform.CreateCompare(
                location, key, zero, CompareKind.Equal);
            var key0 = transform.CreatePredicate(
                location, keyIsZero, one, zero).AsNotNull();
            // key1 = 1 - key0
            var key1 = transform.CreateArithmetic(
                location, one, key0, BinaryArithmeticKind.Sub).AsNotNull();

            // Inclusive scan of key0, key1 via ShuffleUp (Hillis-Steele)
            for (int offset = 1; offset < ws - 1; offset <<= 1)
            {
                var offsetValue = transform.CreatePrimitiveValue(location, offset);
                var partialKey0 = transform.CreateShuffle(
                    location, key0, offsetValue, ShuffleKind.Up).AsNotNull();
                var partialKey1 = transform.CreateShuffle(
                    location, key1, offsetValue, ShuffleKind.Up).AsNotNull();

                // Guard: only apply on lanes where laneIdx >= offset
                var guard = transform.CreateCompare(
                    location, laneIdx, offsetValue, CompareKind.GreaterEqual);
                var guardedKey0 = transform.CreatePredicate(
                    location, guard, partialKey0, zero).AsNotNull();
                var guardedKey1 = transform.CreatePredicate(
                    location, guard, partialKey1, zero).AsNotNull();

                key0 = transform.CreateArithmetic(
                    location, key0, guardedKey0, BinaryArithmeticKind.Add)
                    .AsNotNull();
                key1 = transform.CreateArithmetic(
                    location, key1, guardedKey1, BinaryArithmeticKind.Add)
                    .AsNotNull();
            }

            // key1 += Shuffle(key0, last running lane) (total count of 0-bits)
            lastLane ??= transform.CreateArithmetic(
                location,
                CreateRunningLaneCount(transform, location),
                one,
                BinaryArithmeticKind.Sub).AsNotNull();
            var totalKey0 = transform.CreateShuffle(
                location, key0, lastLane, ShuffleKind.Generic).AsNotNull();
            key1 = transform.CreateArithmetic(
                location, key1, totalKey0, BinaryArithmeticKind.Add)
                .AsNotNull();

            // target = (key == 0) ? (key0 - 1) : (key1 - 1)
            var key0Minus1 = transform.CreateArithmetic(
                location, key0, one, BinaryArithmeticKind.Sub).AsNotNull();
            var key1Minus1 = transform.CreateArithmetic(
                location, key1, one, BinaryArithmeticKind.Sub).AsNotNull();
            var target = transform.CreatePredicate(
                location, keyIsZero, key0Minus1, key1Minus1).AsNotNull();

            // Scatter via per-lane shuffle (unrolled over warp size), from the last
            // lane to the first
            var newElement = defaultValue;
            for (int k = ws - 1; k >= 0; --k)
            {
                var kValue = transform.CreatePrimitiveValue(location, k);
                var targetLane = transform.CreateShuffle(
                    location, target, kValue, ShuffleKind.Generic).AsNotNull();
                var retrievedElement = transform.CreateShuffle(
                    location, value, kValue, ShuffleKind.Generic).AsNotNull();
                var isMyLane = transform.CreateCompare(
                    location, targetLane, laneIdx, CompareKind.Equal);
                newElement = transform.CreatePredicate(
                    location, isMyLane, retrievedElement, newElement)
                    .AsNotNull();
            }

            value = newElement;
        }

        return value;
    }

    /// <summary>
    /// Sorts the values of a warp on a target with ballot ranks, by digits of
    /// <see cref="BallotRadixDigitBits"/> bits per pass. A lane whose digit is d
    /// moves behind all lanes whose digit is below d, to their number plus the
    /// number of lanes below it whose digit is d, so lanes with the same digit keep
    /// their order. Warp ballots count the lanes of every digit value, and the
    /// values move through shared memory: every lane stores its value to the slot
    /// of its target and, after a warp barrier, loads the slot of its lane.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every target with <see cref="GroupCollectiveFeatures.BallotRank"/> takes this
    /// path: CUDA, ROCm, Metal and OpenCL, whose sub-group barrier fences local
    /// memory. Only the CPU and the targets without ballot ranks keep the shuffle
    /// sort.
    /// </para>
    /// <para>
    /// The slots of a warp are the elements of its lanes in a shared array of an
    /// element per thread of the largest group of the target. Every sort gets its
    /// own array, so a kernel with several sorts of wide keys uses that much shared
    /// memory for each of them. A second warp barrier after the loads keeps the
    /// next pass, and the next sort from the same call site, from storing to a
    /// slot that a lane of the warp has not loaded yet.
    /// </para>
    /// <para>
    /// The ballots count the active lanes only, and every lane below an active
    /// lane is active, as the active lanes of the partial last warp of a group are
    /// a prefix: the lanes below a lane whose digit has the largest value are the
    /// lanes below it with any other digit and those with its digit, and the
    /// targets of the active lanes are the slots of the active lanes. Metal counts
    /// the lanes with SIMD-group sums and prefix sums instead of ballots (see
    /// <c>MetalIntrinsicEmitter.EmitPredicateBarrier</c>).
    /// </para>
    /// </remarks>
    private static Value LowerRadixSortWithBallots(
        BasicBlockTransform transform,
        Location location,
        Value value,
        ModuleValues.Method extractTarget,
        Value laneIdx,
        int warpSize,
        int numBits)
    {
        var slotsGlobal = transform.ModuleBuilder.CreateScaledGlobal(
            location,
            value.Type,
            MemoryAddressSpace.Shared,
            1,
            GlobalArrayScale.GroupThreads);
        var slots = transform.CreateNewView(
            location,
            slotsGlobal,
            transform.CreateGroupDimensionValue(location)).AsNotNull();
        var warpSlots = transform.CreateArithmetic(
            location,
            transform.CreateSubGroupIndexValue(location),
            transform.CreatePrimitiveValue(location, warpSize),
            BinaryArithmeticKind.Mul).AsNotNull();
        var laneSlot = transform.CreateLoadElementAddress(
            location,
            slots,
            transform.CreateArithmetic(
                location, warpSlots, laneIdx, BinaryArithmeticKind.Add).AsNotNull())
            .AsNotNull();

        for (int shift = 0; shift < numBits; shift += BallotRadixDigitBits)
        {
            int digitValues = 1 << Math.Min(BallotRadixDigitBits, numBits - shift);
            var callBuilder = transform.CreateCall(location, extractTarget);
            callBuilder.Add(value);
            callBuilder.Add(transform.CreatePrimitiveValue(location, shift));
            callBuilder.Add(transform.CreatePrimitiveValue(location, digitValues - 1));
            Value digit = callBuilder.Seal();

            var target = CreateDigitTarget(
                transform,
                location,
                digit,
                digitValues,
                laneIdx);

            var targetSlot = transform.CreateLoadElementAddress(
                location,
                slots,
                transform.CreateArithmetic(
                    location, warpSlots, target, BinaryArithmeticKind.Add)
                    .AsNotNull()).AsNotNull();
            transform.CreateStore(
                location,
                targetSlot,
                value);
            transform.CreateBarrier(location, BarrierKind.WarpLevel);
            value = transform.CreateLoad(location, laneSlot).AsNotNull();
            transform.CreateBarrier(location, BarrierKind.WarpLevel);
        }
        return value;
    }

    /// <summary>
    /// Returns the position of the current lane in the order of the digits of a
    /// warp: the number of lanes whose digit is below the digit of the lane plus
    /// the number of lanes below the lane with the same digit.
    /// </summary>
    private static Value CreateDigitTarget(
        BasicBlockTransform transform,
        Location location,
        Value digit,
        int digitValues,
        Value laneIdx)
    {
        Value target = laneIdx;
        Value lanesOfLowerDigits = transform.CreatePrimitiveValue(location, 0);
        Value lowerLanesOfOtherDigits = transform.CreatePrimitiveValue(location, 0);
        for (int d = 0; d < digitValues; ++d)
        {
            var isDigit = transform.CreateCompare(
                location,
                digit,
                transform.CreatePrimitiveValue(location, d),
                CompareKind.Equal).AsNotNull();
            // The lanes below with the largest digit are the lanes below with no
            // other digit
            var lowerLanes = d < digitValues - 1
                ? transform.CreateBarrier(
                    location,
                    PredicateBarrierKind.WarpLevel,
                    isDigit,
                    PredicateBarrierPredicateKind.ExclusivePopCount).AsNotNull()
                : transform.CreateArithmetic(
                    location,
                    laneIdx,
                    lowerLanesOfOtherDigits,
                    BinaryArithmeticKind.Sub).AsNotNull();
            var digitTarget = transform.CreateArithmetic(
                location,
                lanesOfLowerDigits,
                lowerLanes,
                BinaryArithmeticKind.Add).AsNotNull();
            target = d == 0
                ? digitTarget
                : transform.CreatePredicate(location, isDigit, digitTarget, target)
                    .AsNotNull();
            if (d == digitValues - 1)
                break;

            lowerLanesOfOtherDigits = transform.CreateArithmetic(
                location,
                lowerLanesOfOtherDigits,
                lowerLanes,
                BinaryArithmeticKind.Add).AsNotNull();
            var lanes = transform.CreateBarrier(
                location,
                PredicateBarrierKind.WarpLevel,
                isDigit,
                PredicateBarrierPredicateKind.PopCount).AsNotNull();
            lanesOfLowerDigits = transform.CreateArithmetic(
                location,
                lanesOfLowerDigits,
                lanes,
                BinaryArithmeticKind.Add).AsNotNull();
        }
        return target;
    }
}

/// <summary>
/// Lowers the reductions without native support of every block, in order (see
/// <see cref="LowerWarpCollectives.LowerReduceSite"/>).
/// </summary>
/// <param name="args">The transformation args.</param>
/// <param name="lowering">The lowering of the collectives.</param>
sealed class LowerWarpReduceSites(
    TransformationArgs args,
    LowerWarpCollectives lowering) : Transformation(args)
{
    /// <inheritdoc/>
    protected override void OnTransform(MethodTransform transform)
    {
        base.OnTransform(transform);

        var sites = new List<WarpReduce>();
        foreach (var block in transform.OldMethod.Blocks)
        {
            foreach (var value in block.Values)
            {
                if (lowering.IsReduceSite(value))
                    sites.Add((WarpReduce)value);
            }
        }

        foreach (var site in sites)
            lowering.LowerReduceSite(transform, site);
    }
}

/// <summary>
/// Lowers the first reduction, scan or radix sort of every block that is lowered to
/// a loop as the warp size is unknown at compile time (see
/// <see cref="LowerWarpCollectives"/>).
/// </summary>
/// <param name="args">The transformation args.</param>
/// <param name="lowering">The lowering of the collectives.</param>
sealed class LowerWarpCollectiveLoops(
    TransformationArgs args,
    LowerWarpCollectives lowering) : Transformation(args)
{
    /// <inheritdoc/>
    protected override void OnTransform(MethodTransform transform)
    {
        base.OnTransform(transform);

        var sites = new List<BasicBlockValue>();
        foreach (var block in transform.OldMethod.Blocks)
        {
            foreach (var value in block.Values)
            {
                if (value is BasicBlockValue site && lowering.IsLoopSite(site))
                {
                    sites.Add(site);
                    break;
                }
            }
        }

        foreach (var site in sites)
            lowering.LowerLoopSite(transform, site);
    }
}

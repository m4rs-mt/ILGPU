// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupCollectivePartialWarpIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests that <see cref="LowerGroupCollectives"/> uses the values that a warp
/// combines from the per-warp slots of its shared memory only as values that
/// the first warp publishes. A last warp with fewer lanes than the group has
/// warps (for example 33 threads in warps of 32) sees only some of the slots,
/// so its own combined values are incomplete. The kernels use method groups,
/// which the frontend recognizes without inlining.
/// </summary>
public sealed class GroupCollectivePartialWarpIRTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This
    /// class is intentionally outside the <c>ILGPUC.Tests.Kernels</c>
    /// namespace so <see cref="KernelRegistry"/> does not enroll it in the
    /// backend test matrix.
    /// </summary>
    private static class PartialWarpKernels
    {
        public static void GroupAllReduceKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.AllReduce(data[index], int.MinValue, XMath.Max);
        }

        public static void GroupInclusiveScanKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.InclusiveScan(data[index], int.MaxValue, XMath.Min);
        }

        public static void GroupExclusiveScanKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.ExclusiveScan(data[index], int.MinValue, XMath.Max);
        }

        public static void GroupRadixSortKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Group.RadixSort<int, AscendingInt32>(data[index]);
        }
    }

    /// <summary>
    /// Returns true if the given address reaches a shared memory global through
    /// its operands.
    /// </summary>
    private static bool IsSharedAddress(Value address)
    {
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>();
        worklist.Push(address);
        while (worklist.TryPop(out var current))
        {
            if (!visited.Add(current))
                continue;
            if (current is Global { AddressSpace: MemoryAddressSpace.Shared })
                return true;
            foreach (var operand in current.Values)
                worklist.Push(operand);
        }
        return false;
    }

    /// <summary>
    /// Returns true if the given value is a load of shared memory.
    /// </summary>
    private static bool IsSharedLoad(Value value) =>
        value is Load load && IsSharedAddress(load.Source);

    /// <summary>
    /// Returns true if the given value is a load of shared memory, or computed
    /// from one by arithmetic and selects, as the parts of the packed digit
    /// counts of a radix sort are.
    /// </summary>
    private static bool IsFromSharedLoad(Value value) =>
        value switch
        {
            Load => IsSharedLoad(value),
            BinaryArithmeticValue binary =>
                IsFromSharedLoad(binary.Left) || IsFromSharedLoad(binary.Right),
            Predicate predicate =>
                IsFromSharedLoad(predicate.TrueValue) ||
                IsFromSharedLoad(predicate.FalseValue),
            _ => false,
        };

    /// <summary>
    /// Returns true if the given value combines the per-warp slots that a warp
    /// loaded from shared memory, so that it is complete only in the first warp.
    /// </summary>
    private static bool CombinesWarpSlots(Value value) =>
        value switch
        {
            WarpReduce { Kind: WarpReduceKind.AllReduce } reduce =>
                IsFromSharedLoad(reduce.Variable),
            WarpScan scan => IsFromSharedLoad(scan.Variable),
            _ => false,
        };

    [Theory]
    [InlineData(nameof(PartialWarpKernels.GroupAllReduceKernel))]
    [InlineData(nameof(PartialWarpKernels.GroupInclusiveScanKernel))]
    [InlineData(nameof(PartialWarpKernels.GroupExclusiveScanKernel))]
    [InlineData(nameof(PartialWarpKernels.GroupRadixSortKernel))]
    public void GroupCollective_PublishesValuesCombinedFromWarpSlots(
        string kernelName)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(PartialWarpKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        var properties = new CompilationProperties();

        // Groups of several warps of 32 threads
        var specification = new ArchitectureSpecification(
            CPUAcceleratorCapabilities.Default,
            WarpSize: 32,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            MaxNumThreadsPerGroup: 1024);
        var lowered = AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(kernel, properties);
            var transformer = Transformer.Create(
                args => new LowerGroupCollectives(args, specification));
            return transformer.Apply(properties, helper.TypeManager, module);
        });

        // All values of the kernel, including the pure values that its block
        // values use
        var values = new HashSet<Value>();
        var worklist = new Stack<Value>();
        foreach (var method in lowered.Methods)
        {
            if (!method.HasImplementation || method.Source?.Name != kernelName)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                    worklist.Push(value);
            }
        }
        while (worklist.TryPop(out var current))
        {
            if (!values.Add(current))
                continue;
            foreach (var operand in current.Values)
                worklist.Push(operand);
        }

        // The combined values and the arithmetic on them, such as the offsets
        // that the first warp of a radix sort computes from its prefixes and
        // totals
        var combined = new Dictionary<Value, bool>();
        bool IsCombined(Value value)
        {
            if (combined.TryGetValue(value, out bool isCombined))
                return isCombined;
            isCombined = CombinesWarpSlots(value);
            if (value is BinaryArithmeticValue or Predicate)
            {
                foreach (var operand in value.Values)
                    isCombined |= IsCombined(operand);
            }
            combined.Add(value, isCombined);
            return isCombined;
        }

        int combines = 0;
        foreach (var value in values)
        {
            if (CombinesWarpSlots(value))
                ++combines;
            if (IsCombined(value))
                continue;
            foreach (var operand in value.Values)
            {
                if (!IsCombined(operand))
                    continue;

                // Only a store of the combined value to shared memory, from
                // which the threads of every warp read the value of the first
                // warp, may use it
                Assert.True(
                    value is Store store &&
                    store.Value == operand &&
                    store.Target != operand &&
                    IsSharedAddress(store.Target),
                    $"{value} uses the combined per-warp slots {operand}");
            }
        }
        Assert.True(combines > 0, "expected a combine of the per-warp slots");
    }
}

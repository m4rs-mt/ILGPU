// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GenericAtomicValueIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using ILGPUC.Util;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests for the operation with which the compare-and-swap loops of atomics
/// compute the value they store from the current value of the target and the
/// operand. The hardware atomics wrap around when a signed integer addition
/// overflows, so the lowered addition has to wrap as well instead of leaving
/// the overflow undefined in the C-family languages.
/// </summary>
public sealed class GenericAtomicValueIRTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This
    /// class is intentionally outside the <c>ILGPUC.Tests.Kernels</c>
    /// namespace so <see cref="KernelRegistry"/> does not enroll it in the
    /// backend test matrix.
    /// </summary>
    private static class AtomicKernels
    {
        public static void AddIntKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Atomic.Add(ref data[0], index.X);

        public static void AddLongKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data) =>
            Atomic.Add(ref data[0], (long)index.X);

        public static void AddUIntKernel(
            Index1D index,
            ArrayView1D<uint, Stride1D.Dense> data) =>
            Atomic.Add(ref data[0], (uint)index.X);

        public static void AddFloatKernel(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data) =>
            Atomic.Add(ref data[0], index.X);

        public static void MaxIntKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data) =>
            Atomic.Max(ref data[0], index.X);
    }

    /// <summary>
    /// Computes the value that the compare-and-swap loop of each generic atomic
    /// stores, as <see cref="LowerAtomicSites"/> computes it in the loop, and
    /// records the operation. The atomics themselves stay.
    /// </summary>
    private sealed class ComputeAtomicValues(
        TransformationArgs args,
        List<BinaryArithmeticValue> operations) : Transformation(args)
    {
        protected override void OnMap(ModuleTransform transform)
        {
            base.OnMap(transform);

            DeferBlockValueMapping = true;
            MapBasicBlockValue<GenericAtomic>((transform, atomic) =>
            {
                var target = transform.Rewrite(atomic.Target).AsNotNull();
                var value = transform.Rewrite(atomic.Value).AsNotNull();
                var current = transform.CreateLoad(atomic.Location, target)
                    .AsNotNull();
                var result = LowerAtomicSites.ComputeGenericAtomicValue(
                    transform,
                    atomic.Location,
                    atomic,
                    current,
                    value);
                operations.Add(Assert.IsType<BinaryArithmeticValue>(result));
                return atomic;
            });
        }
    }

    /// <summary>
    /// Returns the operation that the compare-and-swap loop of the atomic of the
    /// given kernel computes.
    /// </summary>
    private static BinaryArithmeticValue ComputeLoopOperation(string kernelName)
    {
        using var helper = new CompilationHelper();
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(
            typeof(AtomicKernels).GetMethod(
                kernelName,
                BindingFlags.Public | BindingFlags.Static)!,
            properties);

        var operations = new List<BinaryArithmeticValue>();
        Transformer.Create(args => new ComputeAtomicValues(args, operations))
            .Apply(properties, helper.TypeManager, module);
        return Assert.Single(operations);
    }

    [Theory]
    [InlineData(nameof(AtomicKernels.AddIntKernel))]
    [InlineData(nameof(AtomicKernels.AddLongKernel))]
    public void SignedAdd_Wraps(string kernelName)
    {
        var operation = ComputeLoopOperation(kernelName);

        Assert.Equal(BinaryArithmeticKind.Add, operation.Kind);
        Assert.True(operation.IsWrapping);
        Assert.False(operation.IsUnsigned);
    }

    [Theory]
    [InlineData(nameof(AtomicKernels.AddUIntKernel), nameof(BinaryArithmeticKind.Add))]
    [InlineData(nameof(AtomicKernels.AddFloatKernel), nameof(BinaryArithmeticKind.Add))]
    [InlineData(nameof(AtomicKernels.MaxIntKernel), nameof(BinaryArithmeticKind.Max))]
    public void OtherOperations_DoNotWrap(string kernelName, string kind)
    {
        var operation = ComputeLoopOperation(kernelName);

        // Unsigned additions wrap anyway, float additions do not overflow and
        // the minimum and maximum have no overflow
        Assert.Equal(kind, operation.Kind.ToString());
        Assert.False(operation.IsWrapping);
    }
}

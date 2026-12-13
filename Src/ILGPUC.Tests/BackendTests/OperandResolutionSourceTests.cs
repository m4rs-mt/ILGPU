// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OperandResolutionSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Kernels for <see cref="OperandResolutionSourceTests"/>. Declared outside the
/// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/> does
/// not add them to the shared backend corpus.
/// </summary>
static class OperandResolutionKernels
{
    /// <summary>
    /// A custom atomic whose value is computed from another view: the lowered CAS
    /// loop embeds the target and the value of the atomic and calls the operation.
    /// </summary>
    public static void CustomAtomicKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data,
        ArrayView1D<float, Stride1D.Dense> other)
    {
        Atomic.MakeAtomic(
            ref data[index & 3],
            other[index] * 2.0f,
            (current, value) => current + value,
            (ref float target, float compare, float value) =>
                Atomic.CompareExchange(ref target, compare, value));
    }

    /// <summary>
    /// A group exclusive scan with an identity that is loaded at runtime, so that
    /// the identity is a value of the kernel and not a constant.
    /// </summary>
    public static void GroupScanIdentityKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> other) =>
        data[index] = Group.ExclusiveScan(
            data[index],
            other[0] * 2,
            (a, b) => a + b);

    /// <summary>
    /// A group reduction with an identity that is loaded at runtime.
    /// </summary>
    public static void GroupReduceIdentityKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> other) =>
        data[index] = Group.AllReduce(
            data[index],
            other[0] * 2,
            (a, b) => a + b);

    /// <summary>
    /// A group scan with a constant identity.
    /// </summary>
    public static void GroupScanConstantIdentityKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> other) =>
        data[index] = Group.ExclusiveScan(data[index], 0, (a, b) => a + b);

    /// <summary>
    /// A group reduction with a constant identity.
    /// </summary>
    public static void GroupReduceConstantIdentityKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> other) =>
        data[index] = Group.AllReduce(data[index], 0, (a, b) => a + b);

    /// <summary>
    /// A warp exclusive scan with an identity that is loaded at runtime.
    /// </summary>
    public static void WarpScanIdentityKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> other) =>
        data[index] = Warp.ExclusiveScan(
            data[index],
            other[0] * 2,
            (a, b) => a + b);

    /// <summary>
    /// A sub-view of a sub-view with a runtime offset and constant lengths: the
    /// views are created, sliced and queried for their lengths in the lowered form.
    /// </summary>
    public static void SubViewKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output,
        int offset)
    {
        var view = data.SubView(offset + index, 4);
        var inner = view.SubView(1, 2);
        output[index] = inner[0] + (int)inner.Length + (int)view.Length;
    }
}

/// <summary>
/// Source tests of the converters that build new values from operands of the
/// previous IR generation (lowered atomics, thread intrinsics and views). The
/// operands that such a converter embeds must be resolved into the new generation:
/// the generated source must still compute the target, the value and the identity
/// of the original operation.
/// </summary>
/// <remarks>
/// These tests are guards: they check that the target, value, identity and view
/// operands reach the generated code on every backend. They cannot fail without the
/// explicit resolution in the converters, because the transformation framework
/// resolves operands of the previous generation of every value it revisits and the
/// Debug build verifies the generation of every operand after each pass: reverting
/// the resolution leaves the generated source of these kernels unchanged. A test
/// that fails without it is therefore not possible at this layer.
/// </remarks>
public sealed class OperandResolutionSourceTests
{
    private static readonly BackendType[] Backends =
    [
        BackendType.CPU,
        BackendType.Cuda,
        BackendType.ROCm,
        BackendType.OpenCL,
        BackendType.Metal,
    ];

    private static readonly OptimizationLevel[] Levels =
    [
        OptimizationLevel.O0,
        OptimizationLevel.O2,
    ];

    /// <summary>
    /// All backends and optimization levels.
    /// </summary>
    public static TheoryData<BackendType, OptimizationLevel> Configurations()
    {
        var data = new TheoryData<BackendType, OptimizationLevel>();
        foreach (var backend in Backends)
        {
            foreach (var level in Levels)
                data.Add(backend, level);
        }
        return data;
    }

    /// <summary>
    /// All backends and optimization levels that support the custom atomic on the
    /// generic pointer of a view: OpenCL does not without optimizations.
    /// </summary>
    public static TheoryData<BackendType, OptimizationLevel> AtomicConfigurations()
    {
        var data = new TheoryData<BackendType, OptimizationLevel>();
        foreach (var backend in Backends)
        {
            foreach (var level in Levels)
            {
                if (backend != BackendType.OpenCL || level != OptimizationLevel.O0)
                    data.Add(backend, level);
            }
        }
        return data;
    }

    private static string Generate(
        string kernel,
        BackendType backend,
        OptimizationLevel level)
    {
        using var helper = new CompilationHelper(backend);
        var method = typeof(OperandResolutionKernels).GetMethod(
            kernel,
            BindingFlags.Public | BindingFlags.Static)
            ?? throw new ArgumentException($"Kernel '{kernel}' not found.");
        return helper.GenerateBackendCode(
            method,
            backend,
            new CompilationProperties(OptimizationLevel: level)).SourceCode;
    }

    /// <summary>
    /// The CAS loop of a custom atomic computes the value operand of the atomic.
    /// </summary>
    [Theory]
    [MemberData(nameof(AtomicConfigurations))]
    public void CustomAtomic_LoopUsesValueOperand(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(
            nameof(OperandResolutionKernels.CustomAtomicKernel),
            backend,
            level);
        if (backend == BackendType.CPU)
        {
            // The value operand other[index] * 2.0f is computed in the kernel and
            // the CAS loop of the lowered atomic compares and exchanges the result.
            Assert.Matches(@"Broadcast<float>\(pool\.pool_float_\d+, 2f\)", source);
            Assert.Contains("Multiply<float>", source);
            Assert.Contains("CPUAtomicIntrinsics.CompareExchange", source);
        }
        else
        {
            Assert.Contains("* 2.0f", source);
        }
    }

    /// <summary>
    /// A runtime identity of a group scan and reduction is computed in the kernel.
    /// </summary>
    [Theory]
    [MemberData(nameof(Configurations))]
    public void GroupCollective_UsesIdentityOperand(
        BackendType backend,
        OptimizationLevel level)
    {
        foreach (var kernel in new[]
        {
            nameof(OperandResolutionKernels.GroupScanIdentityKernel),
            nameof(OperandResolutionKernels.GroupReduceIdentityKernel),
        })
        {
            // The identity other[0] * 2 is computed in the kernel, which a kernel
            // with a constant identity does not contain
            var source = Generate(kernel, backend, level);
            Assert.Matches(@"\* 2\b|<< 1", source);
            var constant = Generate(
                kernel.Replace("Identity", "ConstantIdentity"),
                backend,
                level);
            Assert.DoesNotMatch(@"\* 2\b|<< 1", constant);
        }
    }

    /// <summary>
    /// A runtime identity of a warp scan is computed in the kernel on the backends
    /// that emulate the scan with the identity. OpenCL and Metal lower a scan with
    /// the add operation to their native sub-group builtin, which scans from the
    /// neutral element, and combine the identity with the result of the builtin.
    /// </summary>
    [Theory]
    [MemberData(nameof(Configurations))]
    public void WarpScan_UsesIdentityOperand(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(
            nameof(OperandResolutionKernels.WarpScanIdentityKernel),
            backend,
            level);
        switch (backend)
        {
            case BackendType.OpenCL:
                // other[0] * 2 is added to the native scan of the neutral element.
                Assert.Matches(
                    @"(\w+) = sub_group_scan_exclusive_add\(\w+\);\s+" +
                    @"[^\n]*\(\w+ << 1\) \+ \1;",
                    source);
                break;
            case BackendType.Metal:
                Assert.Matches(
                    @"(\w+) = simd_prefix_exclusive_sum\(\w+\);\s+" +
                    @"[^\n]*\(\w+ << 1\) \+ \1;",
                    source);
                break;
            default:
                // other[0] * 2: the identity is selected for the first lane.
                Assert.Matches(@"<< 1\b", source);
                break;
        }
    }

    /// <summary>
    /// Sub-views with a runtime offset keep their offsets and constant lengths.
    /// </summary>
    [Theory]
    [MemberData(nameof(Configurations))]
    public void SubViews_KeepOffsetsAndLengths(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(
            nameof(OperandResolutionKernels.SubViewKernel),
            backend,
            level);

        // The CPU source keeps the views and slices them with the original
        // runtime offset and constant lengths instead of folding the lengths.
        if (backend == BackendType.CPU)
        {
            Assert.Matches(
                @"\.SubView\(pool\.pool_int_\d+\[_si\], \(4\)\)",
                source);
            Assert.Contains(".SubView((1), (2))", source);
            return;
        }

        // inner[0] + inner.Length + view.Length folds to the loaded value + 2 + 4
        Assert.Contains("+ 6", source);
    }
}

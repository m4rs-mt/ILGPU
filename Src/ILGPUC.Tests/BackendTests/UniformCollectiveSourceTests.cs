// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UniformCollectiveSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPUC.Backends;
using ILGPUC.Backends.Cuda;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System;
using System.Numerics;
using System.Reflection;
using Regex = System.Text.RegularExpressions.Regex;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that warp and group reductions of a constant, which the target does not
/// compute natively, are lowered to a shuffle sequence that combines only the lanes
/// that run, instead of being folded to the result of a full warp, which is wrong in
/// a warp with fewer active lanes. The reductions that a target computes natively
/// (such as the sums of OpenCL and the 32-bit sums of CUDA sm_80 and ROCm) are not
/// lowered, so no row of them is listed here: their source is the same with and
/// without the lowering.
/// </summary>
public sealed class UniformCollectiveSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// Reductions of constants with the operations that are not idempotent.
    /// </summary>
    private static class UniformKernels
    {
        public static void WarpAllReduceAddInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(1, (a, b) => a + b);

        public static void WarpReduceAddLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.Reduce(1L, (a, b) => a + b);

        public static void WarpAllReduceMulInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(-1, (a, b) => a * b);

        public static void WarpAllReduceAddFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(1.0f, (a, b) => a + b);

        public static void GroupAllReduceAddInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(1, 0, (a, b) => a + b);

        public static void GroupAllReduceAddLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(1L, 0L, (a, b) => a + b);
    }

    /// <summary>
    /// Creates the backend of the target, by name.
    /// </summary>
    private static Backend CreateTarget(string target) =>
        target switch
        {
            "Cuda sm_75" =>
                new CudaBackend(CudaArchitecture.SM_75, CudaInstructionSet.ISA_75),
            "Cuda sm_80" =>
                new CudaBackend(CudaArchitecture.SM_80, CudaInstructionSet.ISA_80),
            "ROCm" => CompilationHelper.CreateBackend(BackendType.ROCm),
            "OpenCL" => CompilationHelper.CreateBackend(BackendType.OpenCL),
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };

    /// <summary>
    /// The rows that the targets lower to shuffles, with the number of lowered
    /// warp reductions of the kernel: a warp reduction is one, and a group
    /// reduction is two, as it reduces the warps, then the results of the warps.
    /// </summary>
    public static TheoryData<string, string, int> Cases
    {
        get
        {
            var data = new TheoryData<string, string, int>();
            foreach (var kernel in new[]
            {
                nameof(UniformKernels.WarpAllReduceAddInt),
                nameof(UniformKernels.WarpReduceAddLong),
                nameof(UniformKernels.WarpAllReduceMulInt),
                nameof(UniformKernels.WarpAllReduceAddFloat),
                nameof(UniformKernels.GroupAllReduceAddInt),
                nameof(UniformKernels.GroupAllReduceAddLong),
            })
            {
                data.Add("Cuda sm_75", kernel, kernel.StartsWith("Group") ? 2 : 1);
            }

            // sm_80 reduces 32-bit integer sums natively
            data.Add("Cuda sm_80", nameof(UniformKernels.WarpReduceAddLong), 1);
            data.Add("Cuda sm_80", nameof(UniformKernels.WarpAllReduceMulInt), 1);
            data.Add("Cuda sm_80", nameof(UniformKernels.WarpAllReduceAddFloat), 1);
            data.Add("Cuda sm_80", nameof(UniformKernels.GroupAllReduceAddLong), 2);

            // ROCm reduces integer sums natively
            data.Add("ROCm", nameof(UniformKernels.WarpAllReduceMulInt), 1);
            data.Add("ROCm", nameof(UniformKernels.WarpAllReduceAddFloat), 1);

            // OpenCL reduces sums natively
            data.Add("OpenCL", nameof(UniformKernels.WarpAllReduceMulInt), 1);
            return data;
        }
    }

    /// <summary>
    /// The lowered reduction of a constant combines in every step of the warp size
    /// / 2, ..., 2, 1 only the lanes that run, so the source has one guard per step
    /// and reduction, and neither the result nor a value is stored as the constant
    /// that a full warp of the target would give. (The branch that a full warp
    /// takes may fold the sum to that constant in a temporary.)
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void UniformReduction_IsNotFoldedToFullWarp(
        string target,
        string kernel,
        int reductions)
    {
        var backend = CreateTarget(target);
        var warpSize = backend.CurrentWarpSize!.Value;
        var method = typeof(UniformKernels).GetMethod(
            kernel,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend.BackendType);
        var properties = new CompilationProperties();
        var module = helper.CompileToModule(method, properties, backend.BackendType);
        var optimized = properties.OptimizationLevel.CreateTransformer()
            .Apply(properties, helper.TypeManager, module);
        var source = backend.GenerateCode(properties, helper.TypeManager, optimized)
            .SourceCode;
        var body = source[source.IndexOf(kernel, StringComparison.Ordinal)..];
        output.WriteLine(body);

        // One guard per step: "lane + offset < running lanes ? combined : value"
        int steps = BitOperations.Log2((uint)warpSize);
        var guards = Regex.Matches(body, @"tmp_\d+ \+ (?:tmp_\d+|\d+) < tmp_\d+ \?");
        Assert.Equal(steps * reductions, guards.Count);

        // Neither the sum of a full warp nor a folded result is stored
        Assert.DoesNotMatch($@"\) = {warpSize}(L|\.0f|f)?;", body);
        Assert.DoesNotMatch(@"\*\(\w+ \+ param_0_index\) = -?[\d.]+(L|f)?;", body);
    }
}

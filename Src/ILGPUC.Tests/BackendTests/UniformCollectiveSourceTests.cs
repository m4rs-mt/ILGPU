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
using System.Linq;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that warp and group reductions of a constant are computed by the
/// target over the lanes that run, instead of being folded to the result of a
/// full warp, which is wrong in a warp with fewer active lanes.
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
    /// The targets, by name, and the markers of a warp operation in their source
    /// (or of a work-group function, which OpenCL may use for a group reduction).
    /// </summary>
    private static (Backend Backend, string[] Markers) GetTarget(string target) =>
        target switch
        {
            "Cuda sm_75" => (
                new CudaBackend(CudaArchitecture.SM_75, CudaInstructionSet.ISA_75),
                ["__shfl_", "__reduce_", "__ballot_sync("]),
            "Cuda sm_80" => (
                new CudaBackend(CudaArchitecture.SM_80, CudaInstructionSet.ISA_80),
                ["__shfl_", "__reduce_", "__ballot_sync("]),
            "ROCm" => (
                CompilationHelper.CreateBackend(BackendType.ROCm),
                ["__shfl", "__ockl_wf", "__ballot("]),
            "OpenCL" => (
                CompilationHelper.CreateBackend(BackendType.OpenCL),
                ["sub_group_", "work_group_"]),
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };

    public static TheoryData<string, string> Cases
    {
        get
        {
            var data = new TheoryData<string, string>();
            string[] targets = ["Cuda sm_75", "Cuda sm_80", "ROCm", "OpenCL"];
            string[] kernels =
            [
                nameof(UniformKernels.WarpAllReduceAddInt),
                nameof(UniformKernels.WarpReduceAddLong),
                nameof(UniformKernels.WarpAllReduceMulInt),
                nameof(UniformKernels.WarpAllReduceAddFloat),
                nameof(UniformKernels.GroupAllReduceAddInt),
                nameof(UniformKernels.GroupAllReduceAddLong),
            ];
            foreach (var target in targets)
            {
                foreach (var kernel in kernels)
                    data.Add(target, kernel);
            }
            return data;
        }
    }

    /// <summary>
    /// The source of a reduction of a constant contains a warp operation, and
    /// neither the result nor the slot of a warp is the sum of a full warp of
    /// 32 lanes, which all targets here have.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void UniformReduction_IsNotFoldedToFullWarp(string target, string kernel)
    {
        var (backend, markers) = GetTarget(target);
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
        foreach (var line in body.Split('\n').Where(line =>
            line.Contains(" = ") &&
            (line.Contains("data") || markers.Any(line.Contains))))
        {
            output.WriteLine(line.TrimEnd());
        }
        Assert.Contains(markers, body.Contains);
        Assert.DoesNotMatch(@"\) = 32(L|\.0f)?;", body);
    }
}

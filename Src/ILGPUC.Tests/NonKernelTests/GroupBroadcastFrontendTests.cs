// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupBroadcastFrontendTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Tests.Framework;
using System.Collections.Generic;
using System.Reflection;
using Xunit;
using IRModule = ILGPUC.IR.ModuleValues.Module;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that the frontend reads a group broadcast of a <see cref="FirstThreadValue{T}"/>
/// from the first thread of the group, and of a <see cref="LastThreadValue{T}"/> from
/// the last thread, on every backend.
/// </summary>
public sealed class GroupBroadcastFrontendTests
{
    #region Kernels

    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry
    private static class Kernels
    {
        public static void FirstThreadKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Group.Index] = Group.Broadcast(new FirstThreadValue<int>(Group.Index));

        public static void LastThreadKernel(ArrayView1D<int, Stride1D.Dense> data) =>
            data[Group.Index] = Group.Broadcast(new LastThreadValue<int>(Group.Index));

        public static void FirstThreadLongKernel(
            ArrayView1D<long, Stride1D.Dense> data) =>
            data[Group.Index] = Group.Broadcast(
                new FirstThreadValue<long>(Group.Index));

        public static void LastThreadLongKernel(
            ArrayView1D<long, Stride1D.Dense> data) =>
            data[Group.Index] = Group.Broadcast(new LastThreadValue<long>(Group.Index));
    }

    /// <summary>
    /// Returns the origin of the only group broadcast of the given kernel right after
    /// the frontend.
    /// </summary>
    private static Value GetBroadcastOrigin(string kernelName, BackendType backend)
    {
        var kernel = typeof(Kernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        IRModule module = helper.CompileToModule(kernel, backendType: backend);

        var broadcasts = new List<Broadcast>();
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            foreach (var block in method.Blocks)
            {
                foreach (var (value, _) in block.BasicBlockValues)
                {
                    if (value is Broadcast { Kind: BroadcastKind.GroupLevel } broadcast)
                        broadcasts.Add(broadcast);
                }
            }
        }
        return Assert.Single(broadcasts).Origin;
    }

    #endregion

    [Theory]
    [InlineData(nameof(Kernels.FirstThreadKernel), BackendType.CPU)]
    [InlineData(nameof(Kernels.FirstThreadKernel), BackendType.Cuda)]
    [InlineData(nameof(Kernels.FirstThreadKernel), BackendType.Metal)]
    [InlineData(nameof(Kernels.FirstThreadKernel), BackendType.OpenCL)]
    [InlineData(nameof(Kernels.FirstThreadKernel), BackendType.ROCm)]
    [InlineData(nameof(Kernels.FirstThreadLongKernel), BackendType.CPU)]
    [InlineData(nameof(Kernels.FirstThreadLongKernel), BackendType.Cuda)]
    public void FirstThreadValue_BroadcastsFromThreadZero(
        string kernelName,
        BackendType backend)
    {
        var origin = GetBroadcastOrigin(kernelName, backend);

        var constant = Assert.IsType<PrimitiveValue>(origin);
        Assert.Equal(0, constant.RawValue);
    }

    [Theory]
    [InlineData(nameof(Kernels.LastThreadKernel), BackendType.CPU)]
    [InlineData(nameof(Kernels.LastThreadKernel), BackendType.Cuda)]
    [InlineData(nameof(Kernels.LastThreadKernel), BackendType.Metal)]
    [InlineData(nameof(Kernels.LastThreadKernel), BackendType.OpenCL)]
    [InlineData(nameof(Kernels.LastThreadKernel), BackendType.ROCm)]
    [InlineData(nameof(Kernels.LastThreadLongKernel), BackendType.CPU)]
    [InlineData(nameof(Kernels.LastThreadLongKernel), BackendType.Cuda)]
    public void LastThreadValue_BroadcastsFromLastThread(
        string kernelName,
        BackendType backend)
    {
        var origin = GetBroadcastOrigin(kernelName, backend);

        var difference = Assert.IsType<BinaryArithmeticValue>(origin);
        Assert.Equal(BinaryArithmeticKind.Sub, difference.Kind);
        Assert.IsType<GroupDimensionValue>(difference.Left);
        Assert.Equal(1, Assert.IsType<PrimitiveValue>(difference.Right).RawValue);
    }
}

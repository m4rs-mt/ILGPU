// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupBroadcastSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Tests.Framework;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the generated source of group broadcasts of a
/// <see cref="FirstThreadValue{T}"/> and a <see cref="LastThreadValue{T}"/> on every
/// source backend: the source thread is the index 0 for the first thread and the
/// group dimension minus one for the last thread.
/// </summary>
public sealed class GroupBroadcastSourceTests
{
    internal static void FirstThreadSourceKernel(
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[Group.Index] = Group.Broadcast(new FirstThreadValue<int>(Group.Index));

    internal static void LastThreadSourceKernel(
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[Group.Index] = Group.Broadcast(new LastThreadValue<int>(Group.Index));

    private static string Generate(string kernel, BackendType backend)
    {
        var method = typeof(GroupBroadcastSourceTests).GetMethod(
            kernel,
            BindingFlags.NonPublic | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        return AssertionRecorder.Run(
            () => helper.GenerateBackendCode(
                method,
                backend,
                new CompilationProperties())).SourceCode;
    }

    /// <summary>
    /// Matches the broadcast of the value of the first thread: the thread index
    /// is exchanged from the source thread 0 (through shared memory).
    /// </summary>
    private static string FirstThreadPattern(BackendType backend) => backend switch
    {
        BackendType.Cuda =>
            @"\(int\)threadIdx\.x == 0 \?",
        BackendType.ROCm => @"\(int\)hipThreadIdx_x == 0 \?",
        BackendType.OpenCL =>
            @"work_group_broadcast\(\(int\)get_local_id\(0\), 0\)",
        _ => @"\(int\)thread_position_in_threadgroup\.x == 0 \?",
    };

    /// <summary>
    /// Matches the source thread of the broadcast of the value of the last thread:
    /// the dimension of the group minus one.
    /// </summary>
    private static string LastThreadPattern(BackendType backend) => backend switch
    {
        BackendType.Cuda =>
            @"\(int\)threadIdx\.x == \(int\)blockDim\.x - 1 \?",
        BackendType.ROCm =>
            @"\(int\)hipThreadIdx_x == \(int\)hipBlockDim_x - 1 \?",
        BackendType.OpenCL =>
            @"work_group_broadcast\(\(int\)get_local_id\(0\), " +
            @"\(int\)get_enqueued_local_size\(0\) - 1\)",
        _ => @"== \(int\)dispatch_threads_per_threadgroup\.x - 1 \?",
    };

    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void FirstThreadValue_ReadsSourceThreadZero(BackendType backend)
    {
        var source = Generate(nameof(FirstThreadSourceKernel), backend);
        Assert.Matches(FirstThreadPattern(backend), source);
        Assert.DoesNotMatch(LastThreadPattern(backend), source);
    }

    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void LastThreadValue_ReadsSourceThreadOfGroupDimensionMinusOne(
        BackendType backend)
    {
        var source = Generate(nameof(LastThreadSourceKernel), backend);
        Assert.Matches(LastThreadPattern(backend), source);
        Assert.DoesNotMatch(FirstThreadPattern(backend), source);
    }
}

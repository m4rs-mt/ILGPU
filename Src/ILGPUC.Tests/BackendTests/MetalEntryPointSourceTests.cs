// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalEntryPointSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the thread built-ins that Metal entry points read. Implicitly grouped
/// launches use <c>dispatchThreads</c>, so the last threadgroup along X can be
/// smaller than the threadgroup size given at dispatch, and
/// <c>[[threads_per_threadgroup]]</c> is that smaller size. <c>Group.Dimension</c>
/// must therefore read <c>[[dispatch_threads_per_threadgroup]]</c>.
/// </summary>
public sealed class MetalEntryPointSourceTests
{
    private const string ActualGroupSize = "threads_per_threadgroup";
    private const string DispatchedGroupSize = "dispatch_threads_per_threadgroup";

    /// <summary>
    /// <c>Group.Dimension</c> is the threadgroup size given at dispatch.
    /// </summary>
    [Fact]
    public void GroupDimension_ReadsDispatchedSize()
    {
        var source = GenerateSource(
            typeof(GroupKernels).GetMethod(nameof(GroupKernels.GroupDimensionKernel))!);

        // Thread built-ins are unsigned and cast to int where they are read.
        Assert.Matches($@"= (\(int\))?{DispatchedGroupSize}\.x;", source);
        Assert.False(ContainsIdentifier(source, ActualGroupSize));
    }

    /// <summary>
    /// A helper that is not inlined receives the threadgroup size given at
    /// dispatch as <c>Group.Dimension</c>.
    /// </summary>
    [Fact]
    public void HelperGroupDimension_ReadsDispatchedSize()
    {
        var source = GenerateSource(
            typeof(ThreadBuiltinKernels).GetMethod(
                nameof(ThreadBuiltinKernels.AllBuiltinsKernel))!);

        // The [NoInline] helper receives Group.Index, Grid.Index, Group.Dimension
        // and Grid.Dimension as its first arguments: the group values cast to
        // int, and the 64-bit grid values of the whole chunked launch.
        Assert.Matches(
            @"method_ComputeGlobalIndex_\d+\(\(int\)thread_position_in_threadgroup\.x, " +
            @"\(_ilgpuc_groupOffset \+ \(long\)threadgroup_position_in_grid\.x\), " +
            @"\(int\)dispatch_threads_per_threadgroup\.x, " +
            @"_ilgpuc_gridDim[,)]",
            source);
        Assert.False(ContainsIdentifier(source, ActualGroupSize));
    }

    /// <summary>
    /// The position and size built-ins are declared as <c>uint3</c>: MSL requires
    /// <c>dispatch_threads_per_threadgroup</c> to have the type of
    /// <c>thread_position_in_threadgroup</c>.
    /// </summary>
    [Fact]
    public void BuiltIns_DeclareMatchingUint3()
    {
        var source = GenerateSource(
            typeof(GroupKernels).GetMethod(nameof(GroupKernels.GroupDimensionKernel))!);

        foreach (var builtIn in new[]
        {
            "thread_position_in_grid",
            "thread_position_in_threadgroup",
            "threadgroup_position_in_grid",
            DispatchedGroupSize,
            "threadgroups_per_grid",
        })
        {
            Assert.Contains(
                $"uint3 {builtIn} [[{builtIn}]]",
                source,
                StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Returns the minimum of the value over the group, twice from one call site.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int GroupMinLoop(int value)
    {
        for (int i = 0; i < 2; ++i)
            value = ILGPU.Group.AllReduce(value + i, int.MaxValue, XMath.Min);
        return value;
    }

    /// <summary>
    /// Stores the group minimum that a helper computes.
    /// </summary>
    internal static void HelperGroupCollectiveKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = GroupMinLoop(data[index]);
    }

    /// <summary>
    /// A group collective in a helper that is not inlined keeps the init of its
    /// slots, as only some threads of a group may call the helper, so it reads
    /// no actual size of the threadgroup, and the kernel declares none.
    /// </summary>
    [Fact]
    public void HelperGroupCollective_KeepsInitAndReadsNoActualSize()
    {
        var source = GenerateSource(typeof(MetalEntryPointSourceTests).GetMethod(
            nameof(HelperGroupCollectiveKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!);

        Assert.DoesNotContain(
            $"[[{ActualGroupSize}]]",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotMatch($@"(?<!\w){ActualGroupSize}\.x", source);
    }

    /// <summary>
    /// Generates the Metal source of the given kernel.
    /// </summary>
    private static string GenerateSource(MethodInfo kernel)
    {
        using var helper = new CompilationHelper(BackendType.Metal);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, BackendType.Metal)).SourceCode;
        Assert.False(string.IsNullOrWhiteSpace(source));
        return source;
    }

    /// <summary>
    /// Returns true if <paramref name="identifier"/> occurs in
    /// <paramref name="source"/> as a whole identifier, so that
    /// <c>threads_per_threadgroup</c> does not match inside
    /// <c>dispatch_threads_per_threadgroup</c>.
    /// </summary>
    private static bool ContainsIdentifier(string source, string identifier) =>
        Regex.IsMatch(source, $@"(?<!\w){Regex.Escape(identifier)}(?!\w)");
}

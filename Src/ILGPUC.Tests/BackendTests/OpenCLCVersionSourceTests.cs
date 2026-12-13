// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OpenCLCVersionSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Kernels of the OpenCL C version tests, which are not part of the kernel registry.
/// </summary>
static class OpenCLCVersionProbes
{
    public static void TrailingZeroCountKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs)
    {
        ints[index] = XMath.TrailingZeroCount(ints[index]);
        longs[index] = XMath.TrailingZeroCount(longs[index]);
    }

    public static void GroupBroadcastKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Group.Broadcast(data[index], Group.Dimension - 1);
    }

    // Explicitly grouped kernels reach the native work-group functions
    public static void ExplicitGroupBroadcastKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int i = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        data[i] = Group.Broadcast(data[i], Group.Dimension - 1);
    }

    public static void ExplicitPredicateBarrierKernel(
        KernelIndex index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int i = (int)index.GridIndex * Group.Dimension + index.GroupIndex;
        bool predicate = data[i] != 0;
        int groupPopCount = Group.BarrierPopCount(predicate);
        bool groupAnd = Group.BarrierAnd(predicate);
        bool groupOr = Group.BarrierOr(predicate);
        Group.MemoryFence();
        data[i] = groupPopCount + (groupAnd ? 1 : 0) + (groupOr ? 2 : 0);
    }
}

/// <summary>
/// Checks that OpenCL kernels require the OpenCL C version they are compiled for and
/// that code generated for OpenCL C below 2.0 uses no OpenCL C 2.0 built-in function.
/// </summary>
public sealed class OpenCLCVersionSourceTests
{
    /// <summary>
    /// The OpenCL C versions of the tests: OpenCL C 1.2 and the OpenCL C 2.0 of the
    /// test backend.
    /// </summary>
    public static TheoryData<int, int> Versions => new() { { 1, 2 }, { 2, 0 } };

    private static Backend CreateBackend(int major, int minor) =>
        major >= 2
            ? CompilationHelper.CreateBackend(BackendType.OpenCL)
            : new OpenCLBackend(major, minor);

    private static string GenerateSource(MethodInfo kernel, int major, int minor)
    {
        using var helper = new CompilationHelper(BackendType.OpenCL);
        return helper.GenerateBackendCode(
            kernel,
            BackendType.OpenCL,
            backendInstance: CreateBackend(major, minor)).SourceCode;
    }

    /// <summary>
    /// The generated kernel class requires the OpenCL C version of the target, which
    /// the accelerator builds the kernel with, so devices of older OpenCL C versions
    /// do not load it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Versions))]
    public void Wrapper_RequiresTheOpenCLCVersionOfTheTarget(int major, int minor)
    {
        var kernel = typeof(MemoryBufferKernels)
            .GetMethod(nameof(MemoryBufferKernels.ScaleKernel))!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        var (_, wrapper) = helper.GenerateLauncher(
            kernel,
            BackendType.OpenCL,
            backendInstance: CreateBackend(major, minor));

        Assert.Matches(
            @"RequiredCapabilities =>\s*new CLAcceleratorCapabilities " +
            $@"\{{ CVersion = new CLCVersion\({major}, {minor}\) \}};",
            wrapper);
    }

    /// <summary>
    /// <c>ctz</c> is an OpenCL C 2.0 built-in: below OpenCL C 2.0, the trailing
    /// zeros are counted with <c>popcount</c> on the unsigned type.
    /// </summary>
    [Theory]
    [MemberData(nameof(Versions))]
    public void TrailingZeroCount_UsesCtzOnlyFromOpenCLC20(int major, int minor)
    {
        var source = GenerateSource(
            typeof(OpenCLCVersionProbes).GetMethod(
                nameof(OpenCLCVersionProbes.TrailingZeroCountKernel))!,
            major,
            minor);

        if (major >= 2)
        {
            Assert.Matches(@"\(int\)ctz\(", source);
            return;
        }
        Assert.DoesNotMatch(@"\bctz\s*\(", source);
        Assert.Matches(
            @"\(\(int\)popcount\(~\(uint\)\w+ & \(\(uint\)\w+ - 1u\)\)\)",
            source);
        Assert.Matches(
            @"\(\(int\)popcount\(~\(ulong\)\w+ & \(\(ulong\)\w+ - 1ul\)\)\)",
            source);
    }

    /// <summary>
    /// The emitter writes the expression that the host check below evaluates: the
    /// popcount of the unsigned operand without its trailing zeros, with the one
    /// of the type of the operand.
    /// </summary>
    [Theory]
    [InlineData(false, "((int)popcount(~(uint)x & ((uint)x - 1u)))")]
    [InlineData(true, "((int)popcount(~(ulong)x & ((ulong)x - 1ul)))")]
    public void TrailingZeroCountExpression_IsThePinnedTemplate(
        bool is64Bit,
        string expected)
    {
        var type = is64Bit
            ? ArithmeticBasicValueType.UInt64
            : ArithmeticBasicValueType.UInt32;
        var emitter = new CLIntrinsicEmitter(CLVendor.Generic, CLCVersion.CL12);
        Assert.Equal(expected, emitter.EmitTrailingZeroCount("x", type));
        var cl20 = new CLIntrinsicEmitter(CLVendor.Generic, CLCVersion.CL20);
        Assert.Equal("(int)ctz(x)", cl20.EmitTrailingZeroCount("x", type));
    }

    /// <summary>
    /// The trailing zeros of the OpenCL C 1.2 expression, evaluated on the host, are
    /// those of <see cref="System.Numerics.BitOperations.TrailingZeroCount(ulong)"/>,
    /// including zero, negative values and the smallest value.
    /// </summary>
    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(-1L)]
    [InlineData(0x00F0_0000L)]
    [InlineData(int.MinValue)]
    [InlineData(long.MinValue)]
    [InlineData(0x0000_0001_0000_0000L)]
    public void TrailingZeroCountExpression_MatchesTheHost(long value)
    {
        static int PopCount(ulong bits) => System.Numerics.BitOperations.PopCount(bits);

        uint u = (uint)value;
        Assert.Equal(
            System.Numerics.BitOperations.TrailingZeroCount(u),
            PopCount(~u & (u - 1u)));
        ulong l = (ulong)value;
        Assert.Equal(
            System.Numerics.BitOperations.TrailingZeroCount(l),
            PopCount(~l & (l - 1ul)));
    }

    /// <summary>
    /// The work-group functions and the scoped fences are OpenCL C 2.0 built-ins:
    /// below OpenCL C 2.0, group votes and group broadcasts are lowered with
    /// sub-group functions and shared memory, as on the other backends, and fences
    /// are unscoped.
    /// </summary>
    [Theory]
    [MemberData(nameof(Versions))]
    public void GroupFunctionsAndFences_UseOpenCLC20BuiltInsOnlyFromOpenCLC20(
        int major,
        int minor)
    {
        var votes = GenerateSource(
            typeof(GroupKernels).GetMethod(nameof(GroupKernels.PredicateBarrierKernel))!,
            major,
            minor);
        var broadcast = GenerateSource(
            typeof(OpenCLCVersionProbes).GetMethod(
                nameof(OpenCLCVersionProbes.GroupBroadcastKernel))!,
            major,
            minor);

        if (major >= 2)
        {
            // Only explicitly grouped kernels reach the native functions
            var nativeVotes = GenerateSource(
                typeof(OpenCLCVersionProbes).GetMethod(
                    nameof(OpenCLCVersionProbes.ExplicitPredicateBarrierKernel))!,
                major,
                minor);
            var nativeBroadcast = GenerateSource(
                typeof(OpenCLCVersionProbes).GetMethod(
                    nameof(OpenCLCVersionProbes.ExplicitGroupBroadcastKernel))!,
                major,
                minor);
            Assert.Contains("work_group_reduce_add(", nativeVotes);
            Assert.Contains("work_group_all(", nativeVotes);
            Assert.Contains("work_group_any(", nativeVotes);
            Assert.Contains("atomic_work_item_fence(", nativeVotes);
            Assert.Contains("work_group_broadcast(", nativeBroadcast);
            return;
        }
        Assert.DoesNotMatch(@"\bwork_group_\w+\s*\(", votes);
        Assert.DoesNotMatch(@"\bwork_group_\w+\s*\(", broadcast);
        Assert.DoesNotContain("atomic_work_item_fence", votes);
        Assert.DoesNotContain("memory_scope", votes);
        Assert.Contains("mem_fence(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE)", votes);
        Assert.Contains("mem_fence(CLK_GLOBAL_MEM_FENCE)", votes);

        // The lowered group votes reduce over the sub-groups of the group
        Assert.Contains("sub_group_reduce_", votes);
        Assert.Contains("barrier(CLK_LOCAL_MEM_FENCE | CLK_GLOBAL_MEM_FENCE)", broadcast);
    }
}

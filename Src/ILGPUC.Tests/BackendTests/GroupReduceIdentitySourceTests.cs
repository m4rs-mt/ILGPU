// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupReduceIdentitySourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Reflection;
using Regex = System.Text.RegularExpressions.Regex;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that lowered group reductions with an identity that is not the neutral
/// element of the operation, whose unused per-warp slots hold the neutral element
/// instead, apply the identity once to the result, and that they compile with the
/// native compiler of every backend.
/// </summary>
public sealed class GroupReduceIdentitySourceTests
{
    /// <summary>
    /// Group reductions with identities that are not the neutral element of the
    /// operation.
    /// </summary>
    private static class IdentityKernels
    {
        public static void AllReduceAddFiveInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 5, (a, b) => a + b);

        public static void ReduceAddFiveInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.Reduce(data[index], 5, (a, b) => a + b);

        public static void AllReduceAndFiveInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 5, (a, b) => a & b);

        public static void AllReduceMaxFiveShort(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], (short)5, XMath.Max);

        public static void AllReduceMinFiveULong(
            Index1D index, ArrayView1D<ulong, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 5ul, XMath.Min);

        public static void AllReduceAddHalfFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 0.5f, (a, b) => a + b);

        public static void AllReduceMinOneFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 1.0f, XMath.Min);

        public static void AllReduceMaxOneHalf(
            Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], Half.One, XMath.Max);

        public static void AllReduceMulTwoDouble(
            Index1D index, ArrayView1D<double, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], 2.0, (a, b) => a * b);

        public static void AllReduceAddRuntimeInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(data[index], data[0], (a, b) => a + b);
    }

    /// <summary>
    /// The CPU, whose groups are one warp, reduces the warp, which does not use
    /// an identity, and applies the identity once to the result.
    /// </summary>
    [Theory]
    [InlineData(nameof(IdentityKernels.AllReduceAddFiveInt), "5", "Add")]
    [InlineData(nameof(IdentityKernels.ReduceAddFiveInt), "5", "Add")]
    [InlineData(nameof(IdentityKernels.AllReduceAndFiveInt), "5", "BitwiseAnd")]
    public void Cpu_NonNeutralIdentity_AppliesTheIdentityOnce(
        string kernel,
        string identity,
        string operation)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var source = helper.GenerateBackendCode(GetKernel(kernel), BackendType.CPU)
            .SourceCode;
        Assert.Single(Regex.Matches(source, @"WarpReduce|WarpAllReduce"));
        Assert.Matches(
            $@"Broadcast<int>\([^,]+, {identity}\);\s*" +
                $@"CPUMathIntrinsics\.{operation}<int>\(",
            source);
    }

    /// <summary>
    /// Every form compiles with the native compiler of its backend.
    /// </summary>
    private async Task Forms_CompileNatively(BackendType backend, string kernel)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");

        using var helper = new CompilationHelper(backend);
        var result = await helper.CompileToNativeAsync(GetKernel(kernel), backend);

        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
    }

    [SkippableTheory]
    [MemberData(nameof(NativeCasesOf), BackendType.Cuda)]
    [Trait("Backend", "Cuda")]
    public Task Cuda_Forms_CompileNatively(BackendType backend, string kernel) =>
        Forms_CompileNatively(backend, kernel);

    [SkippableTheory]
    [MemberData(nameof(NativeCasesOf), BackendType.ROCm)]
    [Trait("Backend", "ROCm")]
    public Task ROCm_Forms_CompileNatively(BackendType backend, string kernel) =>
        Forms_CompileNatively(backend, kernel);

    [SkippableTheory]
    [MemberData(nameof(NativeCasesOf), BackendType.OpenCL)]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_Forms_CompileNatively(BackendType backend, string kernel) =>
        Forms_CompileNatively(backend, kernel);

    [SkippableTheory]
    [MemberData(nameof(NativeCasesOf), BackendType.Metal)]
    [Trait("Backend", "Metal")]
    public Task Metal_Forms_CompileNatively(BackendType backend, string kernel) =>
        Forms_CompileNatively(backend, kernel);

    public static IEnumerable<object?[]> NativeCasesOf(BackendType backend) =>
        BackendRows.Select(NativeCases(), backend);

    /// <summary>
    /// Every kernel of <see cref="IdentityKernels"/> on every GPU backend that
    /// supports its types.
    /// </summary>
    public static TheoryData<BackendType, string> NativeCases()
    {
        var data = new TheoryData<BackendType, string>();
        foreach (var backend in new[]
        {
            BackendType.Cuda,
            BackendType.ROCm,
            BackendType.OpenCL,
            BackendType.Metal,
        })
        {
            foreach (var kernel in typeof(IdentityKernels).GetMethods(
                BindingFlags.Public | BindingFlags.Static))
            {
                // Metal has no doubles
                if (backend != BackendType.Metal ||
                    kernel.Name != nameof(IdentityKernels.AllReduceMulTwoDouble))
                {
                    data.Add(backend, kernel.Name);
                }
            }
        }
        return data;
    }

    /// <summary>
    /// Returns a kernel of <see cref="IdentityKernels"/>.
    /// </summary>
    private static MethodInfo GetKernel(string name) =>
        typeof(IdentityKernels).GetMethod(name)!;
}

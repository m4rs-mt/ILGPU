// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupScanIdentitySourceTests.cs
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
/// Checks that lowered group scans with an identity that is not the neutral
/// element of the operation scan their warps from the neutral element and apply
/// the identity once to the result, and that the neutral elements of every
/// operation and type compile with the native compiler of every backend.
/// </summary>
public sealed class GroupScanIdentitySourceTests
{
    /// <summary>
    /// Group scans with identities that are not the neutral element of the
    /// operation.
    /// </summary>
    private static class IdentityKernels
    {
        public static void ExclusiveAddFiveInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 5, (a, b) => a + b);

        public static void InclusiveAddFiveInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.InclusiveScan(data[index], 5, (a, b) => a + b);

        public static void ExclusiveMaxZeroInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 0, XMath.Max);

        public static void ExclusiveAndFiveInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 5, (a, b) => a & b);

        public static void ExclusiveMaxFiveShort(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], (short)5, XMath.Max);

        public static void ExclusiveMinFiveULong(
            Index1D index, ArrayView1D<ulong, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 5ul, XMath.Min);

        public static void ExclusiveAddHalfFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 0.5f, (a, b) => a + b);

        public static void ExclusiveMinOneFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 1.0f, XMath.Min);

        public static void ExclusiveMaxOneHalf(
            Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], Half.One, XMath.Max);

        public static void ExclusiveMulTwoDouble(
            Index1D index, ArrayView1D<double, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], 2.0, (a, b) => a * b);

        public static void ExclusiveAddRuntimeInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(data[index], data[0], (a, b) => a + b);
    }

    /// <summary>
    /// The CPU, whose groups are one warp, scans the warp from the neutral
    /// element and applies the identity once to the result.
    /// </summary>
    [Theory]
    [InlineData(
        nameof(IdentityKernels.ExclusiveAddFiveInt),
        "WarpScanExclusiveAdd<int>(",
        ", unchecked((int)(0)));",
        "5",
        "Add")]
    [InlineData(
        nameof(IdentityKernels.InclusiveAddFiveInt),
        "WarpScanInclusiveAdd<int>(",
        ", activeMask);",
        "5",
        "Add")]
    [InlineData(
        nameof(IdentityKernels.ExclusiveMaxZeroInt),
        "WarpScanExclusiveMax<int>(",
        ", unchecked((int)(-2147483648)));",
        "0",
        "Max")]
    public void Cpu_NonNeutralIdentity_ScansFromNeutralElement(
        string kernel,
        string call,
        string callEnd,
        string identity,
        string operation)
    {
        var source = GenerateSource(BackendType.CPU, kernel);
        var scan = Assert.Single(
            Regex.Matches(source, Regex.Escape(call) + "[^\\n]*"));
        Assert.EndsWith(callEnd, scan.Value);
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
                    kernel.Name != nameof(IdentityKernels.ExclusiveMulTwoDouble))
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

    /// <summary>
    /// Generates the source of a kernel of <see cref="IdentityKernels"/>.
    /// </summary>
    private static string GenerateSource(BackendType backend, string kernel)
    {
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(GetKernel(kernel), backend).SourceCode;
    }
}

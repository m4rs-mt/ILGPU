// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolNotSourceTests.cs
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
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Kernels for <see cref="BoolNotSourceTests"/> that are only compiled to source,
/// because OpenCL C does not allow bool kernel parameters. Declared outside the
/// <c>ILGPUC.Tests.Kernels</c> namespace so that <see cref="KernelRegistry"/> does not
/// add them to the shared backend corpus.
/// </summary>
static class BoolNotSourceKernels
{
    public static void BoolParameterKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        bool p,
        bool q)
    {
        if (p)
            data[index] = 1;
        else
            data[index] = 2;
        bool differ = p ^ q;
        if (differ)
            data[index + 4] = 3;
        else
            data[index + 4] = 4;
    }
}

/// <summary>
/// Verifies that negating a bool emits a logical not on every backend. The bitwise
/// complement promotes a bool to int in C, C++, MSL and OpenCL C and is never false,
/// and it does not compile for bool in C#.
/// </summary>
public sealed class BoolNotSourceTests
{
    private const string BitwiseComplement = "~";
    private const string CpuBoolComplement = "OnesComplement<bool>";
    private const string LogicalNot = @"(?<![!=<>])!(?!=)";
    private const string CpuLaneNot = @"CPUVectorIntrinsics\.NotMask\(";

    private static readonly CompilationMode[] Modes =
        [CompilationMode.Debug, CompilationMode.Release];

    private static readonly BackendType[] AllBackends =
    [
        BackendType.CPU,
        BackendType.Cuda,
        BackendType.Metal,
        BackendType.OpenCL,
        BackendType.ROCm,
    ];

    private static readonly string[] NegationKernels =
    [
        nameof(BoolNotKernels.NoInlineLoopConditionKernel),
        nameof(BoolNotKernels.NoInlineCallKernel),
        nameof(BoolNotKernels.BoolFieldKernel),
        nameof(BoolNotKernels.UniformFlagKernel),
        nameof(BoolNotKernels.ShortCircuitKernel),
        nameof(BoolNotKernels.XorBranchKernel),
        nameof(BoolNotKernels.FloatClassKernel),
    ];

    public static TheoryData<BackendType, string> BackendsAndNegationKernels
    {
        get
        {
            var data = new TheoryData<BackendType, string>();
            foreach (var backend in AllBackends)
            {
                foreach (var kernel in NegationKernels)
                    data.Add(backend, kernel);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(BackendsAndNegationKernels))]
    public void NegatedBool_EmitsLogicalNot(BackendType backend, string kernelName)
    {
        foreach (var mode in Modes)
        {
            var source = GenerateSource(
                backend, typeof(BoolNotKernels), kernelName, mode);

            Assert.DoesNotContain(BitwiseComplement, source, StringComparison.Ordinal);
            if (backend == BackendType.CPU)
            {
                Assert.DoesNotContain(
                    CpuBoolComplement,
                    source,
                    StringComparison.Ordinal);
                Assert.Matches(CpuLaneNot, source);
            }
            else
            {
                Assert.Matches(LogicalNot, WithoutAtomicHelpers(source));
            }
        }
    }

    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void NegatedBool_KeepsOperandPrecedence(BackendType backend)
    {
        var call = GenerateSource(
            backend,
            typeof(BoolNotKernels),
            nameof(BoolNotKernels.NoInlineCallKernel));
        Assert.Matches(@"[(=] ?!tmp_\d+ \| tmp_\d+[,);]", call);

        var xor = GenerateSource(
            backend,
            typeof(BoolNotKernels),
            nameof(BoolNotKernels.XorBranchKernel));
        Assert.Matches(@"(= |if \()!\(tmp_\d+ \^ tmp_\d+\)[;)]", xor);

        var floatClass = GenerateSource(
            backend,
            typeof(BoolNotKernels),
            nameof(BoolNotKernels.FloatClassKernel));
        Assert.Matches(@"\(!isnan\(tmp_\d+\)[,)]", floatClass);
        Assert.Matches(
            @"(= |if \()!\([^;]* \? isnan\([^;]*\) : isinf\([^;]*\)\)[;)]",
            floatClass);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void NegatedBoolParameter_EmitsLogicalNot(BackendType backend)
    {
        foreach (var mode in Modes)
        {
            var source = GenerateSource(
                backend,
                typeof(BoolNotSourceKernels),
                nameof(BoolNotSourceKernels.BoolParameterKernel),
                mode);

            Assert.DoesNotContain(BitwiseComplement, source, StringComparison.Ordinal);
            Assert.Matches(@"(= |if \()!param_\d+_p[;)]", source);
            if (backend == BackendType.CPU)
            {
                // The CPU backend negates the xor through a temporary.
                Assert.Matches(
                    @"(tmp_\d+) = unchecked\(\(param_\d+_p \^ param_\d+_q\)\);" +
                    @"\s+tmp_\d+ = !\1;",
                    source);
            }
            else
            {
                Assert.Matches(
                    @"(= |if \()!\(param_\d+_p \^ param_\d+_q\)[;)]",
                    source);
            }
        }
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void NegatedCompareAndBoolView_EmitNoNegation(BackendType backend)
    {
        foreach (var kernelName in new[]
        {
            nameof(BoolNotKernels.NegatedCompareKernel),
            nameof(BoolNotKernels.BoolViewKernel),
        })
        {
            var source = GenerateSource(backend, typeof(BoolNotKernels), kernelName);

            Assert.DoesNotContain(BitwiseComplement, source, StringComparison.Ordinal);
            Assert.DoesNotContain(CpuBoolComplement, source, StringComparison.Ordinal);
            if (backend != BackendType.CPU)
                Assert.DoesNotMatch(LogicalNot, WithoutAtomicHelpers(source));
        }
    }

    [Theory]
    [InlineData(BackendType.CPU, "CPUMathIntrinsics.OnesComplement<int>(")]
    [InlineData(BackendType.Cuda, "~")]
    [InlineData(BackendType.Metal, "~")]
    [InlineData(BackendType.OpenCL, "~")]
    [InlineData(BackendType.ROCm, "~")]
    public void IntegerNot_EmitsBitwiseComplement(BackendType backend, string expected)
    {
        var kernel = typeof(UnaryIntOpKernels)
            .GetMethod(nameof(UnaryIntOpKernels.NotKernel))!
            .MakeGenericMethod(typeof(int));
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend)).SourceCode;

        Assert.Contains(expected, source, StringComparison.Ordinal);
        Assert.DoesNotMatch(CpuLaneNot, source);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void TiledMatrixMultiply_EmitsNoBitwiseComplement(BackendType backend)
    {
        var source = GenerateSource(
            backend,
            typeof(MatrixMultiplyKernels),
            nameof(MatrixMultiplyKernels.MatrixMultiplyTiledKernel),
            CompilationMode.Debug);

        Assert.DoesNotContain(BitwiseComplement, source, StringComparison.Ordinal);
        Assert.DoesNotContain(CpuBoolComplement, source, StringComparison.Ordinal);
    }

    /// <summary>
    /// Removes the lines of the Metal atomic compare-exchange helpers, which negate
    /// the result of <c>atomic_compare_exchange_weak_explicit</c> in every kernel.
    /// </summary>
    private static string WithoutAtomicHelpers(string source) =>
        Regex.Replace(source, @"^.*atomic_compare_exchange.*$", string.Empty,
            RegexOptions.Multiline);

    /// <summary>
    /// Generates the backend source code of the given test kernel and fails if
    /// compiling it trips a compiler assertion.
    /// </summary>
    private static string GenerateSource(
        BackendType backend,
        Type kernelClass,
        string kernelName,
        CompilationMode mode = CompilationMode.Release)
    {
        var kernel = kernelClass.GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(() => helper.GenerateBackendCode(
            kernel,
            backend,
            new CompilationProperties().WithMode(mode))).SourceCode;
        Assert.False(string.IsNullOrWhiteSpace(source));
        return source;
    }
}

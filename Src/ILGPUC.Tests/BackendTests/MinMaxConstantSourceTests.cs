// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MinMaxConstantSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the constant operands of min and max calls on sbyte and short
/// values have the type of the call in GPU sources: an int literal next to a
/// char or short variable makes the overloaded min and max functions of Metal
/// and OpenCL C ambiguous.
/// </summary>
public sealed class MinMaxConstantSourceTests
{
    /// <summary>
    /// Signed constants are cast to their types; unsigned constants keep the
    /// single cast to the unsigned type that selects the unsigned overload.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, "char", "short", "(uchar)(-56)")]
    [InlineData(BackendType.OpenCL, "char", "short", "(uchar)(-56)")]
    [InlineData(BackendType.Cuda, "signed char", "short", "-56")]
    [InlineData(BackendType.ROCm, "signed char", "short", "(unsigned char)(-56)")]
    public void SmallIntConstants_HaveTheirTypes(
        BackendType backend,
        string int8Type,
        string int16Type,
        string unsignedConstant)
    {
        var kernel = typeof(BinaryIntOpKernels).GetMethod(
            nameof(BinaryIntOpKernels.SmallIntMinMaxConstantKernel))!;
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend)).SourceCode;

        Assert.Contains($"({int8Type})50", source);
        Assert.Contains($"({int8Type})-50", source);
        Assert.Contains($"({int8Type})-10", source);
        Assert.Contains($"({int16Type})-1000", source);
        Assert.Contains($"({int16Type})1000", source);
        Assert.Contains($"({int16Type})-300", source);
        Assert.Contains(unsignedConstant, source);
        Assert.DoesNotContain($"({int8Type})-56", source);
    }
}

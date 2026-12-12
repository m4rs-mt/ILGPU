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
using System.Text.RegularExpressions;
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
    /// The constants of the unsigned kernels (the byte constants 50 and 200 and
    /// the ushort constants 300 and 40000, whose bit patterns are -56 and -25536 as
    /// signed values) in the calls of a backend. CUDA, Metal and OpenCL cast them
    /// to the unsigned type, and ROCm compares them as that type.
    /// </summary>
    private static string[] GetUnsignedConstantPatterns(BackendType backend) =>
        backend switch
        {
            BackendType.Metal or BackendType.OpenCL =>
            [
                @"(min|max)\([^\n]*\(uchar\)\(50\)",
                @"(min|max)\([^\n]*\(uchar\)\(-56\)",
                @"(min|max)\([^\n]*\(ushort\)\(300\)",
                @"(min|max)\([^\n]*\(ushort\)\(-25536\)",
            ],
            BackendType.Cuda =>
            [
                @"(min|max)\([^\n]*\(unsigned char\)\(50\)",
                @"(min|max)\([^\n]*\(unsigned char\)\(-56\)",
                @"(min|max)\([^\n]*\(unsigned short\)\(300\)",
                @"(min|max)\([^\n]*\(unsigned short\)\(-25536\)",
            ],
            _ =>
            [
                @"\(unsigned char\)\(50\) \?",
                @"\(unsigned char\)\(-56\) \?",
                @"\(unsigned short\)\(300\) \?",
                @"\(unsigned short\)\(-25536\) \?",
            ],
        };

    /// <summary>
    /// Signed constants are cast to their types inside the min and max calls;
    /// unsigned constants keep the single cast to the unsigned type that selects
    /// the unsigned overload.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Metal, "char", "short")]
    [InlineData(BackendType.OpenCL, "char", "short")]
    [InlineData(BackendType.Cuda, "signed char", "short")]
    [InlineData(BackendType.ROCm, "signed char", "short")]
    public void SmallIntConstants_HaveTheirTypes(
        BackendType backend,
        string int8Type,
        string int16Type)
    {
        var kernel = typeof(BinaryIntOpKernels).GetMethod(
            nameof(BinaryIntOpKernels.SmallIntMinMaxConstantKernel))!;
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend)).SourceCode;

        foreach (var constant in new[]
        {
            $"({int8Type})50",
            $"({int8Type})-50",
            $"({int8Type})-10",
            $"({int16Type})-1000",
            $"({int16Type})1000",
            $"({int16Type})-300",
        })
        {
            Assert.Matches(@"(min|max)\([^\n]*" + Regex.Escape(constant), source);
        }
        foreach (var pattern in GetUnsignedConstantPatterns(backend))
            Assert.Matches(pattern, source);
        Assert.DoesNotContain($"({int8Type})-56", source);
    }
}

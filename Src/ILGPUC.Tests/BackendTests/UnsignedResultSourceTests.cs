// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UnsignedResultSourceTests.cs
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
/// Checks that results of unsigned operations, which the C-family backends
/// compute in unsigned types, are cast back to their signed types before signed
/// operations use them.
/// </summary>
public sealed class UnsignedResultSourceTests
{
    /// <summary>
    /// Unsigned divisions, remainders, right shifts, Min, Max and conversions to
    /// unsigned types that are inlined into signed divisions, comparisons, shifts
    /// and conversions are cast to the signed types of their values. Conversions
    /// of floating-point values to unsigned types saturate with the conversion
    /// functions of OpenCL and the helpers of the other backends.
    /// </summary>
    [Theory]
    [InlineData(
        BackendType.OpenCL, "int", "uint", "long", "ulong", "char", "short",
        @"min\(\(uint\)", @"min\(\(uchar\)", @"max\(\(ushort\)", @"min\(\(ulong\)")]
    [InlineData(
        BackendType.Metal, "int", "uint", "long", "ulong", "char", "short",
        @"metal::min\(\(uint\)", @"metal::min\(\(uchar\)", @"metal::max\(\(ushort\)",
        @"\(\(ulong\)\(\w+\) < ")]
    [InlineData(
        BackendType.Cuda, "int", "unsigned int", "long long", "unsigned long long",
        "signed char", "short", @"umin\(", @"min\(", @"max\(", @"ullmin\(")]
    [InlineData(
        BackendType.ROCm, "int", "unsigned int", "long long", "unsigned long long",
        "signed char", "short", @"\(\(unsigned int\)\(\w+\) < ",
        @"\(\(unsigned char\)\(\w+\) < ", @"\(\(unsigned short\)\(\w+\) > ",
        @"\(\(unsigned long long\)\(\w+\) < ")]
    public void UnsignedResults_AreCastToSignedTypes(
        BackendType backend,
        string int32,
        string uint32,
        string int64,
        string uint64,
        string int8,
        string int16,
        string min32,
        string min8,
        string max16,
        string min64)
    {
        var kernel = typeof(BinaryIntOpKernels).GetMethod(
            nameof(BinaryIntOpKernels.UnsignedResultSignedUseKernel))!;
        using var helper = new CompilationHelper(backend);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend)).SourceCode;

        var i = $@"\({Regex.Escape(int32)}\)";
        var u = $@"\({Regex.Escape(uint32)}\)";
        var l = $@"\({Regex.Escape(int64)}\)";
        var ul = $@"\({Regex.Escape(uint64)}\)";
        var quotient = $@"\({u}\w+ / {u}\w+\)";
        string[] patterns =
        [
            $@"{i}{min32}",
            $@"{i}\({u}\w+ % {u}\w+\) / \w+",
            $@"{i}\({u}\w+ >> {u}1\) / \w+",
            $@"{i}{quotient} / \w+",
            $@"{i}{quotient} < \w+",
            $@"\(float\){i}{quotient}",
            $@"{i}{quotient} >> 1",
            $@"\({Regex.Escape(int8)}\){min8}",
            $@"\({Regex.Escape(int16)}\){max16}",
            $@"{l}\({ul}\w+ / {ul}\w+\) / \w+",
            $@"{l}{min64}",
            $@"{i}{u}{ul}\w+ / \w+",
            $@"{i}(?:convert_uint_sat_rtz|ilgpu_f32_to_u32)\(\(float\)",
        ];
        foreach (var pattern in patterns)
            Assert.Matches(pattern, source);
        Assert.DoesNotMatch($@"{u}\w+ [/%] {u}\w+ [/<>]", source);
        Assert.DoesNotMatch($@"{ul}\w+ / {ul}\w+ /", source);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NativeBinaryResultTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Compilers;
using ILGPUC.Tests.Framework;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that the test program builder takes the binary of a native compilation
/// only if there is one: a missing result or output must not fall back to the
/// source of the kernel without notice.
/// </summary>
public sealed class NativeBinaryResultTests
{
    private static CompilationResult CreateResult(bool success, string? output) =>
        new() { Success = success, Output = output };

    [Fact]
    public void Result_WithOutput_IsDecoded()
    {
        var binary = ProgramBuilder.GetNativeBinary(
            BackendType.Metal,
            CreateResult(true, Convert.ToBase64String([1, 2, 3])),
            "Kernel");
        Assert.Equal([1, 2, 3], binary);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingResultOrOutput_ThrowsWithKernelAndBackend(bool hasResult)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => ProgramBuilder.GetNativeBinary(
                BackendType.Metal,
                hasResult ? CreateResult(true, null) : null,
                "Kernel"));
        Assert.Contains("Metal", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'Kernel'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FailedResult_ThrowsWithExitCode()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => ProgramBuilder.GetNativeBinary(
                BackendType.Cuda,
                new CompilationResult
                {
                    Success = false,
                    ExitCode = 3,
                    StdErr = "error text",
                },
                "Kernel"));
        Assert.Contains("exit code 3", exception.Message, StringComparison.Ordinal);
        Assert.Contains("error text", exception.Message, StringComparison.Ordinal);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RocmArchitectureOptionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Compilers;
using System.CommandLine;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that <c>--rocm-arch</c> only takes the architectures that the compiler flag
/// policy allows hipcc to receive, so that a typo fails when the command line is
/// parsed and not after the whole compilation pipeline.
/// </summary>
public sealed class RocmArchitectureOptionTests
{
    private static ParseResult Parse(params string[] architectures)
    {
        var root = new RootCommand();
        _ = new Program.BuildCommand(root);
        return root.Parse(
            [
                "build", "--output-dir", "out", "-b", "ROCm",
                "--rocm-arch", .. architectures,
            ]);
    }

    [Theory]
    [InlineData("gfx1100")]
    [InlineData("gfx90a")]
    [InlineData("gfx942")]
    [InlineData("gfx90a:sramecc+:xnack-")]
    [InlineData("gfx11-generic")]
    [InlineData("gfx10-3-generic")]
    public void ValidArchitectures_AreAccepted(string architecture)
    {
        Assert.True(CompilerFlagPolicy.IsValidOffloadArch(architecture));
        Assert.DoesNotContain(
            Parse(architecture).Errors,
            error => error.Message.Contains("ROCm architecture"));
    }

    [Theory]
    [InlineData("gfx1100-o")]
    [InlineData("gfxfoo-bar")]
    [InlineData("gfx")]
    [InlineData("1100")]
    [InlineData("GFX1100")]
    [InlineData("gfx1100:feature")]
    [InlineData("gfx1100 -o")]
    public void InvalidArchitectures_AreRejected(string architecture)
    {
        Assert.False(CompilerFlagPolicy.IsValidOffloadArch(architecture));
        Assert.Contains(
            Parse("gfx1100", architecture).Errors,
            error => error.Message.Contains(
                $"'{architecture}' is not a valid ROCm architecture"));
    }

    [Theory]
    [InlineData("--offload-arch=gfx1100-o")]
    [InlineData("--offload-arch=gfxfoo-bar")]
    public void FlagPolicy_RejectsTheSameArchitectures(string flags)
    {
        Assert.False(CompilerFlagPolicy.TryValidate(
            CompilationTarget.Hip,
            flags,
            out _,
            out var error));
        Assert.Contains("is not allowed for target Hip", error);
    }
}

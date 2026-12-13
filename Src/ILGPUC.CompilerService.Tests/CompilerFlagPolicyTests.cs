// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompilerFlagPolicyTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Compilers;

namespace ILGPUC.CompilerService.Tests;

/// <summary>
/// Pins which extra flags <see cref="CompilerFlagPolicy"/> lets through to the native
/// compiler of each target.
/// </summary>
public sealed class CompilerFlagPolicyTests
{
    public static TheoryData<CompilationTarget> Targets
    {
        get
        {
            var targets = new TheoryData<CompilationTarget>();
            foreach (var target in Enum.GetValues<CompilationTarget>())
                targets.Add(target);
            return targets;
        }
    }

    /// <summary>
    /// The flags ILGPU's backends and test programs pass to each native compiler,
    /// together with the values these switches take.
    /// </summary>
    public static TheoryData<CompilationTarget, string> AllowedFlags => new()
    {
        { CompilationTarget.Cuda, "-gencode=arch=compute_80,code=compute_80" },
        { CompilationTarget.Cuda, "-gencode=arch=compute_100,code=compute_100" },
        { CompilationTarget.Cuda, "-gencode=arch=compute_90a,code=sm_90a" },
        { CompilationTarget.Cuda, "-arch=sm_80 --gpu-architecture=compute_120" },
        { CompilationTarget.Cuda, "--use_fast_math --ftz=true --fmad=false" },
        { CompilationTarget.Cuda, "--ftz=false --fmad=true -O0 -O3" },
        { CompilationTarget.Hip, "--offload-arch=gfx1100" },
        { CompilationTarget.Hip, "--offload-arch=gfx90a:sramecc+:xnack-" },
        { CompilationTarget.Hip, "--offload-arch=gfx11-generic" },
        { CompilationTarget.Hip, "--offload-arch=gfx10-3-generic" },
        { CompilationTarget.Hip, "--offload-arch=gfx90a" },
        { CompilationTarget.Hip, "--offload-arch=gfx942:xnack+" },
        {
            CompilationTarget.Hip,
            "--offload-arch=gfx1100 -ffast-math -fgpu-flush-denormals-to-zero " +
            "-ffp-contract=off -fwrapv"
        },
        {
            CompilationTarget.Hip,
            "-fno-fast-math -fno-gpu-flush-denormals-to-zero -fno-wrapv " +
            "-ffp-contract=on -ffp-contract=fast -O1"
        },
        // The ROCm assembly rows of the math mode tests
        { CompilationTarget.Hip, "--offload-arch=gfx1100 -ffast-math -S" },
        { CompilationTarget.Metal, "-fno-fast-math" },
        { CompilationTarget.Metal, "-ffast-math -ffp-contract=off -O2" },
        // The device output of Interop.Write and Interop.WriteLine (os_log)
        { CompilationTarget.Metal, "-fmetal-enable-logging" },
        { CompilationTarget.Metal, "-ffast-math -fmetal-enable-logging -O2" },
        { CompilationTarget.OpenCLIntel, "-cl-fast-relaxed-math -cl-denorms-are-zero" },
        { CompilationTarget.OpenCLAmd, "-cl-fast-relaxed-math -cl-denorms-are-zero" },
        { CompilationTarget.OpenCLAmd, "-cl-denorms-are-zero -O3" },
        // The fast math modes of OpenCL with fusion turned off
        {
            CompilationTarget.OpenCLIntel,
            "-cl-no-signed-zeros -cl-finite-math-only -cl-denorms-are-zero"
        },
        { CompilationTarget.OpenCLAmd, "-cl-no-signed-zeros -cl-finite-math-only" },
    };

    /// <summary>
    /// Flags that one native compiler takes but another one does not.
    /// </summary>
    public static TheoryData<CompilationTarget, string> FlagsOfOtherTargets => new()
    {
        { CompilationTarget.Cuda, "-ffast-math" },
        { CompilationTarget.Cuda, "--offload-arch=gfx1100" },
        { CompilationTarget.Cuda, "-cl-fast-relaxed-math" },
        { CompilationTarget.Cuda, "-S" },
        { CompilationTarget.Hip, "--use_fast_math" },
        { CompilationTarget.Hip, "-gencode=arch=compute_80,code=compute_80" },
        { CompilationTarget.Hip, "-cl-denorms-are-zero" },
        { CompilationTarget.Hip, "--offload-arch=gfx1100-o" },
        { CompilationTarget.Hip, "--offload-arch=gfxfoo-bar" },
        { CompilationTarget.Hip, "--offload-arch=gfx" },
        { CompilationTarget.Metal, "-fwrapv" },
        { CompilationTarget.Metal, "-fgpu-flush-denormals-to-zero" },
        { CompilationTarget.Metal, "-S" },
        { CompilationTarget.OpenCLIntel, "-O2" },
        { CompilationTarget.OpenCLIntel, "-ffast-math" },
        { CompilationTarget.OpenCLAmd, "-ffp-contract=off" },
        { CompilationTarget.OpenCLAmd, "--fmad=false" },
        { CompilationTarget.Cuda, "-fmetal-enable-logging" },
        { CompilationTarget.Hip, "-fmetal-enable-logging" },
        { CompilationTarget.OpenCLIntel, "-fmetal-enable-logging" },
        { CompilationTarget.OpenCLAmd, "-fmetal-enable-logging" },
    };

    [Theory]
    [MemberData(nameof(AllowedFlags))]
    public void AllowedFlags_AreSplitIntoArguments(CompilationTarget target, string flags)
    {
        Assert.True(
            CompilerFlagPolicy.TryValidate(
                target,
                flags,
                out var arguments,
                out var error),
            error);
        Assert.Null(error);
        Assert.Equal(flags.Split(' '), arguments);
        Assert.Equal(arguments, CompilerFlagPolicy.Validate(target, $"\t{flags}\n"));
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void NoFlags_AreAllowed(CompilationTarget target)
    {
        foreach (var flags in new[] { null, "", " \t\n" })
        {
            Assert.True(
                CompilerFlagPolicy.TryValidate(target, flags, out var args, out _));
            Assert.Empty(args);
        }
    }

    [Theory]
    [MemberData(nameof(Targets))]
    public void DisallowedFlags_AreRejected(CompilationTarget target)
    {
        foreach (var flag in CompilerArgumentTests.DisallowedFlags)
        {
            // Alone and after an allowed flag of the target
            var allowed = target is CompilationTarget.OpenCLIntel
                ? "-cl-fast-relaxed-math"
                : "-O2";
            foreach (var flags in new[] { flag, $"{allowed} {flag}" })
            {
                Assert.False(
                    CompilerFlagPolicy.TryValidate(
                        target,
                        flags,
                        out var args,
                        out var e),
                    $"{target}: {flags}");
                Assert.Empty(args);
                Assert.Contains($"'{flag}' is not allowed for target {target}", e);
            }
        }
    }

    [Theory]
    [MemberData(nameof(FlagsOfOtherTargets))]
    public void FlagsOfOtherTargets_AreRejected(CompilationTarget target, string flag)
    {
        var exception = Assert.Throws<ArgumentException>(
            () => CompilerFlagPolicy.Validate(target, flag));
        Assert.StartsWith(
            $"Compiler flag '{flag}' is not allowed for target {target}. Allowed flags: ",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The message names the allowed flags of the target, and quotes at most the
    /// start of a long rejected flag.
    /// </summary>
    [Fact]
    public void Rejection_ListsAllowedFlags()
    {
        Assert.False(CompilerFlagPolicy.TryValidate(
            CompilationTarget.Hip,
            "--offload-arch=gfx1100 -o /tmp/x",
            out _,
            out var error));
        Assert.Equal(
            "Compiler flag '-o' is not allowed for target Hip. Allowed flags: " +
            "--offload-arch=gfx<ID>[:<feature>+|-]...; -ffast-math, -fno-fast-math; " +
            "-fgpu-flush-denormals-to-zero, -fno-gpu-flush-denormals-to-zero; " +
            "-ffp-contract=on|off|fast; -fwrapv, -fno-wrapv; -O0 to -O3; -S.",
            error);

        Assert.False(CompilerFlagPolicy.TryValidate(
            CompilationTarget.Metal,
            new string('x', 1000),
            out _,
            out error));
        Assert.StartsWith(
            $"Compiler flag '{new string('x', 80)}...' is not allowed",
            error,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Quotes, backslashes, control characters and shell metacharacters are rejected
    /// before any flag is checked.
    /// </summary>
    [Theory]
    [MemberData(nameof(Targets))]
    public void DisallowedCharacters_AreRejected(CompilationTarget target)
    {
        string[] disallowed = ["-O2\"", "'-O2'", "-O2\\", "-O2\0", "-O2;", "$(id)"];
        foreach (var flags in disallowed)
        {
            Assert.False(CompilerFlagPolicy.TryValidate(target, flags, out _, out var e));
            Assert.StartsWith(
                "Compiler flags contain disallowed characters: U+",
                e,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void UnknownTarget_IsRejected()
    {
        Assert.False(CompilerFlagPolicy.TryValidate(
            (CompilationTarget)999,
            "-O2",
            out _,
            out var error));
        Assert.Equal("Unknown compilation target: 999", error);
    }
}

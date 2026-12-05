// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaMathModeTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Compilers;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the CUDA backend passes the math modes, flushing denormals to zero
/// and the fusion mode to nvcc, and that the PTX of nvcc follows them.
/// </summary>
public sealed class CudaMathModeTests
{
    /// <summary>
    /// Divides a sine, adds a square root and subtracts two products, which
    /// nvcc approximates, flushes to zero or fuses depending on its flags.
    /// </summary>
    internal static void MathKernel(
        Index1D index,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        data[index] = MathF.Sin(data[index]) / data[index + 1] +
            MathF.Sqrt(data[index + 2]) +
            data[index + 3] * data[index + 4] - data[index + 5] * data[index + 6];
    }

    private static readonly MethodInfo Math = typeof(CudaMathModeTests)
        .GetMethod(
            nameof(MathKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// The architecture flags of the test backend (SM 8.0).
    /// </summary>
    private const string ArchFlags = "-gencode=arch=compute_80,code=compute_80";

    private static string NormalizeNames(string source) =>
        Regex.Replace(source, @"(?<=_)\d+", "N");

    private static CompilationProperties GetProperties(
        MathMode mathMode,
        FusedMultiplyAddMode fusedMultiplyAdd,
        bool flushToZero) =>
        new(
            MathMode: mathMode,
            FusedMultiplyAddMode: fusedMultiplyAdd,
            EnableMathFlushToZero: flushToZero);

    /// <summary>
    /// Returns the flags of the native compile request.
    /// </summary>
    private static async Task<string?> GetCompilerFlagsAsync(
        CompilationProperties properties)
    {
        using var helper = new CompilationHelper(BackendType.Cuda);
        var source = helper.GenerateBackendCode(Math, BackendType.Cuda, properties);

        var manager = new RecordingCompilerManager();
        var backend = CompilationHelper.CreateBackend(BackendType.Cuda);
        await backend.CompileSourceAsync(source, manager, properties);
        Assert.NotNull(manager.Request);
        return manager.Request.ExtraFlags;
    }

    /// <summary>
    /// Both fast math modes select the fast math of nvcc, which flushes
    /// denormals to zero itself; otherwise flushing to zero has its own flag.
    /// Turning fusion off disables it after the fast math flag, which would
    /// allow it, and the default properties keep the flags unchanged.
    /// </summary>
    [Theory]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, false, "")]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, true, " --ftz=true")]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Off, false, " --fmad=false")]
    [InlineData(
        MathMode.Default,
        FusedMultiplyAddMode.Off,
        true,
        " --ftz=true --fmad=false")]
    [InlineData(MathMode.Fast, FusedMultiplyAddMode.Fast, false, " --use_fast_math")]
    [InlineData(MathMode.Fast, FusedMultiplyAddMode.Fast, true, " --use_fast_math")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Off,
        false,
        " --use_fast_math --fmad=false")]
    [InlineData(
        MathMode.Fast,
        FusedMultiplyAddMode.Off,
        true,
        " --use_fast_math --fmad=false")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Fast,
        false,
        " --use_fast_math")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Fast,
        true,
        " --use_fast_math")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Off,
        false,
        " --use_fast_math --fmad=false")]
    [InlineData(
        MathMode.Fast32BitOnly,
        FusedMultiplyAddMode.Off,
        true,
        " --use_fast_math --fmad=false")]
    public async Task MathMode_SelectsCompilerFlags(
        MathMode mathMode,
        FusedMultiplyAddMode fusedMultiplyAdd,
        bool flushToZero,
        string flags)
    {
        var properties = GetProperties(mathMode, fusedMultiplyAdd, flushToZero);
        Assert.Equal(ArchFlags + flags, await GetCompilerFlagsAsync(properties));
    }

    /// <summary>
    /// The default compilation properties pass the architecture alone.
    /// </summary>
    [Fact]
    public async Task Default_PassesArchitectureOnly() =>
        Assert.Equal(ArchFlags, await GetCompilerFlagsAsync(new()));

    /// <summary>
    /// The CUDA runtime loads the embedded binary only and never compiles the
    /// source, which is therefore the same in the default and the fast math
    /// modes (the 32-bit mode also narrows doubles, which this kernel has
    /// none of) and with denormals flushed to zero.
    /// </summary>
    [Fact]
    public void Source_IsIndependentOfMathMode()
    {
        using var helper = new CompilationHelper(BackendType.Cuda);
        var expected = NormalizeNames(helper.GenerateBackendCode(
            Math,
            BackendType.Cuda,
            new()).SourceCode);
        foreach (var mathMode in Enum.GetValues<MathMode>())
        {
            foreach (bool flushToZero in new[] { false, true })
            {
                var source = helper.GenerateBackendCode(
                    Math,
                    BackendType.Cuda,
                    GetProperties(mathMode, FusedMultiplyAddMode.Fast, flushToZero));
                Assert.Equal(expected, NormalizeNames(source.SourceCode));
            }
        }
    }

    /// <summary>
    /// Forwards the CUDA compile requests of the backend to the native
    /// compiler, asking for PTX instead of a fatbin.
    /// </summary>
    private sealed class PtxCompilerManager(ICompilerManager manager) :
        ICompilerManager
    {
        public Task<CompilationResult> CompileAsync(
            CompileRequest request,
            CancellationToken ct) =>
            manager.CompileAsync(
                new CompileRequest
                {
                    // The flags in a comment key the caches of compiler
                    // services by the flags in any case
                    SourceCode = request.SourceCode +
                        $"\n// {request.ExtraFlags}\n",
                    Target = request.Target,
                    OutputType = OutputType.Ptx,
                    OptimizationLevel = request.OptimizationLevel,
                    IncludePaths = request.IncludePaths,
                    CompilerDirectives = request.CompilerDirectives,
                    ExtraFlags = request.ExtraFlags,
                },
                ct);

        public Task<CompilationCapabilities> GetCapabilitiesAsync(
            CancellationToken ct) =>
            manager.GetCapabilitiesAsync(ct);
    }

    private static int Count(string ptx, string pattern) =>
        Regex.Matches(ptx, pattern, RegexOptions.Multiline).Count;

    /// <summary>
    /// nvcc compiles the kernel to PTX that follows the flags: the fast math
    /// modes approximate the sine, the division and the square root and flush
    /// denormals to zero; flushing to zero alone keeps all of them correctly
    /// rounded; and turning fusion off keeps the products and the difference
    /// apart even in the fast math modes.
    /// </summary>
    [SkippableTheory]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, false)]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Fast, true)]
    [InlineData(MathMode.Default, FusedMultiplyAddMode.Off, false)]
    [InlineData(MathMode.Fast, FusedMultiplyAddMode.Fast, false)]
    [InlineData(MathMode.Fast, FusedMultiplyAddMode.Off, false)]
    [InlineData(MathMode.Fast32BitOnly, FusedMultiplyAddMode.Fast, false)]
    [InlineData(MathMode.Fast32BitOnly, FusedMultiplyAddMode.Off, true)]
    [Trait("Backend", "Cuda")]
    public async Task MathMode_NativeCompilation(
        MathMode mathMode,
        FusedMultiplyAddMode fusedMultiplyAdd,
        bool flushToZero)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(BackendType.Cuda),
            "Native compiler for Cuda is not available");

        var properties = GetProperties(mathMode, fusedMultiplyAdd, flushToZero);
        using var helper = new CompilationHelper(BackendType.Cuda);
        var source = helper.GenerateBackendCode(Math, BackendType.Cuda, properties);
        var target = Availability.MapToTarget(BackendType.Cuda)!.Value;
        var manager = new PtxCompilerManager(
            await CompilerManagerFactory.ResolveAsync(target));
        var backend = CompilationHelper.CreateBackend(BackendType.Cuda);
        var result = await backend.CompileSourceAsync(source, manager, properties);

        Assert.NotNull(result);
        Assert.True(result.Success, $"Native compilation failed: {result.StdErr}");
        var ptx = result.Output!;

        // Compiler services that predate the extra flags of the requests
        // compile for the default architecture of nvcc without any flags
        Skip.IfNot(
            ptx.Contains(".target sm_80", StringComparison.Ordinal),
            "The compiler service does not pass the compiler flags to nvcc yet");

        bool fast = mathMode != MathMode.Default;
        bool ftz = fast || flushToZero;
        Assert.Equal(fast, Count(ptx, @"\bsin\.approx\.ftz\.f32\b") > 0);
        Assert.Equal(fast, Count(ptx, @"\bsqrt\.approx\.ftz\.f32\b") > 0);
        Assert.Equal(fast, Count(ptx, @"\bdiv\.(approx|full)\.ftz\.f32\b") > 0);
        Assert.Equal(!fast, Count(ptx, @"\bdiv\.rn(\.ftz)?\.f32\b") > 0);
        Assert.Equal(!fast, Count(ptx, @"\bsqrt\.rn(\.ftz)?\.f32\b") > 0);
        Assert.Equal(!ftz, Count(ptx, @"\b(div|sqrt)\.rn\.f32\b") > 0);
        Assert.Equal(ftz, Count(ptx, @"\b(add|sub|mul)(\.rn)?\.ftz\.f32\b") > 0);
        Assert.Equal(!ftz, Count(ptx, @"\b(add|sub|mul)(\.rn)?\.f32\b") > 0);

        // Without the libdevice sine, the products and the difference are
        // the only candidates for a multiply-add
        if (fast)
        {
            Assert.Equal(
                fusedMultiplyAdd == FusedMultiplyAddMode.Fast,
                Count(ptx, @"\bfma\.rn(\.ftz)?\.f32\b") > 0);
        }
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SignedOverflowSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.CommandLine;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that every backend keeps signed integer arithmetic as it is by
/// default and makes it wrap around in the generated source, the native
/// compiler options and the embedded source for runtime compilation if
/// wrapping is requested.
/// </summary>
public sealed class SignedOverflowSourceTests
{
    /// <summary>
    /// Adds, subtracts, multiplies, shifts and negates int and long values.
    /// </summary>
    internal static void ArithmeticKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> ints,
        ArrayView1D<long, Stride1D.Dense> longs)
    {
        int a = ints[index];
        int b = ints[index + 1];
        ints[index + 2] = a + b;
        ints[index + 3] = a - b;
        ints[index + 4] = a * b;
        ints[index + 5] = a << b;
        ints[index + 6] = -a;

        long c = longs[index];
        long d = longs[index + 1];
        longs[index + 2] = c + d;
        longs[index + 3] = c - d;
        longs[index + 4] = c * d;
        longs[index + 5] = c << b;
        longs[index + 6] = -c;
    }

    private static readonly MethodInfo Arithmetic = typeof(SignedOverflowSourceTests)
        .GetMethod(
            nameof(ArithmeticKernel),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private static string NormalizeNames(string source) =>
        Regex.Replace(source, @"(?<=_)\d+", "N");

    private static CompilationProperties GetProperties(
        SignedOverflowMode signedOverflow) =>
        new(SignedOverflowMode: signedOverflow);

    private static string GenerateSource(
        CompilationHelper helper,
        BackendType backendType,
        SignedOverflowMode signedOverflow) =>
        AssertionRecorder.Run(() => helper.GenerateBackendCode(
            Arithmetic,
            backendType,
            GetProperties(signedOverflow))).SourceCode;

    /// <summary>
    /// Removes the guard of the implicitly grouped kernel against its launch
    /// extent from the given source, which compares the int index as unsigned
    /// on CUDA, ROCm and OpenCL, so that only the arithmetic under test is
    /// checked for conversions to unsigned types.
    /// </summary>
    private static string WithoutExtentGuard(string source)
    {
        var extent = EntryPointLaunch.GetExtentParameterName(0);
        return string.Join(
            '\n',
            Array.FindAll(
                source.Split('\n'),
                line => !(line.TrimStart().StartsWith("if (", StringComparison.Ordinal)
                    && line.Contains(extent, StringComparison.Ordinal)
                    && line.TrimEnd().EndsWith("return;", StringComparison.Ordinal))));
    }

    /// <summary>
    /// Returns the patterns of the five operations computed through the
    /// unsigned type of the given signed and unsigned type names.
    /// </summary>
    private static string[] GetWrappingPatterns(string signedType, string unsignedType)
    {
        var s = Regex.Escape($"({signedType})");
        var u = Regex.Escape($"({unsignedType})");
        return
        [
            $@"{s}\({u}\w+ \+ {u}\w+\)",
            $@"{s}\({u}\w+ - {u}\w+\)",
            $@"{s}\({u}\w+ \* {u}\w+\)",
            $@"{s}\({u}\w+ << ",
            $@"{s}-{u}\w+",
        ];
    }

    /// <summary>
    /// Returns the flags of the native compile request of the given backend.
    /// </summary>
    private static async Task<string> GetCompilerFlagsAsync(
        BackendType backendType,
        SignedOverflowMode signedOverflow)
    {
        var properties = GetProperties(signedOverflow);
        using var helper = new CompilationHelper(backendType);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(Arithmetic, backendType, properties));

        var manager = new RecordingCompilerManager();
        var backend = CompilationHelper.CreateBackend(backendType);
        await backend.CompileSourceAsync(source, manager, properties);
        Assert.NotNull(manager.Request);
        return manager.Request.ExtraFlags ?? string.Empty;
    }

    /// <summary>
    /// Signed overflow is undefined by default, in the compilation properties
    /// and on the command line.
    /// </summary>
    [Fact]
    public void Default_IsFast()
    {
        Assert.Equal(
            SignedOverflowMode.Fast,
            new CompilationProperties().SignedOverflowMode);

        var command = new Command("compile");
        var options = new Program.CompilationPropertiesOptions(command);
        Assert.Equal(
            SignedOverflowMode.Fast,
            options.GetProperties(command.Parse([])).SignedOverflowMode);
    }

    /// <summary>
    /// The --signed-overflow option selects the mode in any case.
    /// </summary>
    [Theory]
    [InlineData("fast", SignedOverflowMode.Fast)]
    [InlineData("wrap", SignedOverflowMode.Wrap)]
    [InlineData("Wrap", SignedOverflowMode.Wrap)]
    public void CommandLine_SelectsMode(string value, SignedOverflowMode expected)
    {
        var command = new Command("compile");
        var options = new Program.CompilationPropertiesOptions(command);
        var result = command.Parse(["--signed-overflow", value]);

        Assert.Empty(result.Errors);
        Assert.Equal(expected, options.GetProperties(result).SignedOverflowMode);
    }

    /// <summary>
    /// hipcc wraps signed arithmetic around if -fwrapv is passed.
    /// </summary>
    [Theory]
    [InlineData(SignedOverflowMode.Fast, false)]
    [InlineData(SignedOverflowMode.Wrap, true)]
    public async Task ROCm_PassesWrapFlag(
        SignedOverflowMode signedOverflow,
        bool wraps)
    {
        var flags = await GetCompilerFlagsAsync(BackendType.ROCm, signedOverflow);
        Assert.Equal(wraps, flags.Contains("-fwrapv"));
    }

    /// <summary>
    /// The other native compilers receive no flag, as their sources wrap
    /// around themselves.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, SignedOverflowMode.Fast)]
    [InlineData(BackendType.Cuda, SignedOverflowMode.Wrap)]
    [InlineData(BackendType.Metal, SignedOverflowMode.Fast)]
    [InlineData(BackendType.Metal, SignedOverflowMode.Wrap)]
    [InlineData(BackendType.OpenCL, SignedOverflowMode.Fast)]
    [InlineData(BackendType.OpenCL, SignedOverflowMode.Wrap)]
    public async Task Flags_AreIndependentOfMode(
        BackendType backendType,
        SignedOverflowMode signedOverflow)
    {
        var flags = await GetCompilerFlagsAsync(backendType, signedOverflow);
        Assert.DoesNotContain("wrapv", flags);
        Assert.Equal(
            await GetCompilerFlagsAsync(backendType, SignedOverflowMode.Fast),
            flags);
    }

    /// <summary>
    /// CUDA, OpenCL and Metal sources compute the five operations through the
    /// unsigned type if wrapping is requested, and keep them as they are by
    /// default.
    /// </summary>
    [Theory]
    [InlineData(
        BackendType.Cuda, "int", "unsigned int", "long long", "unsigned long long")]
    [InlineData(BackendType.OpenCL, "int", "uint", "long", "ulong")]
    [InlineData(BackendType.Metal, "int", "uint", "long", "ulong")]
    public void Source_WrapsThroughUnsignedTypes(
        BackendType backendType,
        string int32,
        string uint32,
        string int64,
        string uint64)
    {
        using var helper = new CompilationHelper(backendType);
        var fast = GenerateSource(helper, backendType, SignedOverflowMode.Fast);
        var wrap = GenerateSource(helper, backendType, SignedOverflowMode.Wrap);

        string[] patterns =
        [
            .. GetWrappingPatterns(int32, uint32),
            .. GetWrappingPatterns(int64, uint64),
        ];
        foreach (var pattern in patterns)
        {
            Assert.Matches(pattern, wrap);
            Assert.DoesNotMatch(pattern, fast);
        }
        var fastArithmetic = WithoutExtentGuard(fast);
        Assert.DoesNotContain($"({uint32})", fastArithmetic);
        Assert.DoesNotContain($"({uint64})", fastArithmetic);
    }

    /// <summary>
    /// By default, the sources of all GPU backends keep the signed operators
    /// as they are, without any conversion to unsigned types (apart from the
    /// guard against the launch extent).
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void Default_KeepsSignedOperators(BackendType backendType)
    {
        using var helper = new CompilationHelper(backendType);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(Arithmetic, backendType)).SourceCode;

        Assert.Matches(@"= \w+ \+ \w+;", source);
        Assert.Matches(@"= \w+ - \w+;", source);
        Assert.Matches(@"= \w+ \* \w+;", source);
        Assert.Matches(@"= \w+ << \(\w+ & 31\);", source);
        Assert.Matches(@"= \w+ << \(\w+ & 63\);", source);
        Assert.Matches(@"= -\w+;", source);
        Assert.DoesNotMatch(
            @"\((unsigned|uint|ulong)\b",
            WithoutExtentGuard(source));
    }

    /// <summary>
    /// The OpenCL and Metal runtimes compile the embedded source if no binary
    /// is embedded, which wraps around just like the offline-compiled source.
    /// </summary>
    [Theory]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void EmbeddedSource_WrapsThroughUnsignedTypes(BackendType backendType)
    {
        using var helper = new CompilationHelper(backendType);
        var patterns = GetWrappingPatterns("int", "uint");
        foreach (var mode in new[] { SignedOverflowMode.Fast, SignedOverflowMode.Wrap })
        {
            var (_, wrapper) = AssertionRecorder.Run(() => helper.GenerateLauncher(
                Arithmetic,
                backendType,
                props: GetProperties(mode)));
            Assert.Contains("KernelSource", wrapper);
            foreach (var pattern in patterns)
            {
                Assert.Equal(
                    mode == SignedOverflowMode.Wrap,
                    Regex.IsMatch(wrapper, pattern));
            }
        }
    }

    /// <summary>
    /// ROCm sources are the same in both modes (up to the generated names), as
    /// hipcc receives -fwrapv, and so are CPU kernels, whose C# arithmetic
    /// always wraps around.
    /// </summary>
    [Theory]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.CPU)]
    public void Source_IsIndependentOfMode(BackendType backendType)
    {
        using var helper = new CompilationHelper(backendType);
        var fast = GenerateSource(helper, backendType, SignedOverflowMode.Fast);
        var wrap = GenerateSource(helper, backendType, SignedOverflowMode.Wrap);
        Assert.Equal(NormalizeNames(fast), NormalizeNames(wrap));
    }

    /// <summary>
    /// The sources that wrap around compile with the native compilers.
    /// </summary>
    [SkippableTheory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public async Task Wrap_CompilesNatively(BackendType backendType)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backendType),
            $"Native compiler for {backendType} is not available");

        using var helper = new CompilationHelper(backendType);
        var result = await AssertionRecorder.RunAsync(() => helper.CompileToNativeAsync(
            Arithmetic,
            backendType,
            GetProperties(SignedOverflowMode.Wrap)));
        Assert.NotNull(result);
        Assert.True(result.Success, $"Native compilation failed: {result.StdErr}");
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompilationHelperAssertionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;
using Xunit.Sdk;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that every compilation stage of <see cref="CompilationHelper"/> fails the
/// test when the compiler trips an assertion, also when the compiler recovers from
/// it, so that tests calling the helper directly cannot hide assertion failures.
/// </summary>
/// <remarks>
/// Each kernel loads a static field whose class constructor trips an assertion and
/// recovers from it. The frontend reads the field value while it generates code, so
/// the assertion fires inside the compilation. A class constructor runs only once
/// per process, so every test uses its own probe class.
/// </remarks>
public sealed class CompilationHelperAssertionTests
{
    #region Probes

    /// <summary>
    /// Trips an assertion and recovers from it. <see cref="Trace.Fail(string)"/> is
    /// used instead of <see cref="Debug.Fail(string)"/> since it is also compiled
    /// into Release builds, and it reaches the same listeners.
    /// </summary>
    private static int Trip(string name)
    {
        try
        {
            Trace.Fail($"Probe assertion {name}");
        }
        catch (Exception)
        {
            // The test host's own listener may throw on a failure
        }
        return 1;
    }

    private static class ModuleProbe
    {
        public static readonly int Value = Trip(nameof(ModuleProbe));
    }

    private static class IRProbe
    {
        public static readonly int Value = Trip(nameof(IRProbe));
    }

    private static class SourceProbe
    {
        public static readonly int Value = Trip(nameof(SourceProbe));
    }

    private static class LauncherProbe
    {
        public static readonly int Value = Trip(nameof(LauncherProbe));
    }

    private static class NativeProbe
    {
        public static readonly int Value = Trip(nameof(NativeProbe));
    }

    private static class OuterRecorderProbe
    {
        public static readonly int Value = Trip(nameof(OuterRecorderProbe));
    }

    private static class ThrowingProbe
    {
        public static readonly int Value = Trip(nameof(ThrowingProbe));
    }

    #endregion

    #region Kernels

    private static void ModuleKernel(Index1D index, ArrayView<int> output) =>
        output[index] = ModuleProbe.Value;

    private static void IRKernel(Index1D index, ArrayView<int> output) =>
        output[index] = IRProbe.Value;

    private static void SourceKernel(Index1D index, ArrayView<int> output) =>
        output[index] = SourceProbe.Value;

    private static void LauncherKernel(Index1D index, ArrayView<int> output) =>
        output[index] = LauncherProbe.Value;

    private static void NativeKernel(Index1D index, ArrayView<int> output) =>
        output[index] = NativeProbe.Value;

    private static void OuterRecorderKernel(Index1D index, ArrayView<int> output) =>
        output[index] = OuterRecorderProbe.Value;

    /// <summary>
    /// Trips an assertion, and then calls <see cref="Array.Rank"/>, which kernels do
    /// not support and which the frontend rejects with ILGPU1200, so that the
    /// compilation throws.
    /// </summary>
    private static void ThrowingKernel(Index1D index, ArrayView<int> output)
    {
        output[index] = ThrowingProbe.Value;
        var values = new int[2];
        output[index] += values.Rank;
    }

    /// <summary>
    /// Calls <see cref="Array.Rank"/> without tripping an assertion.
    /// </summary>
    private static void UnsupportedKernel(Index1D index, ArrayView<int> output)
    {
        var values = new int[2];
        output[index] = values.Rank;
    }

    #endregion

    private static MethodInfo GetKernel(string name) =>
        typeof(CompilationHelperAssertionTests).GetMethod(
            name,
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private static void AssertProbeReported(FailException exception, string probe)
    {
        Assert.Contains("Compiler assertions failed", exception.Message);
        Assert.Contains($"Probe assertion {probe}", exception.Message);
    }

    [Fact]
    public void CompileToModule_ReportsAssertions()
    {
        using var helper = new CompilationHelper();
        var exception = Assert.Throws<FailException>(
            () => helper.CompileToModule(GetKernel(nameof(ModuleKernel))));
        AssertProbeReported(exception, nameof(ModuleProbe));
    }

    [Fact]
    public void GetNormalizedIR_ReportsAssertions()
    {
        using var helper = new CompilationHelper();
        var exception = Assert.Throws<FailException>(
            () => helper.GetNormalizedIR(
                GetKernel(nameof(IRKernel)),
                IRDumpPoint.AfterGlobalOpt));
        AssertProbeReported(exception, nameof(IRProbe));
    }

    [Fact]
    public void GenerateBackendCode_ReportsAssertions()
    {
        using var helper = new CompilationHelper();
        var exception = Assert.Throws<FailException>(
            () => helper.GenerateBackendCode(
                GetKernel(nameof(SourceKernel)),
                BackendType.CPU));
        AssertProbeReported(exception, nameof(SourceProbe));
    }

    [Fact]
    public void GenerateLauncher_ReportsAssertions()
    {
        using var helper = new CompilationHelper();
        var exception = Assert.Throws<FailException>(
            () => helper.GenerateLauncher(
                GetKernel(nameof(LauncherKernel)),
                BackendType.CPU));
        AssertProbeReported(exception, nameof(LauncherProbe));
    }

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public async Task CompileToNativeAsync_ReportsAssertions()
    {
        // The native compiler of any backend that has one on this machine
        BackendType? backend = null;
        foreach (var candidate in new[]
        {
            BackendType.Metal,
            BackendType.Cuda,
            BackendType.OpenCL,
            BackendType.ROCm,
        })
        {
            if (await Availability.IsCompilerAvailableAsync(candidate))
            {
                backend = candidate;
                break;
            }
        }
        Skip.If(backend is null, "No native compiler is available");

        using var helper = new CompilationHelper();
        var exception = await Assert.ThrowsAsync<FailException>(
            () => helper.CompileToNativeAsync(
                GetKernel(nameof(NativeKernel)),
                backend!.Value));
        AssertProbeReported(exception, nameof(NativeProbe));
    }

    /// <summary>
    /// A stage that throws after it tripped an assertion fails the test with both,
    /// so that a test expecting the exception cannot hide the assertion.
    /// </summary>
    [Fact]
    public void ThrowingStage_ReportsAssertionsAndException()
    {
        using var helper = new CompilationHelper();
        var exception = Assert.Throws<FailException>(
            () => helper.GenerateBackendCode(
                GetKernel(nameof(ThrowingKernel)),
                BackendType.CPU));
        AssertProbeReported(exception, nameof(ThrowingProbe));
        Assert.Contains(nameof(KernelCompilationException), exception.Message);
        Assert.Contains("ILGPU1200", exception.Message);
    }

    /// <summary>
    /// A stage that throws without tripping an assertion throws its exception.
    /// </summary>
    [Fact]
    public void ThrowingStage_WithoutAssertions_Throws()
    {
        using var helper = new CompilationHelper();
        var exception = Assert.Throws<KernelCompilationException>(
            () => helper.GenerateBackendCode(
                GetKernel(nameof(UnsupportedKernel)),
                BackendType.CPU));
        Assert.Equal("ILGPU1200", exception.Id);
    }

    /// <summary>
    /// A recorder the test started itself keeps the failures, so the test can
    /// inspect them.
    /// </summary>
    [Fact]
    public void OuterRecorder_KeepsAssertions()
    {
        using var helper = new CompilationHelper();
        using var recorder = AssertionRecorder.Start();
        helper.CompileToModule(GetKernel(nameof(OuterRecorderKernel)));
        recorder.Dispose();

        var failure = Assert.Single(recorder.Failures);
        Assert.Contains($"Probe assertion {nameof(OuterRecorderProbe)}", failure);
    }
}

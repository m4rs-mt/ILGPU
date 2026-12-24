// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BuildReferenceCliTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Runs the built <c>ilgpuc build</c> command on a source file with no kernels, so the
/// reference handling is the only thing under test. A native file in the reference list
/// is skipped with a warning, and a managed file that cannot be read fails the build.
/// </summary>
public sealed class BuildReferenceCliTests
{
    /// <summary>
    /// A minimal ELF header. It is native, and it is not a managed assembly.
    /// </summary>
    private static readonly byte[] ElfBytes =
        [0x7F, 0x45, 0x4C, 0x46, 2, 1, 1, 0, 0, 0, 0, 0];

    private static readonly string ManagedReference =
        typeof(ILGPU.Index1D).Assembly.Location;

    [Fact]
    public async Task NativeEntryAmongManagedReferencesIsSkippedWithWarning()
    {
        var root = NewWorkDirectory();
        try
        {
            var native = Path.Combine(root, "libshim.so");
            File.WriteAllBytes(native, ElfBytes);

            var result = await RunBuildAsync(root, [native, ManagedReference]);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Skipping native reference", result.StdErr);
            Assert.Contains(native, result.StdErr);
            Assert.Contains("No kernel launch sites found", result.StdOut);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TruncatedManagedEntryFailsTheBuildEvenWithValidPeers()
    {
        var root = NewWorkDirectory();
        try
        {
            // A managed copy cut short keeps its PE header, so it looks like a PE image.
            // Skipping it would let the build succeed without a reference the caller
            // named, so it must fail instead.
            var truncated = Path.Combine(root, "Truncated.dll");
            var bytes = File.ReadAllBytes(ManagedReference);
            File.WriteAllBytes(truncated, bytes[..1024]);

            // The peer carries a different identity, so only the classifier's refusal can
            // fail the build. A same-identity peer would trip the ambiguity guard instead
            // and pass for the wrong reason.
            var peer = typeof(BuildReferenceCliTests).Assembly.Location;
            var result = await RunBuildAsync(root, [truncated, peer]);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains(truncated, result.StdErr);
            Assert.Contains(
                "neither a managed assembly nor a recognized native binary",
                result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TwoFilesWithOneIdentityFailTheBuildNamingBoth()
    {
        var root = NewWorkDirectory();
        try
        {
            var first = Path.Combine(root, "a", "ILGPU.dll");
            var second = Path.Combine(root, "b", "ILGPU.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(first)!);
            Directory.CreateDirectory(Path.GetDirectoryName(second)!);
            File.Copy(ManagedReference, first);
            File.Copy(ManagedReference, second);

            var result = await RunBuildAsync(root, [first, second]);

            Assert.Equal(1, result.ExitCode);
            Assert.Contains("Ambiguous reference", result.StdErr);
            Assert.Contains(first, result.StdErr);
            Assert.Contains(second, result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task TwoSpellingsOfOneFileAreAcceptedAsOneReference()
    {
        var root = NewWorkDirectory();
        try
        {
            // A '..' detour reaches the same file, and normalization makes both spellings
            // one full path, so the build must accept them without an ambiguity error.
            var directory = Path.GetDirectoryName(ManagedReference)!;
            var detour = Path.Combine(
                directory,
                "..",
                Path.GetFileName(directory),
                Path.GetFileName(ManagedReference));

            var result = await RunBuildAsync(root, [ManagedReference, detour]);

            Assert.Equal(0, result.ExitCode);
            Assert.DoesNotContain("Ambiguous reference", result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OnlyNativeReferencesNamedFailsInsteadOfFallingBack()
    {
        var root = NewWorkDirectory();
        try
        {
            var native = Path.Combine(root, "libshim.so");
            File.WriteAllBytes(native, ElfBytes);

            var result = await RunBuildAsync(root, [native]);

            // With every named reference skipped, the platform fallback must not take
            // over and compile against the tool's own ILGPU.
            Assert.Equal(1, result.ExitCode);
            Assert.Contains(
                "none of the named references is a managed assembly",
                result.StdErr);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// Creates a fresh directory for one test's files.
    /// </summary>
    private static string NewWorkDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>
    /// Runs <c>ilgpuc build</c> with a trivial source file and the given references.
    /// </summary>
    private static async Task<BuildResult> RunBuildAsync(
        string root,
        string[] references)
    {
        var source = Path.Combine(root, "Probe.cs");
        File.WriteAllText(
            source,
            "namespace Probe { public static class P { " +
            "public static void Main() { } } }");

        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(typeof(SuppliedReferenceSet).Assembly.Location);
        startInfo.ArgumentList.Add("build");
        startInfo.ArgumentList.Add("--compile-items");
        startInfo.ArgumentList.Add(source);
        startInfo.ArgumentList.Add("--output-dir");
        startInfo.ArgumentList.Add(Path.Combine(root, "out"));
        startInfo.ArgumentList.Add("--references");
        foreach (var reference in references)
            startInfo.ArgumentList.Add(reference);

        using var process = Process.Start(startInfo)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // Giving up on the wait does not stop the child, which would keep running
            // after the test has failed.
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new BuildResult(
            process.ExitCode,
            await stdout,
            await stderr);
    }

    /// <summary>
    /// The exit code and captured output of one <c>ilgpuc build</c> run.
    /// </summary>
    private sealed record BuildResult(int ExitCode, string StdOut, string StdErr);
}

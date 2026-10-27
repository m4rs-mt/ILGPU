// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HipccCompilerTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Compilers;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that the shared precompiled header build of <see cref="HipccCompiler"/>
/// neither blocks a cancelled compilation nor every compilation after a hanging
/// compiler, using a fake <c>hipcc</c> script whose precompiled header build hangs.
/// </summary>
public sealed class HipccCompilerTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        $"hipcc-tests-{Guid.NewGuid():N}");

    public HipccCompilerTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup
        }
    }

    /// <summary>
    /// Writes a fake <c>hipcc</c> that hangs when building a precompiled header and
    /// writes its output file otherwise.
    /// </summary>
    private string CreateHangingHipcc()
    {
        var path = Path.Combine(_directory, "hipcc");
        File.WriteAllText(
            path,
            "#!/bin/sh\n" +
            "case \"$*\" in *emit-pch*) exec sleep 60;; esac\n" +
            "while [ $# -gt 0 ]; do\n" +
            "  if [ \"$1\" = -o ]; then echo fake > \"$2\"; fi\n" +
            "  shift\n" +
            "done\n");
        if (OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException();
        File.SetUnixFileMode(
            path,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    // Flags are unique per test: precompiled headers are shared by flags
    private static CompileRequest CreateRequest(string flags) =>
        new()
        {
            SourceCode = "#include <hip/hip_runtime.h>\nvoid f() {}\n",
            Target = CompilationTarget.Hip,
            ExtraFlags = flags,
        };

    [SkippableFact]
    public async Task CancelledCompilationDoesNotWaitForPrecompiledHeader()
    {
        Skip.If(OperatingSystem.IsWindows(), "Uses a shell script as compiler");
        var compiler = new HipccCompiler(
            CreateHangingHipcc(),
            TimeSpan.FromMinutes(5));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => compiler.CompileAsync(CreateRequest("-O1"), cts.Token));

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(30),
            $"Cancellation took {stopwatch.Elapsed}");
    }

    [SkippableFact]
    public async Task HangingPrecompiledHeaderFallsBackToPlainCompilation()
    {
        Skip.If(OperatingSystem.IsWindows(), "Uses a shell script as compiler");
        var compiler = new HipccCompiler(
            CreateHangingHipcc(),
            TimeSpan.FromMilliseconds(500));

        var stopwatch = Stopwatch.StartNew();
        var first = await compiler.CompileAsync(
            CreateRequest("-O2"),
            CancellationToken.None);
        var second = await compiler.CompileAsync(
            CreateRequest("-O2"),
            CancellationToken.None);

        Assert.True(first.Success, first.StdErr);
        Assert.True(second.Success, second.StdErr);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(30),
            $"Compilation took {stopwatch.Elapsed}");
    }
}

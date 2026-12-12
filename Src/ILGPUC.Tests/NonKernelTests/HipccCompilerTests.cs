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
using System.Linq;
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

    /// <summary>
    /// Writes a fake <c>hipcc</c> that logs the arguments of every call, hangs once
    /// in the first precompiled header build if <paramref name="hangFirstBuild"/> is
    /// set, rejects <c>-include-pch</c> like a mismatching header if
    /// <paramref name="rejectPch"/> is set and writes its output file otherwise.
    /// </summary>
    private string CreateLoggingHipcc(
        bool hangFirstBuild = false,
        bool rejectPch = false,
        bool hangCompilation = false)
    {
        var path = Path.Combine(_directory, "hipcc");
        var log = Path.Combine(_directory, "calls.log");
        var marker = Path.Combine(_directory, "hung.marker");
        var pids = Path.Combine(_directory, "pids.txt");
        File.WriteAllText(
            path,
            "#!/bin/sh\n" +
            $"echo \"$*\" >> \"{log}\"\n" +
            (hangFirstBuild
                ? $"case \"$*\" in *emit-pch*) if [ ! -e \"{marker}\" ]; then " +
                  $"touch \"{marker}\"; exec sleep 60; fi;; esac\n"
                : string.Empty) +
            (rejectPch
                ? "case \"$*\" in *-include-pch*) " +
                  "echo \"error: AST file was compiled with another target\" >&2; " +
                  "exit 1;; esac\n"
                : string.Empty) +
            (hangCompilation
                ? "case \"$*\" in *emit-pch*) ;; *) " +
                  $"sleep 60 & echo $$ $! > \"{pids}\"; wait;; esac\n"
                : string.Empty) +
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

    private string[] ReadCalls()
    {
        var log = Path.Combine(_directory, "calls.log");
        return File.Exists(log) ? File.ReadAllLines(log) : [];
    }

    // An allowed flag (the offload architecture, whose number is unique per call)
    private static string UniqueFlags() =>
        $"--offload-arch=gfx9{Random.Shared.Next(100000, 999999)}";

    /// <summary>
    /// The leading <c>#include</c> lines are the precompiled part: blank lines and
    /// line comments are skipped, other includes and any other line end it.
    /// </summary>
    [Theory]
    [InlineData(
        "#include <a.h>\n#include <b.h>\nint x;\n",
        "#include <a.h>\n#include <b.h>\n")]
    [InlineData(
        "// c\n\n#include <a.h>\n// d\n#include <b.h>\n",
        "#include <a.h>\n#include <b.h>\n")]
    [InlineData("#include <a.h>\nint x;\n#include <b.h>\n", "#include <a.h>\n")]
    [InlineData("#include \"a.h\"\n#include <b.h>\n", "")]
    [InlineData("#define X 1\n#include <a.h>\n", "")]
    [InlineData("int x;\n", "")]
    public void GetLeadingIncludes_ReturnsTheLeadingAngleIncludes(
        string source,
        string expected) =>
        Assert.Equal(expected, HipccCompiler.GetLeadingIncludes(source));

    /// <summary>
    /// Precompiled headers are shared by the compiler, the flags and the headers:
    /// the same flags build one header, other flags build another.
    /// </summary>
    [SkippableFact]
    public async Task PrecompiledHeaderIsSharedByFlags()
    {
        Skip.If(OperatingSystem.IsWindows(), "Uses a shell script as compiler");
        var compiler = new HipccCompiler(CreateLoggingHipcc());
        var flags = UniqueFlags();

        foreach (var f in new[] { flags, flags, flags + " -O3" })
            Assert.True((await compiler.CompileAsync(CreateRequest(f), default)).Success);

        var calls = ReadCalls();
        Assert.Equal(2, calls.Count(c => c.Contains("emit-pch")));
        Assert.Equal(3, calls.Count(c => c.Contains("-include-pch")));
    }

    /// <summary>
    /// A compiler that rejects the precompiled header, such as one built for
    /// another target, is called again without it.
    /// </summary>
    [SkippableFact]
    public async Task RejectedPrecompiledHeaderIsRetriedWithoutIt()
    {
        Skip.If(OperatingSystem.IsWindows(), "Uses a shell script as compiler");
        var compiler = new HipccCompiler(CreateLoggingHipcc(rejectPch: true));

        var result = await compiler.CompileAsync(CreateRequest(UniqueFlags()), default);

        Assert.True(result.Success, result.StdErr);
        var calls = ReadCalls().Where(c => !c.Contains("emit-pch")).ToArray();
        Assert.Equal(2, calls.Length);
        Assert.Contains("-include-pch", calls[0]);
        Assert.DoesNotContain("-include-pch", calls[1]);
    }

    /// <summary>
    /// A build that timed out is not cached for the rest of the process: the next
    /// compilation builds the precompiled header again and uses it.
    /// </summary>
    [SkippableFact]
    public async Task TimedOutPrecompiledHeaderIsBuiltAgain()
    {
        Skip.If(OperatingSystem.IsWindows(), "Uses a shell script as compiler");
        var compiler = new HipccCompiler(
            CreateLoggingHipcc(hangFirstBuild: true),
            TimeSpan.FromMilliseconds(500));
        var flags = UniqueFlags();

        var first = await compiler.CompileAsync(CreateRequest(flags), default);
        var second = await compiler.CompileAsync(CreateRequest(flags), default);

        Assert.True(first.Success, first.StdErr);
        Assert.True(second.Success, second.StdErr);
        var calls = ReadCalls();
        Assert.Equal(2, calls.Count(c => c.Contains("emit-pch")));
        Assert.Single(calls, c => c.Contains("-include-pch"));
    }

    /// <summary>
    /// The precompiled headers of a process are bounded: the oldest one and its
    /// file are deleted when another one is added.
    /// </summary>
    [SkippableFact]
    public async Task PrecompiledHeadersAreBounded()
    {
        Skip.If(OperatingSystem.IsWindows(), "Uses a shell script as compiler");
        var compiler = new HipccCompiler(CreateLoggingHipcc());
        var flags = UniqueFlags();

        for (int i = 0; i <= HipccCompiler.MaxPrecompiledHeaders; ++i)
        {
            var result = await compiler.CompileAsync(
                CreateRequest($"{flags}{i:x}"),
                default);
            Assert.True(result.Success, result.StdErr);
        }

        var outputs = ReadCalls()
            .Where(c => c.Contains("emit-pch"))
            .Select(c => c.Split(' ')[c.Split(' ').ToList().IndexOf("-o") + 1]
                .Trim('"'))
            .ToArray();
        Assert.Equal(HipccCompiler.MaxPrecompiledHeaders + 1, outputs.Length);
        Assert.False(File.Exists(outputs[0]), "the oldest header is deleted");
        Assert.False(File.Exists(Path.ChangeExtension(outputs[0], ".h")));
        Assert.True(File.Exists(outputs[^1]), "the newest header is kept");
    }

    /// <summary>
    /// Cancelling a compilation kills the whole process tree of the compiler: the
    /// compiler script and the process it started are gone shortly afterwards.
    /// </summary>
    [SkippableFact]
    public async Task CancelledCompilationKillsTheProcessTree()
    {
        Skip.If(OperatingSystem.IsWindows(), "Uses a shell script as compiler");
        var compiler = new HipccCompiler(CreateLoggingHipcc(hangCompilation: true));
        var pids = Path.Combine(_directory, "pids.txt");
        using var cts = new CancellationTokenSource();

        var compilation = compiler.CompileAsync(CreateRequest(UniqueFlags()), cts.Token);
        for (int i = 0; i < 200 && !(File.Exists(pids) &&
            File.ReadAllText(pids).Trim().Split(' ').Length == 2); ++i)
        {
            await Task.Delay(50);
        }
        var ids = File.ReadAllText(pids).Trim().Split(' ').Select(int.Parse).ToArray();
        Assert.True(ids.All(IsRunning), "the compiler and its child run");
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compilation);

        for (int i = 0; i < 100 && ids.Any(IsRunning); ++i)
            await Task.Delay(50);
        Assert.False(ids.Any(IsRunning), "the compiler and its child are gone");
    }

    private static bool IsRunning(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// One flag with a space and two flags have different keys of the precompiled
    /// header, as the compiler receives them as different arguments.
    /// </summary>
    [Fact]
    public void PrecompiledHeaderKey_DistinguishesFlagBoundaries()
    {
        const string Headers = "#include <hip/hip_runtime.h>\n";
        Assert.NotEqual(
            HipccCompiler.GetPrecompiledHeaderKey("hipcc", ["-Ia b"], Headers),
            HipccCompiler.GetPrecompiledHeaderKey("hipcc", ["-Ia", "b"], Headers));
    }

    /// <summary>
    /// The same compiler, flags and headers have the same key.
    /// </summary>
    [Fact]
    public void PrecompiledHeaderKey_IsStable()
    {
        const string Headers = "#include <hip/hip_runtime.h>\n";
        Assert.Equal(
            HipccCompiler.GetPrecompiledHeaderKey("hipcc", ["-O2", "-DA"], Headers),
            HipccCompiler.GetPrecompiledHeaderKey("hipcc", ["-O2", "-DA"], Headers));
        Assert.NotEqual(
            HipccCompiler.GetPrecompiledHeaderKey("hipcc", ["-O2"], Headers),
            HipccCompiler.GetPrecompiledHeaderKey("hipcc2", ["-O2"], Headers));
    }
}

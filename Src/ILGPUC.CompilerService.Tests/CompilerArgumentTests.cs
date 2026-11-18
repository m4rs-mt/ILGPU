// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompilerArgumentTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Compilers;

namespace ILGPUC.CompilerService.Tests;

/// <summary>
/// Pins that the extra flags, include paths and directives of a compile request reach
/// the native compilers as whole arguments, and that extra flags cannot close the
/// arguments they are embedded in (such as the <c>-options</c> string of
/// <c>ocloc</c>) and add arguments of their own.
/// </summary>
public sealed class CompilerArgumentTests
{
    /// <summary>
    /// A fact that runs only where a shell script can stand in for a compiler.
    /// </summary>
    private sealed class UnixFactAttribute : FactAttribute
    {
        public UnixFactAttribute()
        {
            if (OperatingSystem.IsWindows())
                Skip = "Uses a shell script as the compiler";
        }
    }

    /// <summary>
    /// A theory that runs only where a shell script can stand in for a compiler.
    /// </summary>
    private sealed class UnixTheoryAttribute : TheoryAttribute
    {
        public UnixTheoryAttribute()
        {
            if (OperatingSystem.IsWindows())
                Skip = "Uses a shell script as the compiler";
        }
    }

    /// <summary>
    /// A compiler executable that does not exist: rejected flags must fail before any
    /// process starts.
    /// </summary>
    private const string MissingCompiler = "/nonexistent/ilgpuc-test-compiler";

    /// <summary>
    /// The compilers that take extra flags.
    /// </summary>
    public static TheoryData<string> CompilerNames =>
        new() { "nvcc", "hipcc", "clang", "ocloc", "metal" };

    /// <summary>
    /// The compilers that take include paths and directives.
    /// </summary>
    public static TheoryData<string> CompilersWithIncludes =>
        new() { "nvcc", "hipcc", "clang", "metal" };

    /// <summary>
    /// Extra flags that would change the boundaries of the compiler arguments.
    /// </summary>
    private static readonly string[] BoundaryBreakingFlags =
    [
        "-cl-fast-relaxed-math\" -file \"/etc/hosts",
        "-DNAME=\"value\"",
        "-DNAME='value'",
        "-cl-fast-relaxed-math\\",
        "-Ddir=a\\ b",
        "-fa\0-fb",
        "-fa\u001b-fb",
    ];

    private static ICompiler CreateCompiler(string name, string path) => name switch
    {
        "nvcc" => new NvccCompiler(path),
        "hipcc" => new HipccCompiler(path),
        "clang" => new ClangOpenCLCompiler(path),
        "ocloc" => new OclocCompiler(path),
        "metal" => new MetalCompiler(path),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static CompilationTarget GetTarget(string name) => name switch
    {
        "nvcc" => CompilationTarget.Cuda,
        "hipcc" => CompilationTarget.Hip,
        "clang" => CompilationTarget.OpenCLAmd,
        "ocloc" => CompilationTarget.OpenCLIntel,
        "metal" => CompilationTarget.Metal,
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static CompileRequest CreateRequest(
        string compilerName,
        string? extraFlags,
        string[]? includePaths = null,
        string[]? directives = null) =>
        new()
        {
            // No leading #include lines, so that hipcc builds no precompiled header
            SourceCode = "kernel",
            Target = GetTarget(compilerName),
            ExtraFlags = extraFlags,
            IncludePaths = includePaths,
            CompilerDirectives = directives,
        };

    /// <summary>
    /// Runs the compiler with a shell script in place of its executable, which prints
    /// its arguments, and returns them.
    /// </summary>
    private static async Task<string[]> GetArgumentsAsync(
        string compilerName,
        CompileRequest request)
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            $"ilgpuc-args-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var script = Path.Combine(directory, "compiler");
            await File.WriteAllTextAsync(
                script,
                "#!/bin/sh\nprintf '%s\\0' \"$@\"\nexit 1\n");
            // The Unix facts and theories skip on Windows
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    script,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.UserExecute);
            }

            var compiler = CreateCompiler(compilerName, script);
            var result = await compiler.CompileAsync(request, CancellationToken.None);
            Assert.False(result.Success);
            Assert.Equal(1, result.ExitCode);
            return result.StdOut!.Split('\0')[..^1];
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Extra flags with quotes, backslashes or control characters are rejected before
    /// the compiler starts, since they could close the argument they are embedded in
    /// or join it with the next one.
    /// </summary>
    [Theory]
    [MemberData(nameof(CompilerNames))]
    public async Task Flags_WithQuotesOrEscapes_AreRejected(string compilerName)
    {
        var compiler = CreateCompiler(compilerName, MissingCompiler);
        foreach (var flags in BoundaryBreakingFlags)
        {
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                () => compiler.CompileAsync(
                    CreateRequest(compilerName, flags),
                    CancellationToken.None));
            Assert.Contains("disallowed", exception.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The shell metacharacters stay rejected.
    /// </summary>
    [Theory]
    [MemberData(nameof(CompilerNames))]
    public async Task Flags_WithShellMetacharacters_AreRejected(string compilerName)
    {
        var compiler = CreateCompiler(compilerName, MissingCompiler);
        foreach (var flags in new[] { "-fa; rm -rf /", "-fa | cat", "$(id)", "-fa>x" })
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => compiler.CompileAsync(
                    CreateRequest(compilerName, flags),
                    CancellationToken.None));
        }
    }

    /// <summary>
    /// Every extra flag, separated by any whitespace, reaches the compiler as one
    /// argument of its own, and the input file as one argument.
    /// </summary>
    [UnixTheory]
    [MemberData(nameof(CompilerNames))]
    public async Task Flags_AreSeparateArguments(string compilerName)
    {
        var args = await GetArgumentsAsync(
            compilerName,
            CreateRequest(compilerName, "  -fa   -fb=1,2\t-fc\n"));

        if (compilerName == "ocloc")
        {
            // ocloc takes the OpenCL build options as one argument
            int options = Array.IndexOf(args, "-options");
            Assert.True(options >= 0);
            Assert.Equal("-cl-std=CL2.0 -fa -fb=1,2 -fc", args[options + 1]);
        }
        else
        {
            int first = Array.IndexOf(args, "-fa");
            Assert.True(first >= 0, string.Join(" | ", args));
            Assert.Equal(new[] { "-fa", "-fb=1,2", "-fc" }, args[first..(first + 3)]);
        }
        Assert.Single(args, arg => Path.GetFileNameWithoutExtension(arg) == "input");
        Assert.DoesNotContain(args, arg => arg.Length < 1 || arg.Trim() != arg);
    }

    /// <summary>
    /// Without extra flags, ocloc gets exactly its fixed arguments.
    /// </summary>
    [UnixFact]
    public async Task Ocloc_WithoutFlags_GetsFixedArguments()
    {
        var args = await GetArgumentsAsync("ocloc", CreateRequest("ocloc", null));

        Assert.Equal(10, args.Length);
        Assert.Equal(new[] { "compile", "-file" }, args[..2]);
        Assert.Equal("input.cl", Path.GetFileName(args[2]));
        Assert.Equal(
            new[]
            {
                "-spv_only", "-device", "pvc", "-options", "-cl-std=CL2.0", "-out_dir",
            },
            args[3..9]);
        Assert.Equal(Path.GetDirectoryName(args[2]), args[9]);
    }

    /// <summary>
    /// Include paths and directives with spaces reach the compiler as one argument
    /// each.
    /// </summary>
    [UnixTheory]
    [MemberData(nameof(CompilersWithIncludes))]
    public async Task IncludesAndDirectives_AreSingleArguments(string compilerName)
    {
        var args = await GetArgumentsAsync(
            compilerName,
            CreateRequest(
                compilerName,
                "-fa",
                includePaths: ["/include dir/a"],
                directives: ["NAME=a b"]));

        Assert.Contains("-I/include dir/a", args);
        Assert.Contains("-DNAME=a b", args);
    }

    /// <summary>
    /// Include paths and directives reach the compiler unchanged, with their quotes
    /// and backslashes (such as those of a Windows path).
    /// </summary>
    [UnixTheory]
    [MemberData(nameof(CompilersWithIncludes))]
    public async Task IncludesAndDirectives_KeepQuotesAndBackslashes(
        string compilerName)
    {
        var args = await GetArgumentsAsync(
            compilerName,
            CreateRequest(
                compilerName,
                "-fa",
                includePaths: ["C:\\inc\\\"quoted\""],
                directives: ["NAME=\"a\\b\""]));

        Assert.Contains("-IC:\\inc\\\"quoted\"", args);
        Assert.Contains("-DNAME=\"a\\b\"", args);
    }

    /// <summary>
    /// Include paths and directives with control characters are rejected before the
    /// compiler starts.
    /// </summary>
    [Theory]
    [MemberData(nameof(CompilersWithIncludes))]
    public async Task IncludesAndDirectives_WithControlCharacters_AreRejected(
        string compilerName)
    {
        var compiler = CreateCompiler(compilerName, MissingCompiler);
        foreach (var value in new[] { "a\nb", "a\0b", "a\u001bb" })
        {
            var includeException = await Assert.ThrowsAsync<ArgumentException>(
                () => compiler.CompileAsync(
                    CreateRequest(compilerName, null, includePaths: [value]),
                    CancellationToken.None));
            Assert.Contains(
                "disallowed",
                includeException.Message,
                StringComparison.Ordinal);
            await Assert.ThrowsAsync<ArgumentException>(
                () => compiler.CompileAsync(
                    CreateRequest(compilerName, null, directives: [value]),
                    CancellationToken.None));
        }
    }
}

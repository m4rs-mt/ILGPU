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
/// <c>ocloc</c>) and add arguments of their own, and that the compilers reject the
/// extra flags that are not allowed for their target before they start.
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

    /// <summary>
    /// Flags that write or read files, load code or change the input, output or
    /// target of a native compiler, and malformed values of allowed flags. None is
    /// allowed for any target.
    /// </summary>
    internal static readonly string[] DisallowedFlags =
    [
        // Output files and directories
        "-o", "/tmp/x", "-o/tmp/x", "--output-file=/tmp/x", "-odir",
        "--output-directory", "-out_dir", "-MD", "-MF/tmp/x", "-save-temps",
        "-save-temps=obj", "--keep", "--keep-dir=/tmp", "-ftime-trace=/tmp/x",
        "--dependency-output=/tmp/x",
        // Input files and search paths
        "-include", "--include=/etc/hosts", "-include-pch", "-I/etc", "-isystem/etc",
        "--include-path=/etc", "-file", "@/etc/hosts", "-x", "-xc", "--input-file",
        "-imacros", "--sysroot=/", "-resource-dir=/tmp",
        // Loading code and passing arguments to other tools
        "-fplugin=/tmp/x.so", "-fpass-plugin=/tmp/x.so", "-Xclang", "-load",
        "-Xlinker", "-Wl,-rpath,/tmp", "--compiler-bindir=/tmp", "-ccbin",
        "-Xcompiler", "--linker-options=x", "-mllvm", "-B/tmp",
        // Other compilers' flags, targets and languages
        "-target", "--target=x86_64-linux-gnu", "-cl-std=CL3.0", "-std=c++17",
        "-device", "-spv_only", "-emit-llvm", "-c", "-E", "-v", "--help",
        // Malformed values of allowed flags
        "-O4", "-Ofast", "-Os", "-O٣", "-O", "-ffp-contract=", "-ffp-contract=fast2",
        "--fmad=1", "--use_fast_math=true", "--offload-arch=gfx1100/x",
        "--offload-arch=gfx1100,gfx90a", "--offload-arch=../gfx1100", "--offload-arch=",
        "-gencode=arch=compute_80,code=compute_80,-o",
        "-gencode=arch=compute_80,code=[compute_80,sm_80]", "-arch=sm_٨٠",
        "-arch=sm_80/x", "-cl-fast-relaxed-math=1", "-cl-intel-greater-than-4GB-buffer",
        "-ffast-math-x", "-fwrapv=1", "-SS", "-s",
    ];

    /// <summary>
    /// Three flags of each compiler that ILGPU's backends emit.
    /// </summary>
    private static string[] GetAllowedFlags(string compilerName) => compilerName switch
    {
        "nvcc" =>
        [
            "-gencode=arch=compute_80,code=compute_80", "--use_fast_math", "--fmad=false",
        ],
        "hipcc" =>
        [
            "--offload-arch=gfx90a:sramecc+:xnack-", "-ffast-math", "-ffp-contract=off",
        ],
        "clang" => ["-cl-fast-relaxed-math", "-cl-denorms-are-zero", "-O3"],
        "ocloc" =>
        [
            "-cl-fast-relaxed-math", "-cl-denorms-are-zero", "-cl-fast-relaxed-math",
        ],
        "metal" => ["-fno-fast-math", "-ffp-contract=off", "-O3"],
        _ => throw new ArgumentOutOfRangeException(nameof(compilerName)),
    };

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
        var flags = GetAllowedFlags(compilerName);
        var args = await GetArgumentsAsync(
            compilerName,
            CreateRequest(compilerName, $"  {flags[0]}   {flags[1]}\t{flags[2]}\n"));

        if (compilerName == "ocloc")
        {
            // ocloc takes the OpenCL build options as one argument
            int options = Array.IndexOf(args, "-options");
            Assert.True(options >= 0);
            Assert.Equal(
                $"-cl-std=CL2.0 {string.Join(' ', flags)}",
                args[options + 1]);
        }
        else
        {
            int first = Array.IndexOf(args, flags[0]);
            Assert.True(first >= 0, string.Join(" | ", args));
            Assert.Equal(flags, args[first..(first + 3)]);
        }
        Assert.Single(args, arg => Path.GetFileNameWithoutExtension(arg) == "input");
        Assert.DoesNotContain(args, arg => arg.Length < 1 || arg.Trim() != arg);
    }

    /// <summary>
    /// Flags that are not allowed for the target of the compiler, such as flags that
    /// write or read files or load plugins, are rejected before the compiler starts.
    /// </summary>
    [Theory]
    [MemberData(nameof(CompilerNames))]
    public async Task DisallowedFlags_AreRejected(string compilerName)
    {
        var compiler = CreateCompiler(compilerName, MissingCompiler);
        foreach (var flag in DisallowedFlags)
        {
            var flags = $"{GetAllowedFlags(compilerName)[0]} {flag}";
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                () => compiler.CompileAsync(
                    CreateRequest(compilerName, flags),
                    CancellationToken.None));
            Assert.StartsWith(
                $"Compiler flag '{flag}' is not allowed for target " +
                $"{GetTarget(compilerName)}. Allowed flags: ",
                exception.Message,
                StringComparison.Ordinal);
        }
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
                null,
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
                null,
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

    /// <summary>
    /// The compiler manager reports rejected flags as a failed result with the
    /// reason, like the compiler service does, and not as an exception.
    /// </summary>
    [Theory]
    [MemberData(nameof(CompilerNames))]
    public async Task Manager_ReportsRejectedFlagsAsFailedResult(string compilerName)
    {
        var compiler = new AvailableCompiler(
            CreateCompiler(compilerName, MissingCompiler));
        var manager = new CompilerManager([compiler]);

        var result = await manager.CompileAsync(
            CreateRequest(compilerName, "-o /tmp/x"),
            CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(-1, result.ExitCode);
        Assert.Contains("is not allowed for target", result.StdErr);
    }

    /// <summary>
    /// Presents a compiler as available, so that the manager passes it the request.
    /// </summary>
    private sealed class AvailableCompiler(ICompiler inner) : ICompiler
    {
        public CompilationTarget Target => inner.Target;

        public bool IsAvailable => true;

        public Task<CompilationResult> CompileAsync(
            CompileRequest request,
            CancellationToken ct) => inner.CompileAsync(request, ct);

        public Task<string?> GetVersionAsync(CancellationToken ct) =>
            inner.GetVersionAsync(ct);
    }
}

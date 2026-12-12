// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HipccCompiler.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace ILGPUC.Compilers;

/// <summary>
/// Compiler wrapper for AMD HIP, invoking <c>hipcc</c> to produce an object file from
/// HIP source code.
/// </summary>
/// <remarks>
/// Parsing the HIP headers dominates the compile time of a kernel, so the leading
/// <c>#include</c> lines of a source are precompiled once per process and set of
/// flags and passed to every compilation using them with <c>-include-pch</c>.
/// </remarks>
public sealed class HipccCompiler : CompilerBase
{
    private const string DefaultPath = "/opt/rocm/bin/hipcc";

    /// <summary>
    /// The default time limit of building a precompiled header.
    /// </summary>
    private static readonly TimeSpan DefaultPrecompiledHeaderTimeout =
        TimeSpan.FromMinutes(2);

    private readonly TimeSpan _precompiledHeaderTimeout;

    /// <summary>
    /// The maximum number of precompiled headers of this process. The oldest one is
    /// deleted when another one is added, as a long-running compiler service sees
    /// any number of flag sets.
    /// </summary>
    internal const int MaxPrecompiledHeaders = 16;

    /// <summary>
    /// The precompiled headers of this process by compiler, flags and headers. A task
    /// result of <see langword="null"/> marks headers that could not be precompiled,
    /// except if the build timed out: that entry is removed, so that a later
    /// compilation tries again.
    /// </summary>
    private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>>
        s_precompiledHeaders = new();

    /// <summary>
    /// The keys of <see cref="s_precompiledHeaders"/> from the oldest to the newest,
    /// guarded by <see cref="s_precompiledHeaderLock"/>.
    /// </summary>
    private static readonly List<string> s_precompiledHeaderOrder = [];

    private static readonly object s_precompiledHeaderLock = new();

    /// <summary>
    /// The directory holding the precompiled headers of this process, deleted when
    /// the process exits.
    /// </summary>
    private static readonly Lazy<string> s_precompiledHeaderDirectory =
        new(CreatePrecompiledHeaderDirectory);

    /// <summary>
    /// Initializes a new <see cref="HipccCompiler"/> with a custom executable path.
    /// </summary>
    /// <param name="hipccPath">The absolute path to the <c>hipcc</c> executable.</param>
    /// <param name="precompiledHeaderTimeout">
    /// The time limit of building a precompiled header, after which compilations
    /// continue without it, or <see langword="null"/> for the default of two minutes.
    /// The limit applies to the builds that this instance starts: precompiled headers
    /// are shared by all instances of the process, and a build that another instance
    /// started keeps the limit of that instance.
    /// </param>
    public HipccCompiler(
        string hipccPath = DefaultPath,
        TimeSpan? precompiledHeaderTimeout = null)
        : base(hipccPath)
    {
        _precompiledHeaderTimeout =
            precompiledHeaderTimeout ?? DefaultPrecompiledHeaderTimeout;
    }

    /// <inheritdoc/>
    public override CompilationTarget Target => CompilationTarget.Hip;

    /// <summary>
    /// Compiles the HIP source code in <paramref name="request"/> to an object file and
    /// returns the base-64-encoded output on success.
    /// </summary>
    /// <param name="request">
    /// The compilation request containing source and options.
    /// </param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>A <see cref="CompilationResult"/> describing the outcome.</returns>
    public override async Task<CompilationResult> CompileAsync(
        CompileRequest request,
        CancellationToken ct)
    {
        var tempDir = CreateTempDirectory();
        try
        {
            var inputFile = Path.Combine(tempDir, "input.hip");
            await File.WriteAllTextAsync(inputFile, request.SourceCode, ct)
                .ConfigureAwait(false);

            // --genco emits a device code object that hipModuleLoadData can
            // load directly; "-c" would produce a host object with the device
            // code embedded, which the module loader rejects. The target GPU
            // architecture (--offload-arch) is passed via ExtraFlags.
            var outputFile = Path.Combine(tempDir, "output.hsaco");
            var optFlag = $"-O{(int)request.OptimizationLevel}";
            var includes = BuildIncludeArgs(request);
            var directives = BuildDirectiveArgs(request);
            var extraFlags = SanitizeCompilerFlags(request.ExtraFlags);
            string[] flags = [optFlag, .. extraFlags, .. includes, .. directives];
            string[] args = ["--genco", "-o", outputFile, inputFile, .. flags];

            var precompiledHeader = await GetPrecompiledHeaderAsync(
                request.SourceCode,
                flags,
                ct).ConfigureAwait(false);
            var (exitCode, stdout, stderr) = await RunProcessAsync(
                ExecutablePath,
                precompiledHeader is null
                    ? args
                    : [.. args, "-include-pch", precompiledHeader],
                tempDir,
                ct).ConfigureAwait(false);

            // Compile without the precompiled header if hipcc rejects it
            if (exitCode != 0 && precompiledHeader is not null &&
                IsPrecompiledHeaderError(stderr))
            {
                (exitCode, stdout, stderr) = await RunProcessAsync(
                    ExecutablePath,
                    args,
                    tempDir,
                    ct).ConfigureAwait(false);
            }

            if (exitCode != 0)
            {
                return new CompilationResult
                {
                    Success = false,
                    StdOut = stdout,
                    StdErr = stderr,
                    ExitCode = exitCode,
                    Target = CompilationTarget.Hip,
                    OutputType = request.OutputType,
                };
            }

            var output = Base64EncodeFile(outputFile);

            return new CompilationResult
            {
                Success = true,
                Output = output,
                StdOut = stdout,
                StdErr = stderr,
                ExitCode = exitCode,
                Target = CompilationTarget.Hip,
                OutputType = request.OutputType,
            };
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    /// <summary>
    /// Returns the precompiled header of the leading <c>#include</c> lines of
    /// <paramref name="sourceCode"/> for the given flags, building it on first use, or
    /// <see langword="null"/> if the source has no such lines or they could not be
    /// precompiled.
    /// </summary>
    /// <param name="sourceCode">The HIP source to compile.</param>
    /// <param name="flags">The optimization, target and preprocessor flags.</param>
    /// <param name="ct">
    /// A token to stop waiting for the build, which continues for other compilations.
    /// </param>
    private async Task<string?> GetPrecompiledHeaderAsync(
        string sourceCode,
        string[] flags,
        CancellationToken ct)
    {
        var headers = GetLeadingIncludes(sourceCode);
        if (headers.Length < 1)
            return null;

        var key = GetPrecompiledHeaderKey(ExecutablePath, flags, headers);
        Lazy<Task<string?>> entry;
        lock (s_precompiledHeaderLock)
        {
            if (!s_precompiledHeaders.TryGetValue(key, out entry!))
            {
                entry = new Lazy<Task<string?>>(() => BuildPrecompiledHeaderAsync(
                    key,
                    headers,
                    flags));
                s_precompiledHeaders[key] = entry;
                s_precompiledHeaderOrder.Add(key);
                EvictOldestPrecompiledHeaders();
            }
        }
        return await entry.Value.WaitAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes the oldest precompiled headers above <see cref="MaxPrecompiledHeaders"/>
    /// and deletes their files. A build that is still running leaves its file to the
    /// deletion of the directory when the process exits.
    /// </summary>
    private static void EvictOldestPrecompiledHeaders()
    {
        while (s_precompiledHeaderOrder.Count > MaxPrecompiledHeaders)
        {
            var oldest = s_precompiledHeaderOrder[0];
            s_precompiledHeaderOrder.RemoveAt(0);
            if (!s_precompiledHeaders.TryRemove(oldest, out var entry) ||
                !entry.IsValueCreated ||
                !entry.Value.IsCompletedSuccessfully ||
                entry.Value.Result is not { } file)
            {
                continue;
            }
            try
            {
                File.Delete(file);
                File.Delete(Path.ChangeExtension(file, ".h"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Best-effort cleanup: the directory is deleted at process exit
            }
        }
    }

    /// <summary>
    /// Removes a precompiled header whose build timed out, so that the next
    /// compilation builds it again.
    /// </summary>
    /// <param name="key">The key of the precompiled header.</param>
    private static void RemovePrecompiledHeader(string key)
    {
        lock (s_precompiledHeaderLock)
        {
            s_precompiledHeaders.TryRemove(key, out _);
            s_precompiledHeaderOrder.Remove(key);
        }
    }

    /// <summary>
    /// Reports a precompiled header that could not be built on the error output:
    /// compilations continue without it, and the reason is otherwise invisible.
    /// </summary>
    /// <param name="reason">The reason.</param>
    private static void ReportPrecompiledHeaderFailure(string reason) =>
        Console.Error.WriteLine(
            $"hipcc: the HIP headers were not precompiled, compilations continue " +
            $"without a precompiled header: {reason}");

    /// <summary>
    /// Returns the key that identifies the precompiled header of the given compiler,
    /// flags and headers. The flags are joined with a null character, which no flag
    /// contains, so that the flags <c>-Ia b</c> and <c>-Ia</c>, <c>b</c> differ.
    /// </summary>
    /// <param name="executablePath">The path of the compiler.</param>
    /// <param name="flags">The optimization, target and preprocessor flags.</param>
    /// <param name="headers">The <c>#include</c> lines to precompile.</param>
    internal static string GetPrecompiledHeaderKey(
        string executablePath,
        string[] flags,
        string headers) =>
        $"{executablePath}\n{string.Join('\0', flags)}\n{headers}";

    /// <summary>
    /// Precompiles <paramref name="headers"/> with the given flags. The build is not
    /// bound to a request, since every later compilation with the same flags shares
    /// it, but it is limited in time so that a hanging compiler cannot block them: the
    /// result is then <see langword="null"/> and they compile without the header. A
    /// failure is reported once on the error output and stays cached, a timeout is
    /// reported and removed from the cache so that a later compilation tries again.
    /// </summary>
    /// <param name="key">The key identifying the compiler, flags and headers.</param>
    /// <param name="headers">The <c>#include</c> lines to precompile.</param>
    /// <param name="flags">The optimization, target and preprocessor flags.</param>
    /// <returns>The path of the precompiled header, or <see langword="null"/>.</returns>
    private async Task<string?> BuildPrecompiledHeaderAsync(
        string key,
        string headers,
        string[] flags)
    {
        using var timeout = new CancellationTokenSource(_precompiledHeaderTimeout);
        try
        {
            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
            var directory = s_precompiledHeaderDirectory.Value;
            var headerFile = Path.Combine(directory, $"{name}.h");
            var outputFile = Path.Combine(directory, $"{name}.pch");
            await File.WriteAllTextAsync(headerFile, headers).ConfigureAwait(false);

            // -S stops hipcc after the device compiler, which then writes the
            // precompiled header instead of handing an object to the linker.
            var (exitCode, _, stderr) = await RunProcessAsync(
                ExecutablePath,
                [
                    "--genco", "-x", "hip", "-S", "-Xclang", "-emit-pch",
                    "-o", outputFile, headerFile, .. flags,
                ],
                directory,
                timeout.Token).ConfigureAwait(false);
            if (exitCode == 0 && File.Exists(outputFile))
                return outputFile;

            ReportPrecompiledHeaderFailure(
                $"hipcc exited with code {exitCode}: {FirstLine(stderr)}");
            return null;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            ReportPrecompiledHeaderFailure(
                $"hipcc did not finish within {_precompiledHeaderTimeout}, the " +
                "next compilation tries again");
            RemovePrecompiledHeader(key);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            ReportPrecompiledHeaderFailure(e.Message);
            return null;
        }
    }

    /// <summary>
    /// Returns the first non-empty line of <paramref name="text"/>, or an empty string.
    /// </summary>
    /// <param name="text">The text.</param>
    private static string FirstLine(string text)
    {
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            var trimmed = line.Trim();
            if (!trimmed.IsEmpty)
                return trimmed.ToString();
        }
        return string.Empty;
    }

    /// <summary>
    /// Returns the <c>#include &lt;...&gt;</c> lines at the start of
    /// <paramref name="sourceCode"/>, skipping blank lines and line comments, or an
    /// empty string.
    /// </summary>
    /// <param name="sourceCode">The HIP source to compile.</param>
    internal static string GetLeadingIncludes(string sourceCode)
    {
        var builder = new StringBuilder();
        foreach (var line in sourceCode.AsSpan().EnumerateLines())
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("#include <", StringComparison.Ordinal) &&
                trimmed.EndsWith(">", StringComparison.Ordinal))
            {
                builder.Append(trimmed).Append('\n');
            }
            else if (!trimmed.IsEmpty &&
                !trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                break;
            }
        }
        return builder.ToString();
    }

    /// <summary>
    /// Returns true if <paramref name="stderr"/> reports a precompiled header that
    /// does not match the compilation, such as a different target or macro set.
    /// </summary>
    /// <param name="stderr">The error output of hipcc.</param>
    private static bool IsPrecompiledHeaderError(string stderr) =>
        stderr.Contains("AST file", StringComparison.Ordinal) ||
        stderr.Contains("PCH file", StringComparison.Ordinal);

    /// <summary>
    /// Creates the directory for the precompiled headers of this process and deletes
    /// it when the process exits.
    /// </summary>
    private static string CreatePrecompiledHeaderDirectory()
    {
        var directory = CreateTempDirectory();
        AppDomain.CurrentDomain.ProcessExit +=
            (_, _) => CleanupTempDirectory(directory);
        return directory;
    }
}

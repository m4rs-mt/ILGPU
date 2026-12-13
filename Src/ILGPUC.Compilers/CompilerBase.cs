// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompilerBase.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using System.Diagnostics;

namespace ILGPUC.Compilers;

/// <summary>
/// Abstract base class for all GPU compiler wrappers. Provides shared helpers for
/// launching compiler processes, managing temporary directories, encoding output
/// files, and sanitizing user-supplied arguments.
/// </summary>
public abstract partial class CompilerBase : ICompiler
{
    private readonly string _executablePath;
    private readonly Lazy<bool> _isAvailable;
    private ToolchainComponent[]? _toolchainComponents;

    /// <summary>
    /// Initializes a new instance of <see cref="CompilerBase"/> with the given
    /// compiler executable path.
    /// </summary>
    /// <param name="executablePath">
    /// The absolute path to the compiler executable
    /// (e.g. <c>/usr/local/cuda/bin/nvcc</c>).
    /// </param>
    protected CompilerBase(string executablePath)
    {
        _executablePath = executablePath;
        _isAvailable = new Lazy<bool>(() => CheckAvailability());
    }

    /// <inheritdoc/>
    public abstract CompilationTarget Target { get; }

    /// <inheritdoc/>
    public bool IsAvailable => _isAvailable.Value;

    /// <inheritdoc/>
    public abstract Task<CompilationResult> CompileAsync(
        CompileRequest request,
        CancellationToken ct);

    /// <summary>
    /// Returns the first line of the compiler's <c>--version</c> output, or
    /// <c>null</c> if the compiler is unavailable or the invocation fails.
    /// </summary>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// A short version string (e.g. <c>"nvcc: NVIDIA (R) Cuda compiler driver …"</c>),
    /// or <c>null</c>.
    /// </returns>
    public virtual async Task<string?> GetVersionAsync(CancellationToken ct)
    {
        if (!IsAvailable)
            return null;

        try
        {
            var (_, stdout, _) = await RunProcessAsync(
                _executablePath,
                ["--version"],
                workingDirectory: null,
                ct).ConfigureAwait(false);
            return stdout.Trim().Split('\n')[0];
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Gets the per-component toolchain health status. Accessing this property forces
    /// the lazy availability check to run if it hasn't already.
    /// </summary>
    public ToolchainComponent[] ToolchainComponents
    {
        get
        {
            // Force the lazy init so _toolchainComponents is populated.
            _ = _isAvailable.Value;
            return _toolchainComponents ?? [];
        }
    }

    /// <summary>
    /// Gets the absolute path to the compiler executable.
    /// </summary>
    protected string ExecutablePath => _executablePath;

    /// <summary>
    /// Creates a failed <see cref="CompilationResult"/> with the given diagnostic output.
    /// </summary>
    protected CompilationResult Failure(
        string stdout, string stderr, int exitCode, OutputType outputType) =>
        new()
        {
            Success = false,
            StdOut = stdout,
            StdErr = stderr,
            ExitCode = exitCode,
            Target = Target,
            OutputType = outputType,
        };

    /// <summary>
    /// Launches an external process and captures its stdout and stderr.
    /// </summary>
    /// <param name="fileName">The executable to run.</param>
    /// <param name="arguments">
    /// The arguments to pass, each as one argument of the process: they are not
    /// joined into a command line that the process start would split again, so no
    /// space, quote or backslash in them can change the argument boundaries.
    /// </param>
    /// <param name="workingDirectory">
    /// The working directory for the process, or <c>null</c> to inherit the current one.
    /// </param>
    /// <param name="ct">A token to cancel the operation.</param>
    /// <returns>
    /// A tuple of (<paramref name="fileName"/>'s exit code, stdout text, stderr text).
    /// </returns>
    protected static async Task<(int exitCode, string stdout, string stderr)>
        RunProcessAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? workingDirectory,
        CancellationToken ct)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            process.StartInfo.ArgumentList.Add(argument);

        process.Start();

        var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = process.StandardError.ReadToEndAsync(ct);

        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Do not leave the cancelled compiler running
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception e) when (e is InvalidOperationException or
                System.ComponentModel.Win32Exception)
            {
                // The process has already exited
            }
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        return (process.ExitCode, stdout, stderr);
    }

    /// <summary>
    /// Creates a uniquely named temporary directory under the system temp path.
    /// </summary>
    /// <returns>The absolute path of the newly created directory.</returns>
    protected static string CreateTempDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"gpu-compilation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>
    /// Deletes a temporary directory on a best-effort basis; any exceptions are silently
    /// swallowed to avoid masking compilation errors.
    /// </summary>
    /// <param name="path">The absolute path of the directory to remove.</param>
    protected static void CleanupTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    /// <summary>
    /// Reads a file and returns its contents as a base-64-encoded string.
    /// </summary>
    /// <param name="filePath">The absolute path of the file to encode.</param>
    /// <returns>The base-64 representation of the file's raw bytes.</returns>
    protected static string Base64EncodeFile(string filePath)
    {
        var bytes = File.ReadAllBytes(filePath);
        return Convert.ToBase64String(bytes);
    }

    /// <summary>
    /// Builds the <c>-I</c> include-path arguments from the request.
    /// </summary>
    /// <param name="request">
    /// The compile request containing optional include paths.
    /// </param>
    /// <returns>
    /// One <c>-Ipath</c> argument per include path, or none.
    /// </returns>
    protected static IEnumerable<string> BuildIncludeArgs(CompileRequest request) =>
        request.IncludePaths?.Select(path => $"-I{ValidateArgument(path)}") ?? [];

    /// <summary>
    /// Builds the <c>-D</c> preprocessor-directive arguments from the request.
    /// </summary>
    /// <param name="request">
    /// The compile request containing optional compiler directives.
    /// </param>
    /// <returns>
    /// One <c>-Ddirective</c> argument per directive, or none.
    /// </returns>
    protected static IEnumerable<string> BuildDirectiveArgs(CompileRequest request) =>
        request.CompilerDirectives?.Select(
            directive => $"-D{ValidateArgument(directive)}") ?? [];

    /// <summary>
    /// Validates user-supplied compiler flags against the flags allowed for the
    /// target of this compiler (see <see cref="CompilerFlagPolicy"/>) and splits them
    /// at whitespace into one argument per flag. Flags have no quoting: quotes,
    /// backslashes, control characters and shell metacharacters are rejected, so that
    /// no flag can join two arguments or end the argument it is embedded in (such as
    /// the build options that <c>ocloc</c> takes as one argument and parses again).
    /// </summary>
    /// <param name="flags">The raw flags string from the compile request.</param>
    /// <returns>
    /// The flags, or none if <paramref name="flags"/> is <c>null</c> or whitespace.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="flags"/> contains disallowed characters or a flag
    /// that is not allowed for the target.
    /// </exception>
    protected string[] SanitizeCompilerFlags(string? flags) =>
        CompilerFlagPolicy.Validate(Target, flags);

    /// <summary>
    /// Validates an include path or a directive, which reaches the compiler as one
    /// argument of its own through the argument list of the process, and returns it
    /// unchanged: quotes and backslashes (such as those of a Windows path) are part of
    /// the value. Control characters, which have no place in a path or a directive,
    /// are rejected.
    /// </summary>
    /// <param name="value">The include path or the directive.</param>
    /// <returns>The unchanged value.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="value"/> contains control characters.
    /// </exception>
    private static string ValidateArgument(string value)
    {
        foreach (var c in value)
        {
            if (char.IsControl(c))
            {
                throw new ArgumentException(
                    "Include paths and compiler directives contain disallowed " +
                    $"characters: U+{(int)c:X4}");
            }
        }
        return value;
    }

    /// <summary>
    /// Checks a single toolchain component by launching it with the given arguments
    /// and capturing the first line of stdout as a version string.
    /// </summary>
    /// <param name="name">A short display name for the component (e.g. <c>"ptxas"</c>).</param>
    /// <param name="fileName">The executable to launch.</param>
    /// <param name="arguments">The arguments to pass (defaults to <c>"--version"</c>).</param>
    /// <param name="timeoutSeconds">Maximum seconds to wait for the process.</param>
    /// <returns>A <see cref="ToolchainComponent"/> describing the result.</returns>
    protected internal static ToolchainComponent CheckTool(
        string name,
        string fileName,
        string arguments = "--version",
        int timeoutSeconds = 5)
    {
        try
        {
            using var process = new Process();
            process.StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            process.Start();

            // Read both streams asynchronously, so that a tool that does not
            // exit cannot block the wait for it below, and one that fills a pipe
            // cannot dead-lock with it
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            var timeout = TimeSpan.FromSeconds(timeoutSeconds);
            if (!process.WaitForExit(timeout) ||
                !Task.WaitAll([stdoutTask, stderrTask], timeout))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // The process exited in the meantime
                }
                return new ToolchainComponent
                {
                    Name = name,
                    Available = false,
                    Error = $"Timed out after {timeoutSeconds} seconds",
                };
            }

            var stdout = stdoutTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0)
            {
                var stderr = stderrTask.GetAwaiter().GetResult();
                return new ToolchainComponent
                {
                    Name = name,
                    Available = false,
                    Error = string.IsNullOrWhiteSpace(stderr)
                        ? $"Exited with code {process.ExitCode}"
                        : stderr.Trim().Split('\n')[0],
                };
            }

            var version = stdout.Trim().Split('\n')[0];
            return new ToolchainComponent
            {
                Name = name,
                Available = true,
                Version = string.IsNullOrWhiteSpace(version) ? null : version,
            };
        }
        catch (Exception ex)
        {
            return new ToolchainComponent
            {
                Name = name,
                Available = false,
                Error = ex.Message,
            };
        }
    }

    /// <summary>
    /// Returns the set of toolchain components to check. The base implementation
    /// checks only the primary executable. Derived classes can override to add
    /// additional tool checks.
    /// </summary>
    /// <returns>An array of <see cref="ToolchainComponent"/> results.</returns>
    protected virtual ToolchainComponent[] GetToolchainComponents()
    {
        return [CheckTool(Path.GetFileName(_executablePath), _executablePath)];
    }

    /// <summary>
    /// Runs all toolchain component checks and returns <c>true</c> only if every
    /// component is available.
    /// </summary>
    private bool CheckAvailability()
    {
        _toolchainComponents = GetToolchainComponents();
        return _toolchainComponents.All(c => c.Available);
    }
}

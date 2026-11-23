// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ClangOpenCLCompilerAvailabilityTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Compilers;

namespace ILGPUC.CompilerService.Tests;

/// <summary>
/// Pins that the OpenCL compiler for AMD is available only if clang compiles and links
/// for the SPIR-V target: Apple's clang has no such target, clang 18 on Linux needs the
/// external <c>llvm-spirv</c> translator, and the link needs <c>spirv-link</c>. A
/// native test then skips instead of failing.
/// </summary>
public sealed class ClangOpenCLCompilerAvailabilityTests
{
    /// <summary>
    /// Creates a shell script that stands in for clang. It prints a version for
    /// <c>--version</c>, exits with the given code for the probe of the SPIR-V
    /// target, and fails for any other arguments, so that the tests pin the
    /// arguments of the probes. The script is written under another name and
    /// moved, so that no process holds it open for writing while it is started.
    /// </summary>
    private static string CreateClang(string directory, int compileExitCode)
    {
        var path = Path.Combine(directory, "clang");
        var temporary = Path.Combine(directory, "clang.tmp");
        File.WriteAllText(
            temporary,
            "#!/bin/sh\n" +
            "case \"$*\" in\n" +
            "  \"--version\") echo 'clang version 18.1.3'; exit 0;;\n" +
            "  \"-target spirv64-unknown-unknown -cl-std=CL2.0 -x cl " +
            "-o /dev/null /dev/null\") " +
            $"exit {compileExitCode};;\n" +
            "  *) echo \"unexpected arguments: $*\" >&2; exit 64;;\n" +
            "esac\n");
        // The Unix facts skip on Windows
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                temporary,
                UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);
        }
        File.Move(temporary, path);
        return path;
    }

    private static (bool Available, ToolchainComponent[] Components) Probe(
        int compileExitCode)
    {
        var directory = Directory.CreateTempSubdirectory("ilgpuc-clang-probe").FullName;
        try
        {
            var compiler = new ClangOpenCLCompiler(
                CreateClang(directory, compileExitCode));
            return (compiler.IsAvailable, compiler.ToolchainComponents);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [UnixFact]
    public void ClangThatCompilesForSpirv_IsAvailable()
    {
        var (available, components) = Probe(compileExitCode: 0);

        Assert.True(available);
        Assert.All(components, component => Assert.True(component.Available));
        Assert.Contains(components, component => component.Name == "spirv64 target");
    }

    [UnixFact]
    public void ClangWithoutTheSpirvTarget_IsUnavailable()
    {
        var (available, components) = Probe(compileExitCode: 1);

        Assert.False(available);
        Assert.True(components.Single(component => component.Name == "clang").Available);
        Assert.False(
            components.Single(component => component.Name == "spirv64 target").Available);
    }

    [Fact]
    public void MissingClang_IsUnavailable()
    {
        var compiler = new ClangOpenCLCompiler("/nonexistent/ilgpuc-test-clang");

        Assert.False(compiler.IsAvailable);
    }
}

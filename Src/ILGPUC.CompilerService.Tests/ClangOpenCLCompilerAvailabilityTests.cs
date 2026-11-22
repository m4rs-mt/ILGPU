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
/// Pins that the OpenCL compiler for AMD is available only if clang compiles for the
/// SPIR-V target: Apple's clang has no such target, and clang 18 on Linux needs the
/// external <c>llvm-spirv</c> translator. A native test then skips instead of
/// failing.
/// </summary>
public sealed class ClangOpenCLCompilerAvailabilityTests
{
    /// <summary>
    /// A fact that runs only where a shell script can stand in for clang.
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
    /// Creates a shell script that stands in for clang, prints a version for
    /// <c>--version</c> and exits with the given code for everything else.
    /// </summary>
    private static string CreateClang(string directory, int compileExitCode)
    {
        var path = Path.Combine(directory, "clang");
        File.WriteAllText(
            path,
            "#!/bin/sh\n" +
            "if [ \"$1\" = \"--version\" ]; " +
            "then echo 'clang version 18.1.3'; exit 0; fi\n" +
            $"exit {compileExitCode}\n");
        // The Unix facts skip on Windows
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);
        }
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

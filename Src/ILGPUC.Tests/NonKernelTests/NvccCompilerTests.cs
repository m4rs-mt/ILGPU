// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NvccCompilerTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Compilers;
using System;
using System.IO;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Checks the command line that <see cref="NvccCompiler"/> passes to nvcc.
/// </summary>
public sealed class NvccCompilerTests
{
    /// <summary>
    /// nvcc's -O optimizes host code only: the level must reach ptxas as well, which
    /// optimizes device code whenever nvcc generates machine code.
    /// </summary>
    [Theory]
    [InlineData(NativeOptimizationLevel.O0, "-O0 -Xptxas -O0")]
    [InlineData(NativeOptimizationLevel.O1, "-O1 -Xptxas -O1")]
    [InlineData(NativeOptimizationLevel.O2, "-O2 -Xptxas -O2")]
    [InlineData(NativeOptimizationLevel.O3, "-O3 -Xptxas -O3")]
    public void OptimizationFlags_ReachHostAndDeviceCompilers(
        NativeOptimizationLevel level,
        string expected) =>
        Assert.Equal(
            expected,
            string.Join(' ', NvccCompiler.GetOptimizationFlags(level)));

    /// <summary>
    /// The compilation passes the optimization flags to the nvcc executable.
    /// </summary>
    [SkippableFact]
    [UnsupportedOSPlatform("windows")]
    public async Task Compile_PassesOptimizationFlagsToNvcc()
    {
        Skip.If(OperatingSystem.IsWindows(), "Uses a shell script as nvcc");

        var directory = Directory.CreateTempSubdirectory("ilgpuc_nvcc_test_");
        try
        {
            var argsFile = Path.Combine(directory.FullName, "args.txt");
            var nvcc = Path.Combine(directory.FullName, "nvcc");
            // Records the arguments and creates the file after -o as the output
            File.WriteAllText(
                nvcc,
                "#!/bin/sh\n" +
                $"printf '%s\\n' \"$@\" > '{argsFile}'\n" +
                "while [ $# -gt 0 ]; do\n" +
                "  if [ \"$1\" = \"-o\" ]; then echo output > \"$2\"; fi\n" +
                "  shift\n" +
                "done\n");
            File.SetUnixFileMode(
                nvcc,
                UnixFileMode.UserRead |
                UnixFileMode.UserWrite |
                UnixFileMode.UserExecute);

            var compiler = new NvccCompiler(nvcc);
            var result = await compiler.CompileAsync(
                new CompileRequest
                {
                    SourceCode = "extern \"C\" __global__ void k() {}",
                    Target = CompilationTarget.Cuda,
                    OptimizationLevel = NativeOptimizationLevel.O3,
                    ExtraFlags = "-gencode=arch=compute_80,code=compute_80",
                },
                CancellationToken.None);

            Assert.True(result.Success, result.StdErr);
            var args = await File.ReadAllTextAsync(argsFile);
            // One argument each: nvcc reads a flag with spaces as one option
            Assert.Contains("\n-O3\n-Xptxas\n-O3\n", args);
            Assert.Contains("-gencode=arch=compute_80,code=compute_80", args);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}

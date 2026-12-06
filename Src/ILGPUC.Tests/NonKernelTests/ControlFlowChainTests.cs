// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ControlFlowChainTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that kernels with long sequences of loops and branches compile on threads
/// with small stacks: the frontend, the SSA cleanup, the loop analysis, the
/// structured control flow and the method emitter walk the blocks of a method and
/// the statements built from them without one stack frame per block, including
/// blocks that are inlined into each other along the true edges of branches. The
/// compiler runs in a separate process on a thread with a small stack, so that a
/// stack overflow fails the test instead of terminating the test host.
/// </summary>
public sealed class ControlFlowChainTests
{
    #region Helpers

    /// <summary>
    /// The stack size of the compiling thread: half the default stack size of
    /// threads on Windows, the smallest of all supported platforms, which a stack
    /// frame per block of the kernels overflows.
    /// </summary>
    private const int StackSize = 1 << 19;

    /// <summary>
    /// The number of statements of each kernel.
    /// </summary>
    private const int Count = 512;

    /// <summary>
    /// The time that the compiler gets for a kernel, which it needs seconds for.
    /// </summary>
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The nesting depth of the nested branches kernel: each level inlines the next
    /// block into the true edge of its branch.
    /// </summary>
    private const int NestedCount = 512;

    /// <summary>
    /// The name of the type of the generated kernels.
    /// </summary>
    private const string KernelType = "ControlFlowChain.Kernels";

    /// <summary>
    /// Returns statement <paramref name="k"/> of the kernel with the given shape.
    /// </summary>
    private static string GetStatement(string shape, int k) =>
        shape switch
        {
            // A loop with a lane-dependent trip count
            "Loops" => $"for (int i = 0; i < n; i++) data[(i + {k}) & 3] += i;",
            // A branch with stores on both sides followed by a merge block
            "Branches" =>
                $"if ((n & {1 << (k % 31)}) != 0) data[0] += {k}; else data[1] -= {k};",
            // A loop that is left by a break or a return
            "EarlyExits" =>
                $"for (int i = 0; i < n; i++) {{ if (data[0] == {k}) break; " +
                $"if (data[1] == {k}) return; data[2] += i; }}",
            _ => throw new ArgumentOutOfRangeException(nameof(shape)),
        };

    /// <summary>
    /// Generates the source of a kernel named after the given shape that runs
    /// <see cref="Count"/> statements of this shape in sequence.
    /// </summary>
    private static string GenerateKernelSource(string shape)
    {
        var source = new StringBuilder();
        source.AppendLine("using ILGPU;");
        source.AppendLine("using ILGPU.Runtime;");
        source.AppendLine("namespace ControlFlowChain;");
        source.AppendLine("public static class Kernels");
        source.AppendLine("{");
        source.AppendLine($"    public static void {shape}(");
        source.AppendLine("        Index1D index,");
        source.AppendLine("        ArrayView1D<int, Stride1D.Dense> data)");
        source.AppendLine("    {");
        source.AppendLine("        int n = data[index] & 7;");
        if (shape == "NestedBranches")
        {
            // The true edge of each branch is the only entry of the next one, so
            // that every block is inlined into the one before it (written with
            // gotos, as the C# compiler limits the nesting of blocks)
            for (int k = 0; k < NestedCount; ++k)
            {
                source.AppendLine($"        if (n >= {k % 8}) goto Next{k};");
                source.AppendLine($"        data[{k & 3}] = {-k}; goto End;");
                source.AppendLine($"        Next{k}: data[{k & 3}] = {k};");
            }
            source.AppendLine("        End: ;");
        }
        else
        {
            for (int k = 0; k < Count; ++k)
                source.AppendLine("        " + GetStatement(shape, k));
        }
        source.AppendLine("    }");
        source.AppendLine("}");
        return source.ToString();
    }

    /// <summary>
    /// The program running the ilgpuc tool given by its first argument on a thread
    /// whose stack size is given by its second argument, with the remaining
    /// arguments.
    /// </summary>
    private const string RunnerSource = """
        using System;
        using System.Reflection;
        using System.Threading;
        using System.Threading.Tasks;

        static class Runner
        {
            static int Main(string[] args)
            {
                var entryPoint = Assembly.LoadFrom(args[0]).EntryPoint!;
                int exitCode = -1;
                var thread = new Thread(
                    () =>
                    {
                        var result = entryPoint.Invoke(null, [args[2..]]);
                        exitCode = result is Task<int> task
                            ? task.GetAwaiter().GetResult()
                            : (int)result!;
                    },
                    int.Parse(args[1]));
                thread.Start();
                thread.Join();
                return exitCode;
            }
        }
        """;

    /// <summary>
    /// Writes the runner program and the given kernel source to the given
    /// directory, and returns the path of the program, which also contains the
    /// kernels.
    /// </summary>
    private static string WriteProgram(string directory, string kernelSource)
    {
        var programPath = Path.Combine(directory, "ControlFlowChain.dll");
        RoslynCompiler.CompileToExecutable([RunnerSource, kernelSource], programPath);
        File.WriteAllText(
            Path.ChangeExtension(programPath, ".runtimeconfig.json"),
            $$"""
            {
              "runtimeOptions": {
                "tfm": "net{{Environment.Version.Major}}.0",
                "framework": {
                  "name": "Microsoft.NETCore.App",
                  "version": "{{Environment.Version.Major}}.0.0"
                },
                "rollForward": "Major"
              }
            }
            """);

        // The frontend resolves the references of the kernels next to them
        var ilgpuPath = typeof(ILGPU.Index1D).Assembly.Location;
        File.Copy(ilgpuPath, Path.Combine(directory, Path.GetFileName(ilgpuPath)));
        return programPath;
    }

    #endregion

    /// <summary>
    /// All backends, for the kernel that compiles fastest: the compile time grows
    /// faster than the number of blocks.
    /// </summary>
    private const string AllBackends = "CPU Cuda Metal OpenCL ROCm";

    /// <summary>
    /// The number of compiler processes that run at the same time. The shards run
    /// in parallel, but the compile time of a kernel grows with the load of the
    /// machine, so that all of them at once could get close to
    /// <see cref="Timeout"/> on a loaded runner. A process starts its timeout when
    /// it starts, not when it waits for a slot.
    /// </summary>
    private static readonly SemaphoreSlim s_processSlots = new(2, 2);

    /// <summary>
    /// The long chain tests. xUnit runs the cases of a class one after another, so
    /// the cases are split among shards that run in parallel.
    /// </summary>
    public abstract class ChainTests
    {
        /// <summary>
        /// The kernel shapes and the backends that compile them.
        /// </summary>
        public static TheoryData<string, string> Chains => new()
        {
            { "Loops", AllBackends },
            { "Branches", nameof(BackendType.OpenCL) },
            { "EarlyExits", nameof(BackendType.Cuda) },
            { "NestedBranches", AllBackends },
        };

        /// <summary>
        /// The compiler compiles a kernel of the given shape on a small stack.
        /// </summary>
        [Theory]
        [ShardedMemberData(nameof(Chains))]
        public async Task LongChain_CompilesOnSmallStack(string shape, string backends)
        {
            await s_processSlots.WaitAsync();
            var directory = Directory.CreateTempSubdirectory("ILGPUC").FullName;
            try
            {
                var programPath = WriteProgram(directory, GenerateKernelSource(shape));
                var outputDir = Path.Combine(directory, "output");
                Directory.CreateDirectory(outputDir);

                var startInfo = new ProcessStartInfo("dotnet")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                foreach (var argument in new[]
                {
                    programPath,
                    IntegrationProjectFixture.IlgpucDllPath,
                    StackSize.ToString(CultureInfo.InvariantCulture),
                    "compile",
                    "-i", programPath,
                    "-k", KernelType + "." + shape,
                    "-o", outputDir,
                    "-b",
                })
                {
                    startInfo.ArgumentList.Add(argument);
                }
                var backendNames = backends.Split(' ');
                foreach (var backend in backendNames)
                    startInfo.ArgumentList.Add(backend);

                using var process = Process.Start(startInfo)!;
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                using var timeout = new CancellationTokenSource(Timeout);
                try
                {
                    await process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    process.Kill(entireProcessTree: true);
                    Assert.Fail($"ilgpuc did not exit within {Timeout}.");
                }

                // A stack overflow prints every frame: the first ones suffice
                var errorText = await error;
                if (errorText.Length > 4096)
                    errorText = errorText[..4096];
                Assert.True(
                    process.ExitCode == 0,
                    $"ilgpuc exited with {process.ExitCode}:" +
                    $"\n{await output}\n{errorText}");
                Assert.Equal(
                    backendNames.Length,
                    Directory.GetFiles(outputDir, "*KernelRegistrar.cs").Length);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
                s_processSlots.Release();
            }
        }
    }

    private const int NumShards = 4;

    /// <summary>Shard 0 of the kernel shapes.</summary>
    [TestShard(0, NumShards)]
    public sealed class Shard0 : ChainTests { }

    /// <summary>Shard 1 of the kernel shapes.</summary>
    [TestShard(1, NumShards)]
    public sealed class Shard1 : ChainTests { }

    /// <summary>Shard 2 of the kernel shapes.</summary>
    [TestShard(2, NumShards)]
    public sealed class Shard2 : ChainTests { }

    /// <summary>Shard 3 of the kernel shapes.</summary>
    [TestShard(3, NumShards)]
    public sealed class Shard3 : ChainTests { }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ExpressionNestingTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using IRModule = ILGPUC.IR.ModuleValues.Module;
using RoslynLocation = Microsoft.CodeAnalysis.Location;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that expressions nested too deeply for the stack of the compiling thread
/// are reported as a located error instead of overflowing the stack, and that the
/// ilgpuc tool compiles deeply nested expressions on its large thread stacks.
/// </summary>
public sealed class ExpressionNestingTests
{
    #region Kernels

    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry. Every helper doubles the number of steps of the one it
    // calls, and inlining turns the steps into a single chain of four operations
    // per step.
    internal static class Kernels
    {
        private static int Step(int x) => (x ^ (x >> 3)) * 31 + 7; // Step

        private static int Steps2(int x) => Step(Step(x));
        private static int Steps4(int x) => Steps2(Steps2(x));
        private static int Steps8(int x) => Steps4(Steps4(x));
        private static int Steps16(int x) => Steps8(Steps8(x));
        private static int Steps32(int x) => Steps16(Steps16(x));
        private static int Steps64(int x) => Steps32(Steps32(x));
        private static int Steps128(int x) => Steps64(Steps64(x));
        private static int Steps256(int x) => Steps128(Steps128(x));
        private static int Steps512(int x) => Steps256(Steps256(x));
        private static int Steps1024(int x) => Steps512(Steps512(x));
        private static int Steps2048(int x) => Steps1024(Steps1024(x));

        /// <summary>
        /// A chain of 10,240 operations.
        /// </summary>
        public static void DeepChainKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Steps2048(Steps512(data[index]));
        }

        private static int Product(int x, int y) => x * y;

        private static int Collective(int x) =>
            Warp.AllReduce(x, Product); // Collective

        private static int Collectives2(int x) => Collective(Collective(x));
        private static int Collectives4(int x) => Collectives2(Collectives2(x));
        private static int Collectives8(int x) => Collectives4(Collectives4(x));
        private static int Collectives16(int x) => Collectives8(Collectives8(x));
        private static int Collectives32(int x) => Collectives16(Collectives16(x));
        private static int Collectives64(int x) => Collectives32(Collectives32(x));
        private static int Collectives128(int x) => Collectives64(Collectives64(x));
        private static int Collectives256(int x) => Collectives128(Collectives128(x));
        private static int Collectives512(int x) => Collectives256(Collectives256(x));
        private static int Collectives1024(int x) => Collectives512(Collectives512(x));
        private static int Collectives2048(int x) => Collectives1024(Collectives1024(x));

        /// <summary>
        /// A sequence of 2,048 warp collectives, which the values of a block chain
        /// one after the other instead of nesting them as operands of a single
        /// expression.
        /// </summary>
        public static void CollectiveChainKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            // The condition of the branch ends the block with the last collective,
            // so the uses of the chain are computed from its end
            if (Collectives2048(data[index]) > 0)
                data[index] = 1;
        }

        /// <summary>
        /// A chain of 3,072 operations.
        /// </summary>
        public static void ChainKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Steps512(Steps256(data[index]));
        }
    }

    #endregion

    /// <summary>
    /// A transformation that maps all pure values of the module bottom-up without
    /// changing them. It skips the verification of the input module and the
    /// rewriting of the methods, so that the mapping is the first walk over the
    /// deep chain.
    /// </summary>
    private sealed class MapBinaryArithmetic : Transformation
    {
        private readonly TransformationArgs _args;

        public MapBinaryArithmetic(TransformationArgs args)
            : base(args)
        {
            _args = args;
        }

        protected override IRModule TransformInternal(IRModule module)
        {
            var transform = new ModuleTransform(
                this,
                _args.Properties,
                module,
                _args.TypeInformationManager);
            OnMap(transform);
            foreach (var method in module.MethodsInReversePostOrder)
                OnTransform(transform.CreateMethodTransform(method));
            return module;
        }

        protected override void OnMap(ModuleTransform transform)
        {
            base.OnMap(transform);
            MapPureValue<BinaryArithmeticValue>(static (_, value) => value);
        }
    }

    #region Helpers

    /// <summary>
    /// The stack size of the thread compiling the deep chain: the default stack
    /// size of threads on Windows, the smallest of all supported platforms.
    /// </summary>
    private const int StackSize = 1 << 20;

    /// <summary>
    /// The stack size of the thread that runs a single walk over the deep chain. The
    /// frames of a walk are small in the optimized (Release) build of the compiler,
    /// where a stack of <see cref="StackSize"/> bytes holds the whole chain, so the
    /// walks run on a stack that even the optimized walks run out of. The thread
    /// compiling the long block runs on the same stack, the smallest that .NET
    /// provides, which keeps the sequence of collectives short.
    /// </summary>
    private const int WalkStackSize = 1 << 18;

    /// <summary>
    /// The stack left to the compilation of the long block, which is far less than
    /// the chain of collectives needs, even in the optimized build, whatever the real
    /// size of the stack of the compiling thread is.
    /// </summary>
    private const int LongBlockStackBudget = 64 << 10;

    /// <summary>
    /// The stack size of the thread preparing the deep chain for the walks.
    /// </summary>
    private const int LargeStackSize = 256 << 20;

    /// <summary>
    /// The location of the launch site errors without a source location are
    /// reported at.
    /// </summary>
    private static readonly RoslynLocation LaunchSite = RoslynLocation.Create(
        "/src/Launch.cs",
        default,
        new LinePositionSpan(new LinePosition(4, 8), new LinePosition(4, 20)));

    private static MethodInfo GetKernel(string name) =>
        typeof(Kernels).GetMethod(name, BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException($"Kernel method '{name}' not found.");

    /// <summary>
    /// Compiles the given kernel for the given backend on a thread with a stack of
    /// <see cref="StackSize"/> bytes and returns the error it fails with. With a stack
    /// budget, the compilation runs with only that many bytes of the stack left, see
    /// <see cref="RunWithStackBudget(int, Action)"/>.
    /// </summary>
    private static Exception? CompileOnSmallStack(
        string kernelName,
        BackendType backendType = BackendType.CPU,
        int stackSize = StackSize,
        int stackBudget = 0)
    {
        Exception? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    void Compile()
                    {
                        using var helper = new CompilationHelper(backendType);
                        helper.GenerateBackendCode(
                            GetKernel(kernelName),
                            backendType);
                    }

                    if (stackBudget > 0)
                        RunWithStackBudget(stackBudget, Compile);
                    else
                        Compile();
                }
                catch (Exception exception)
                {
                    error = exception;
                }
            },
            stackSize);
        thread.Start();
        thread.Join();
        return error;
    }

    /// <summary>
    /// The bytes of stack each frame of <see cref="CountFrames"/> and
    /// <see cref="Burn(int, Action)"/> takes at least.
    /// </summary>
    private const int BurnFrameSize = 4096;

    /// <summary>
    /// Runs the given action on the current thread with only about the given number
    /// of bytes left until <c>TryEnsureSufficientExecutionStack</c> fails, whatever
    /// the real size of the stack is. The C library recycles the stacks of exited
    /// threads, and may hand a thread a recycled stack of up to four times the
    /// requested size, so the size passed to the constructor of a thread is only a
    /// lower bound of its stack.
    /// </summary>
    private static void RunWithStackBudget(int budget, Action action) =>
        Burn(Math.Max(CountFrames() - budget / BurnFrameSize, 0), action);

    /// <summary>
    /// Counts the frames of <see cref="BurnFrameSize"/> bytes the stack of the current
    /// thread holds until <c>TryEnsureSufficientExecutionStack</c> fails. The frames
    /// read their stack, so that the JIT cannot remove it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CountFrames()
    {
        Span<byte> frame = stackalloc byte[BurnFrameSize];
        frame[0] = 1;
        return RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? 1 + CountFrames() + frame[0] - 1
            : 0;
    }

    /// <summary>
    /// Runs the given action below the given number of frames of
    /// <see cref="BurnFrameSize"/> bytes.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Burn(int frames, Action action)
    {
        Span<byte> frame = stackalloc byte[BurnFrameSize];
        frame[0] = 1;
        if (frames > 0)
            Burn(frames - 1 + frame[0] - 1, action);
        else
            action();
    }

    /// <summary>
    /// Optimizes the deep chain on a thread with a large stack, which inlines the
    /// helpers into one chain of pure values.
    /// </summary>
    private static IRModule OptimizeDeepChain()
    {
        IRModule? module = null;
        Exception? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    var properties = new CompilationProperties();
                    using var helper = new CompilationHelper(BackendType.CPU);
                    var rawModule = helper.CompileToModule(
                        GetKernel(nameof(Kernels.DeepChainKernel)),
                        properties);
                    module = properties.OptimizationLevel.CreateTransformer().Apply(
                        properties,
                        helper.TypeManager,
                        rawModule);
                }
                catch (Exception exception)
                {
                    error = exception;
                }
            },
            LargeStackSize);
        thread.Start();
        thread.Join();
        if (error is not null)
            throw new InvalidOperationException("Failed to optimize", error);
        return module!;
    }

    /// <summary>
    /// Runs the given walk over the optimized deep chain on a thread with a stack
    /// of <see cref="WalkStackSize"/> bytes and returns the error it fails with.
    /// </summary>
    private static Exception? WalkOnSmallStack(Action<IRModule> walk)
    {
        var module = OptimizeDeepChain();
        Exception? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    walk(module);
                }
                catch (Exception exception)
                {
                    error = exception;
                }
            },
            WalkStackSize);
        thread.Start();
        thread.Join();
        return error;
    }

    /// <summary>
    /// Returns the line of this file marked with the given comment.
    /// </summary>
    private static int GetMarkedLine(
        string marker,
        [CallerFilePath] string sourcePath = "")
    {
        var lines = File.ReadAllLines(sourcePath);
        int line = Array.FindIndex(
            lines,
            l => l.EndsWith("// " + marker, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, $"Marker '{marker}' not found");
        return line;
    }

    #endregion

    /// <summary>
    /// Every backend runs its own pipeline of walks over the operands of a value
    /// (the optimizer and the code generator), and each of them must report the
    /// nesting error before it exhausts the stack.
    /// </summary>
    public static TheoryData<BackendType> Backends => new()
    {
        BackendType.CPU,
        BackendType.Cuda,
        BackendType.Metal,
        BackendType.ROCm,
        BackendType.OpenCL,
    };

    [Theory]
    [MemberData(nameof(Backends))]
    public void DeepExpression_ReportsLocatedNestingError(BackendType backendType)
    {
        var exception = Assert.IsType<KernelCompilationException>(
            CompileOnSmallStack(nameof(Kernels.DeepChainKernel), backendType));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Equal(
            "An expression or a block in method 'DeepChainKernel' is nested too " +
            "deeply or too long to be compiled. Compute long chains of operations " +
            "in a loop instead of unrolling them, or split them across methods " +
            "marked with MethodImplOptions.NoInlining.",
            exception.Message);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(ExpressionNestingTests) + ".cs",
            Path.GetFileName(location.FileName));
        Assert.Equal(GetMarkedLine("Step"), location.StartLine);

        // ilgpuc builds report it at the location of the expression
        Assert.True(KernelCompilationErrors.TryCreateDiagnostic(
            exception,
            LaunchSite,
            out var diagnostic));
        Assert.Equal("ILGPU1200", diagnostic!.Id);
        Assert.Contains("nested too deeply or too long", diagnostic.Message);
        var span = diagnostic.Location.GetLineSpan();
        Assert.Equal(location.FileName, span.Path);
        Assert.Equal(location.StartLine, span.StartLinePosition.Line + 1);
    }

    /// <summary>
    /// The walks that recurse into the operands of a pure value are guarded on their
    /// own, as each of them could be the first to run out of stack. The walks that
    /// only run in the middle of a transformation (the safety check of inlined
    /// arguments, the verification of promoted allocations, the address space
    /// inference and the closure capture check) are guarded the same way, but they
    /// cannot be run on their own and no test shows that they run at depth: the deep
    /// chain compiled on every backend above stops at the first guarded walk that
    /// runs out of stack.
    /// </summary>
    [Theory]
    [InlineData("ForEachValue")]
    [InlineData("VisitDFS")]
    [InlineData("CodePlacement")]
    [InlineData("IRVerifier")]
    [InlineData("MapPureValue")]
    [InlineData("ReadsAny")]
    public void DeepExpression_GuardsEveryWalk(string walk)
    {
        void Walk(IRModule module)
        {
            foreach (var method in module.Methods)
            {
                switch (walk)
                {
                    case "ForEachValue":
                        foreach (var block in method.Blocks)
                            block.ForEachValue<PureValue>(_ => { });
                        break;
                    case "VisitDFS":
                        foreach (var block in method.Blocks)
                        {
                            foreach (var (value, _) in block)
                            {
                                foreach (var operand in value.Values)
                                {
                                    if (operand is PureValue pureValue)
                                        pureValue.VisitDFS(_ => { });
                                }
                            }
                        }
                        break;
                    case "CodePlacement":
                        method.CreateCodePlacement();
                        break;
                    case "IRVerifier":
                        new VerificationContext(module.Generation, null)
                            .VerifySingleMethod(method);
                        break;
                    case "MapPureValue":
                        Transformer.Create(
                            static args => new MapBinaryArithmetic(args))
                            .Apply(
                                new CompilationProperties(),
                                new TypeInformationManager(),
                                module);
                        return;
                    case "ReadsAny":
                        foreach (var block in method.Blocks)
                        {
                            foreach (var (value, _) in block)
                            {
                                var variables = new HashSet<Value>(
                                    ReferenceEqualityComparer.Instance);
                                foreach (var operand in value.Values)
                                {
                                    MethodEmitter.ReadsAny(
                                        operand,
                                        variables,
                                        static _ => false);
                                }
                            }
                        }
                        break;
                }
            }
        }

        var exception = Assert.IsType<KernelCompilationException>(
            WalkOnSmallStack(Walk));
        Assert.Equal("ILGPU1200", exception.Id);
    }

    /// <summary>
    /// The values of a block use their predecessor, so a long sequence of
    /// operations that cannot be reordered, such as warp collectives, recurses as
    /// deeply as a nested expression.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.OpenCL)]
    public void LongBlock_ReportsLocatedNestingError(BackendType backendType)
    {
        var exception = Assert.IsType<KernelCompilationException>(
            CompileOnSmallStack(
                nameof(Kernels.CollectiveChainKernel),
                backendType,
                WalkStackSize,
                LongBlockStackBudget));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("a block in method", exception.Message);
        Assert.Contains("nested too deeply or too long", exception.Message);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(ExpressionNestingTests) + ".cs",
            Path.GetFileName(location.FileName));
        Assert.Equal(GetMarkedLine("Collective"), location.StartLine);
    }

    [Fact]
    public async Task DeepExpression_IsCompiledByTheTool()
    {
        // The tool compiles on thread-pool threads, whose stack the runtime
        // configuration of the tool enlarges
        var runtimeConfig = JsonDocument.Parse(File.ReadAllText(
            Path.ChangeExtension(
                IntegrationProjectFixture.IlgpucDllPath,
                ".runtimeconfig.json")));
        var stackSize = runtimeConfig.RootElement
            .GetProperty("runtimeOptions")
            .GetProperty("configProperties")
            .GetProperty("System.Threading.DefaultStackSize")
            .GetInt64();
        Assert.True(stackSize >= 64L * 1024 * 1024, $"Stack size {stackSize}");

        var outputDir = Directory.CreateTempSubdirectory("ILGPUC").FullName;
        try
        {
            var startInfo = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var argument in new[]
            {
                IntegrationProjectFixture.IlgpucDllPath,
                "compile",
                "-i", typeof(Kernels).Assembly.Location,
                "-k", typeof(Kernels).FullName + "." + nameof(Kernels.ChainKernel),
                "-o", outputDir,
                "-b", nameof(BackendType.CPU),
                // Compiles on thread-pool threads
                "--compile",
            })
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();

            Assert.True(
                process.ExitCode == 0,
                $"ilgpuc exited with {process.ExitCode}:\n{await output}\n{await error}");
            Assert.NotEmpty(Directory.GetFiles(outputDir, "*.cs"));
        }
        finally
        {
            Directory.Delete(outputDir, recursive: true);
        }
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelNotCompiledTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Initialization;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.Runtime.Metal;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Launches kernels whose launch sites ILGPUC did not compile (this test assembly
/// is not built with ILGPUC) on a CPU accelerator and verifies that they report
/// the kernel, the accelerator type and the reason.
/// </summary>
public sealed class KernelNotCompiledTests : IDisposable
{
    private const string TestClassName =
        "ILGPUC.Tests.NonKernelTests.KernelNotCompiledTests";

    private readonly Context _context;
    private readonly Accelerator _accelerator;

    public KernelNotCompiledTests()
    {
        _context = Context.Create(builder => builder.CPU());
        _accelerator = _context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(_context);
    }

    private AcceleratorStream Stream => _accelerator.DefaultStream;

    private static void IndexKernel(Index1D index) =>
        GC.KeepAlive(index);

    /// <summary>
    /// Asserts that the given launch reports the kernel as not compiled. The
    /// name of an inline lambda names the file and the line of the statement that
    /// launches it, which is the line after the call that this method is called
    /// from, where the launch begins.
    /// </summary>
    private static void AssertNotCompiled(
        Action launch,
        string kernelName,
        bool isLambda = false,
        [CallerLineNumber] int callerLine = 0)
    {
        if (isLambda)
            kernelName += $" ({nameof(KernelNotCompiledTests)}.cs:{callerLine + 1})";
        var exception = Assert.Throws<KernelNotCompiledException>(launch);
        Assert.Equal(kernelName, exception.KernelName);
        Assert.Equal(AcceleratorType.CPU, exception.AcceleratorType);
        Assert.StartsWith(
            $"Kernel '{kernelName}' was not compiled for CPU: " +
            "ILGPUC did not compile its launch site.",
            exception.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Initialize", exception.Message, StringComparison.Ordinal);
        Assert.IsAssignableFrom<NotSupportedException>(exception);
    }

    [Fact]
    public void Launch1D_ReportsLambdaKernel()
    {
        using var buffer = Stream.Allocate1D<int>(4);
        var view = buffer.View;
        AssertNotCompiled(
            () => Stream.Launch((Index1D)4, index => view[index] = index),
            $"{TestClassName}.{nameof(Launch1D_ReportsLambdaKernel)}",
            isLambda: true);
    }

    [Fact]
    public void LaunchLong1D_ReportsLambdaKernel()
    {
        using var buffer = Stream.Allocate1D<long>(4);
        var view = buffer.View;
        AssertNotCompiled(
            () => Stream.Launch((LongIndex1D)4L, index => view[index] = index),
            $"{TestClassName}.{nameof(LaunchLong1D_ReportsLambdaKernel)}",
            isLambda: true);
    }

    [Fact]
    public void Launch1D_ReportsMethodGroupKernel() =>
        AssertNotCompiled(
            () => Stream.Launch((Index1D)4, IndexKernel),
            $"{TestClassName}.{nameof(IndexKernel)}");

    [Fact]
    public void LaunchGrouped_ReportsLambdaKernel()
    {
        using var buffer = Stream.Allocate1D<int>(4);
        var view = buffer.View;
        AssertNotCompiled(
            () => Stream.Launch(
                new KernelConfig(1, 4),
                index => view[index.GroupIndex] = index.GroupIndex),
            $"{TestClassName}.{nameof(LaunchGrouped_ReportsLambdaKernel)}",
            isLambda: true);
    }

    [Fact]
    public void Launch2D_ReportsLambdaKernel()
    {
        using var buffer = Stream.Allocate1D<int>(4);
        var view = buffer.View;
        AssertNotCompiled(
            () => Stream.Launch(new Index2D(2, 2), index => view[index.X] = index.Y),
            $"{TestClassName}.{nameof(Launch2D_ReportsLambdaKernel)}",
            isLambda: true);
        AssertNotCompiled(
            () => Stream.Launch2D<Stride2D.DenseX>(
                new Index2D(2, 2),
                index => view[index.X] = index.Y),
            $"{TestClassName}.{nameof(Launch2D_ReportsLambdaKernel)}",
            isLambda: true);
    }

    [Fact]
    public void Launch3D_ReportsLambdaKernel()
    {
        using var buffer = Stream.Allocate1D<int>(4);
        var view = buffer.View;
        AssertNotCompiled(
            () => Stream.Launch(new Index3D(2, 2, 2), index => view[index.X] = index.Z),
            $"{TestClassName}.{nameof(Launch3D_ReportsLambdaKernel)}",
            isLambda: true);
        AssertNotCompiled(
            () => Stream.Launch3D(
                new LongIndex3D(2, 2, 2),
                index => view[index.X] = (int)index.Z),
            $"{TestClassName}.{nameof(Launch3D_ReportsLambdaKernel)}",
            isLambda: true);
    }

    /// <summary>
    /// Asserts that the given call of an ILGPU algorithm, which ILGPUC did not
    /// compile (this test assembly is not built with ILGPUC), throws the exception
    /// that names the algorithm, as the first statement of the algorithm, before it
    /// allocates memory or launches a kernel.
    /// </summary>
    private static void AssertAlgorithmNotCompiled(Action call, string algorithm)
    {
        var exception = Assert.Throws<KernelNotCompiledException>(call);
        Assert.Equal(algorithm, exception.KernelName);
        Assert.Equal(AcceleratorType.None, exception.AcceleratorType);
        Assert.Equal(
            $"The ILGPU algorithm '{algorithm}' was not compiled for this call. " +
            "ILGPUC compiles each direct call of an ILGPU algorithm in the sources " +
            "of the projects it builds, as the call site of the algorithm's " +
            "kernels. This call was made from an assembly that ILGPUC did not " +
            "build, through reflection, or from source-generated code (warning " +
            "ILGPU1020).",
            exception.Message);
    }

    [Fact]
    public void Initialize_ReportsNotCompiledAlgorithm()
    {
        using var buffer = Stream.Allocate1D<int>(4);
        AssertAlgorithmNotCompiled(
            () => Stream.Initialize(buffer.View, 23),
            "Initializer.Initialize");
        AssertAlgorithmNotCompiled(
            () => Stream.Initialize(buffer.View, index => (int)index),
            "Initializer.Initialize");
    }

    [Fact]
    public void Sequence_ReportsNotCompiledAlgorithm()
    {
        using var buffer = Stream.Allocate1D<long>(4);
        AssertAlgorithmNotCompiled(
            () => Stream.Sequence(buffer.View, index => index),
            "Sequencer.Sequence");
    }

    [Fact]
    public void Transform_ReportsNotCompiledAlgorithm()
    {
        using var source = Stream.Allocate1D<int>(4);
        using var target = Stream.Allocate1D<int>(8);

        // The not-compiled check comes before the length check of the target
        AssertAlgorithmNotCompiled(
            () => Stream.Transform(source.View, target.View, value => value + 1),
            "Transformer.Transform");
    }

    [Fact]
    public void Reorder_ReportsNotCompiledAlgorithm()
    {
        using var buffer = Stream.Allocate1D<int>(4);
        AssertAlgorithmNotCompiled(
            () => Stream.Reorder(buffer.View, buffer.View, (index, _) => index),
            "Reorderer.Reorder");
    }

    [Fact]
    public void VerifyCompiledKernel_AcceptsMatchingAcceleratorType() =>
        Stream.VerifyCompiledKernel("CompiledKernel", AcceleratorType.CPU);

    [Fact]
    public void VerifyCompiledKernel_ReportsOtherAcceleratorType()
    {
        var exception = Assert.Throws<KernelNotCompiledException>(
            () => Stream.VerifyCompiledKernel("CompiledKernel", AcceleratorType.Cuda));
        Assert.Equal("CompiledKernel", exception.KernelName);
        Assert.Equal(AcceleratorType.CPU, exception.AcceleratorType);
        Assert.Equal(
            "Kernel 'CompiledKernel' was not compiled for CPU: it was compiled for " +
            "Cuda. Add CPU to the ILGPUBackend property to launch it on CPU.",
            exception.Message);
    }

    [Fact]
    public void GetCompiledKernel_ReportsOtherAcceleratorType()
    {
        var compiledKernel = new CPUCompiledKernel(
            Guid.NewGuid(),
            "CompiledKernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            8,
            "CompiledKernel");
        var exception = Assert.Throws<KernelNotCompiledException>(
            () => Stream.GetCompiledKernel<Kernel>(
                compiledKernel,
                "CompiledKernel",
                AcceleratorType.Metal));
        Assert.StartsWith(
            "Kernel 'CompiledKernel' was not compiled for CPU: it was compiled for " +
            "Metal.",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void CreateKernelNotCompiledForAcceleratorException_ListsAllTypes()
    {
        var exception = Stream.CreateKernelNotCompiledForAcceleratorException(
            "CompiledKernel",
            AcceleratorType.Cuda,
            AcceleratorType.Metal);
        Assert.Equal("CompiledKernel", exception.KernelName);
        Assert.Equal(AcceleratorType.CPU, exception.AcceleratorType);
        Assert.Equal(
            "Kernel 'CompiledKernel' was not compiled for CPU: it was compiled for " +
            "Cuda, Metal. Add CPU to the ILGPUBackend property to launch it on " +
            "CPU.",
            exception.Message);
    }

    [Fact]
    public void GetCompiledKernel_ReportsKernelNotLoaded()
    {
        // A Metal kernel requires capabilities that the CPU device does not report
        var compiledKernel = new MetalCompiledKernel(
            Guid.NewGuid(),
            "CompiledKernel",
            CompiledKernelType.Auto,
            CompiledKernelSharedMemoryMode.Static,
            MetalTargetOS.macOS,
            MetalGPUFamily.Apple7,
            "kernel void CompiledKernel() { }");
        var exception = Assert.Throws<KernelLoadException>(
            () => Stream.GetCompiledKernel<Kernel>(
                compiledKernel,
                "CompiledKernel",
                AcceleratorType.CPU));
        Assert.Equal(
            $"Kernel 'CompiledKernel' is not loaded on CPU ({_accelerator.Name}): " +
            "the device does not provide the capabilities the kernel requires",
            exception.Message);
        Assert.IsAssignableFrom<InvalidOperationException>(exception);
        Assert.Equal(KernelLoadState.Incompatible, exception.Status!.State);
        Assert.IsType<CapabilityNotSupportedException>(exception.InnerException);
    }

    [Fact]
    public void CreateKernelNotSpecializedException_ReportsTypeArguments()
    {
        var exception = Stream.CreateKernelNotSpecializedException(
            "GenericKernel<Int32>");
        Assert.Equal("GenericKernel<Int32>", exception.KernelName);
        Assert.StartsWith(
            "Kernel 'GenericKernel<Int32>' was not compiled for CPU: ILGPUC " +
            "compiled it only for the type arguments",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A program with top-level statements that launches a local function, a
    /// lambda, a lambda of a helper that the JIT inlines into an optimized
    /// caller, a lambda that forwards to a local function, and a lambda that
    /// forwards to a method of another class. Each launch reports the name of its
    /// kernel to the test.
    /// </summary>
    private const string NamedKernelsProgram = """
        using System;
        using System.Runtime.CompilerServices;
        using ILGPU;
        using ILGPU.Runtime;
        using ILGPU.Runtime.CPU;

        using var context = Context.Create(builder => builder.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<int>(4);
        var view = buffer.View;
        try
        {
            stream.Launch((Index1D)4, Local);
        }
        catch (KernelNotCompiledException e) { Report.Add(e.KernelName); }
        try
        {
            stream.Launch((Index1D)4, index => view[index] = 42);
        }
        catch (KernelNotCompiledException e) { Report.Add(e.KernelName); }
        Helper.Outer(stream, view);
        try
        {
            stream.Launch((Index1D)4, index => Forward(index, view));
        }
        catch (KernelNotCompiledException e) { Report.Add(e.KernelName); }

        try
        {
            stream.Launch((Index1D)4, index => Kernels.K(index, view));
        }
        catch (KernelNotCompiledException e) { Report.Add(e.KernelName); }

        static void Local(Index1D index) { }

        static void Forward(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = 7;
        }

        public static class Kernels
        {
            public static void K(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> data)
            {
                data[index] = 9;
            }
        }

        public static class Report
        {
            public static Action<string> Add = _ => { };
        }

        static class Helper
        {
            [MethodImpl(MethodImplOptions.AggressiveOptimization)]
            public static void Outer(
                AcceleratorStream stream,
                ArrayView1D<int, Stride1D.Dense> view)
            {
                try
                {
                    Inner(stream, view);
                }
                catch (KernelNotCompiledException e) { Report.Add(e.KernelName); }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            static void Inner(
                AcceleratorStream stream,
                ArrayView1D<int, Stride1D.Dense> view)
            {
                stream.Launch((Index1D)4, index => view[index] = 1);
            }
        }
        """;

    /// <summary>
    /// The runtime launchers name the kernels of a program that ILGPUC did not
    /// compile as ILGPUC names them, also for top-level statements, whose method
    /// is named &lt;Main&gt;$. The position of a lambda comes from the debug
    /// information of the launching method: without it, or if the JIT inlined
    /// that method into its caller, the name has no position, never a wrong one.
    /// A lambda that forwards to a kernel method has the name of the method, in
    /// optimized builds and in the builds without optimizations, whose lambdas
    /// have <c>nop</c> instructions.
    /// </summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void Program_ReportsTheNamesOfILGPUC(
        bool withDebugInformation,
        bool withoutOptimizations)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [NamedKernelsProgram],
            "NamedKernels",
            optimizationLevel: withoutOptimizations
                ? Microsoft.CodeAnalysis.OptimizationLevel.Debug
                : Microsoft.CodeAnalysis.OptimizationLevel.Release);
        var tree = compilation.SyntaxTrees.Single();
        compilation = compilation.ReplaceSyntaxTree(
            tree,
            tree.WithChangedText(
                SourceText.From(NamedKernelsProgram, Encoding.UTF8)));
        var analysis = CompilationRewriter.Analyze(compilation);
        var compiled = analysis.UniqueKernels.Select(k => k.RuntimeName).ToArray();
        Assert.Equal(5, compiled.Length);

        using var image = new MemoryStream();
        using var symbols = new MemoryStream();
        var emitted = compilation.Emit(
            image,
            withDebugInformation ? symbols : null,
            options: new EmitOptions(
                debugInformationFormat: DebugInformationFormat.PortablePdb));
        Assert.True(emitted.Success);
        var program = Assembly.Load(
            image.ToArray(),
            withDebugInformation ? symbols.ToArray() : null);
        var names = new List<string>();
        program.GetType("Report")!.GetField("Add")!.SetValue(
            null,
            (Action<string>)names.Add);
        program.EntryPoint!.Invoke(null, [Array.Empty<string>()]);

        Assert.Equal(5, names.Count);
        Assert.Equal("Program.<Main>$.Local", names[0]);
        Assert.Contains(names[0], compiled);
        if (withDebugInformation)
        {
            Assert.StartsWith(
                "Program.<Main>$ (source0.cs:",
                names[1],
                StringComparison.Ordinal);
            Assert.Contains(names[1], compiled);
        }
        else
        {
            Assert.Equal("Program.<Main>$", names[1]);
        }
        var inner = Assert.Single(
            compiled,
            n => n.StartsWith("Helper.Inner", StringComparison.Ordinal));
        Assert.Contains(names[2], new[] { "Helper.Inner", inner });

        // A lambda that only forwards to a kernel method is named by the method,
        // as ILGPUC names the compiled launch
        Assert.Equal("Program.<Main>$.Forward", names[3]);
        Assert.Contains(names[3], compiled);
        Assert.Equal("Kernels.K", names[4]);
        Assert.Contains(names[4], compiled);
    }

    public void Dispose()
    {
        _accelerator.Dispose();
        _context.Dispose();
    }
}

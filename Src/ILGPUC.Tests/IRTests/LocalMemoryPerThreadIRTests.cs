// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalMemoryPerThreadIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System.IO;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Checks that local memory per thread is backed by a per-thread global on
/// every backend.
/// </summary>
public sealed class LocalMemoryPerThreadIRTests(ITestOutputHelper output) :
    CompilationTestBase(output)
{
    /// <summary>
    /// Fills local memory per thread in a loop and sums it up.
    /// </summary>
    internal static void Local1DKernel(ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        var local = Group.GetLocalMemoryPerThread<int>(5);
        for (int i = 0; i < 5; ++i)
            local[i] = global + i;
        int sum = 0;
        for (int i = 0; i < 5; ++i)
            sum += local[i];
        output[global] = sum + local.IntLength;
    }

    /// <summary>
    /// Writes 2D local memory per thread at an index that depends on the thread.
    /// </summary>
    internal static void Local2DKernel(ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        var grid = Group.GetLocalMemoryPerThread2D<int, Stride2D.DenseX>(
            new Index2D(3, 2));
        var index = new Index2D(global % 3, 1);
        grid[index] = global;
        output[global] = grid[index];
    }

    /// <summary>
    /// Writes 3D local memory per thread at an index that depends on the thread.
    /// </summary>
    internal static void Local3DKernel(ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        var grid = Group.GetLocalMemoryPerThread3D<int, Stride3D.DenseXY>(
            new Index3D(3, 2, 2));
        var index = new Index3D(global % 3, 1, 1);
        grid[index] = global;
        output[global] = grid[index];
    }

    /// <summary>
    /// Allocates 2D local memory per thread with an extent of zero in one
    /// dimension, a constant length of zero.
    /// </summary>
    internal static void ZeroExtentKernel(ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        var grid = Group.GetLocalMemoryPerThread2D<int, Stride2D.DenseX>(
            new Index2D(0, 2));
        output[global] = grid.IntLength;
    }

    /// <summary>
    /// Allocates local memory per thread of the constant length zero.
    /// </summary>
    internal static void ZeroLengthKernel(ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        var buffer = Group.GetLocalMemoryPerThread<int>(0);
        output[global] = buffer.IntLength;
    }

    /// <summary>
    /// Allocates local memory per thread of the constant length -1.
    /// </summary>
    internal static void NegativeLengthKernel(ArrayView1D<int, Stride1D.Dense> output)
    {
        int global = (int)Grid.GlobalThreadIndex;
        var buffer = Group.GetLocalMemoryPerThread<int>(-1);
        output[global] = buffer.IntLength;
    }

    /// <summary>
    /// Allocates local memory per thread of a length that the kernel receives
    /// as a parameter.
    /// </summary>
    internal static void RuntimeLengthKernel(
        ArrayView1D<int, Stride1D.Dense> output,
        int length)
    {
        int global = (int)Grid.GlobalThreadIndex;
        var local = Group.GetLocalMemoryPerThread<int>(length);
        local[0] = global;
        output[global] = local[0];
    }

    /// <summary>
    /// Allocates 2D local memory per thread of an extent that the kernel
    /// receives as a parameter.
    /// </summary>
    internal static void RuntimeExtentKernel(
        ArrayView1D<int, Stride1D.Dense> output,
        int extent)
    {
        int global = (int)Grid.GlobalThreadIndex;
        var grid = Group.GetLocalMemoryPerThread2D<int, Stride2D.DenseX>(
            new Index2D(extent, 2));
        grid[new Index2D(0, 0)] = global;
        output[global] = grid[new Index2D(0, 0)];
    }

    /// <summary>
    /// The view returned for local memory keeps pointing to its global, which
    /// the view's escape keeps from being promoted to registers.
    /// </summary>
    [Fact]
    public void LocalMemoryView_KeepsItsGlobal()
    {
        var ir = DumpIRString(
            GetKernel(typeof(LocalMemoryPerThreadIRTests), nameof(Local1DKernel)),
            IRDumpPoint.AfterGlobalOpt);
        Assert.Contains("@ilgpu.view.new(ptr @g0, i64 5)", ir);
        Assert.DoesNotContain("ptr null", ir);
    }

    /// <summary>
    /// The 2D local memory, whose length inlining makes a constant, is a
    /// per-thread global on every backend and at every optimization level, also
    /// at O0 which inlines the least. The length of the global is checked in
    /// <see cref="BackendTests.LocalMemoryPerThreadSourceTests"/>.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU, OptimizationLevel.O0)]
    [InlineData(BackendType.CPU, OptimizationLevel.O1)]
    [InlineData(BackendType.Metal, OptimizationLevel.O0)]
    [InlineData(BackendType.Metal, OptimizationLevel.O1)]
    [InlineData(BackendType.Cuda, OptimizationLevel.O0)]
    [InlineData(BackendType.Cuda, OptimizationLevel.O1)]
    [InlineData(BackendType.ROCm, OptimizationLevel.O0)]
    [InlineData(BackendType.ROCm, OptimizationLevel.O1)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O0)]
    [InlineData(BackendType.OpenCL, OptimizationLevel.O1)]
    public void LocalMemory2D_IsGlobal(BackendType backend, OptimizationLevel level)
    {
        var kernel = GetKernel(
            typeof(LocalMemoryPerThreadIRTests),
            nameof(Local2DKernel));
        using var helper = new CompilationHelper(backend);
        var ir = helper.GetNormalizedIR(
            kernel,
            IRDumpPoint.AfterBackendTransforms,
            new CompilationProperties(OptimizationLevel: level),
            backend);
        Assert.Contains("internal global i32 zeroinitializer ; local", ir);
        Assert.DoesNotContain("alloca i32, i32 %", ir);
    }

    /// <summary>
    /// The 3D local memory is a per-thread global as well, also at O0.
    /// </summary>
    [Theory]
    [InlineData(nameof(Local3DKernel), BackendType.CPU, OptimizationLevel.O0)]
    [InlineData(nameof(Local3DKernel), BackendType.CPU, OptimizationLevel.O1)]
    [InlineData(nameof(Local3DKernel), BackendType.Cuda, OptimizationLevel.O0)]
    [InlineData(nameof(Local3DKernel), BackendType.Cuda, OptimizationLevel.O1)]
    [InlineData(nameof(Local3DKernel), BackendType.Metal, OptimizationLevel.O0)]
    public void LocalMemory3D_IsGlobal(
        string name,
        BackendType backend,
        OptimizationLevel level)
    {
        var kernel = GetKernel(typeof(LocalMemoryPerThreadIRTests), name);
        using var helper = new CompilationHelper(backend);
        var ir = helper.GetNormalizedIR(
            kernel,
            IRDumpPoint.AfterBackendTransforms,
            new CompilationProperties(OptimizationLevel: level),
            backend);
        Assert.Contains("internal global i32 zeroinitializer ; local", ir);
        Assert.DoesNotContain("alloca i32, i32 %", ir);
    }

    /// <summary>
    /// A constant length of zero or below is not a runtime length: it is reported
    /// with the length, at the allocation.
    /// </summary>
    [Theory]
    [InlineData(nameof(ZeroExtentKernel), BackendType.CPU, 0)]
    [InlineData(nameof(ZeroExtentKernel), BackendType.Cuda, 0)]
    [InlineData(nameof(ZeroExtentKernel), BackendType.Metal, 0)]
    [InlineData(nameof(ZeroLengthKernel), BackendType.CPU, 0)]
    [InlineData(nameof(ZeroLengthKernel), BackendType.Cuda, 0)]
    [InlineData(nameof(NegativeLengthKernel), BackendType.CPU, -1)]
    [InlineData(nameof(NegativeLengthKernel), BackendType.Metal, -1)]
    public void NonPositiveLength_ReportsTheLength(
        string name,
        BackendType backend,
        int length)
    {
        var kernel = GetKernel(typeof(LocalMemoryPerThreadIRTests), name);
        using var helper = new CompilationHelper(backend);
        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GetNormalizedIR(
                kernel,
                IRDumpPoint.AfterBackendTransforms,
                backend: backend));
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains($"must be positive, but it is {length}", exception.Message);
        Assert.DoesNotContain("compile-time constant", exception.Message);
    }

    /// <summary>
    /// A length or an extent that is not a compile-time constant is reported
    /// as an unsupported construct at the allocation instead of an internal
    /// compiler error.
    /// </summary>
    [Theory]
    [InlineData(nameof(RuntimeLengthKernel), BackendType.CPU)]
    [InlineData(nameof(RuntimeLengthKernel), BackendType.Metal)]
    [InlineData(nameof(RuntimeLengthKernel), BackendType.Cuda)]
    [InlineData(nameof(RuntimeLengthKernel), BackendType.ROCm)]
    [InlineData(nameof(RuntimeLengthKernel), BackendType.OpenCL)]
    [InlineData(nameof(RuntimeExtentKernel), BackendType.CPU)]
    [InlineData(nameof(RuntimeExtentKernel), BackendType.Metal)]
    [InlineData(nameof(RuntimeExtentKernel), BackendType.Cuda)]
    [InlineData(nameof(RuntimeExtentKernel), BackendType.ROCm)]
    [InlineData(nameof(RuntimeExtentKernel), BackendType.OpenCL)]
    public void RuntimeLength_ReportsUnsupportedConstruct(
        string name,
        BackendType backend)
    {
        var kernel = GetKernel(typeof(LocalMemoryPerThreadIRTests), name);
        using var helper = new CompilationHelper(backend);
        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GetNormalizedIR(
                kernel,
                IRDumpPoint.AfterBackendTransforms,
                backend: backend));
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("compile-time constant", exception.Message);
        Assert.Contains("local memory per thread", exception.Message);

        // The allocation is located: at the call of the kernel for a length, and at
        // the library helper that creates the allocation for an extent, whose
        // allocation is created inside of it
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        string expectedFile = name == nameof(RuntimeLengthKernel)
            ? "LocalMemoryPerThreadIRTests.cs"
            : "Group.cs";
        Assert.Equal(expectedFile, Path.GetFileName(location.FileName));
    }
}

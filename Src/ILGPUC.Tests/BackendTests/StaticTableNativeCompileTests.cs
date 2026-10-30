// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticTableNativeCompileTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using ILGPUC.Tests.NonKernelTests;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Compiles the read-only tables of static arrays with the native compilers of the
/// targets (skipped if a compiler is not available): the declarations of the tables
/// in constant and global memory, with primitive, structure and half elements.
/// </summary>
public sealed class StaticTableNativeCompileTests
{
    private static readonly CompilationProperties InlineArrays =
        new(ArrayMode: ArrayMode.InlineMutableStaticArrays);

    private async Task Tables_CompileNatively(BackendType backend)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");
        using var helper = new CompilationHelper(backend);
        foreach (var name in new[]
        {
            nameof(StaticTableCases.IndexKernel),
            nameof(StaticTableCases.TwoLoadSitesKernel),
            nameof(StaticTableCases.StructKernel),
            nameof(StaticTableCases.GridKernel),
            nameof(StaticTableCases.HalfKernel),
            nameof(StaticTableCases.LargeKernel),
            nameof(StaticTableCases.ReadingHelperKernel),
            nameof(StaticTableCases.TransitiveReadingHelperKernel),
            nameof(StaticTableCases.SharedHelperKernel),
            nameof(StaticTableCases.MergingKernel),
            nameof(StaticTableCases.CopyLimitHelperKernel),
            nameof(StaticTableCases.IndexAndPassKernel),
        }.Concat(backend is not BackendType.OpenCL
            // Half values of 20,000 bytes that are only indexed (OpenCL would copy them)
            ? new[] { nameof(StaticTableCases.HalfLargeKernel) }
            : [])
        .Concat(backend is BackendType.Cuda or BackendType.ROCm
            // The table of 80,000 bytes is not copied for every thread: the methods
            // take a pointer view of the read-only data (Metal and OpenCL reject
            // recursion, pointers into local memory that are passed to methods and
            // copies of more than 16 KiB)
            ? new[]
            {
                nameof(StaticTableCases.ElementReadingHelperKernel),
                nameof(StaticTableCases.StructFieldHelperKernel),
                nameof(StaticTableCases.GridElementHelperKernel),
                nameof(StaticTableCases.HalfReadingHelperKernel),
                nameof(StaticTableCases.HalfElementHelperKernel),
                nameof(StaticTableCases.LargeElementHelperKernel),
                nameof(StaticTableCases.LargeInElementHelperKernel),
                nameof(StaticTableCases.ReadThroughReturnedArrayKernel),
                nameof(StaticTableCases.RecursiveReadingHelperKernel),
                nameof(StaticTableCases.LargeReadingHelperKernel),
                nameof(StaticTableCases.OverCopyLimitHelperKernel),
            }
            : []))
        {
            var kernel = typeof(StaticTableCases).GetMethod(
                name,
                BindingFlags.Public | BindingFlags.Static)!;
            foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
            {
                var result = await AssertionRecorder.RunAsync(() =>
                    helper.CompileToNativeAsync(
                        kernel,
                        backend,
                        InlineArrays with { OptimizationLevel = level }));
                Assert.NotNull(result);
                Assert.True(result!.Success, $"{name} at {level}: {result.StdErr}");
            }
        }
    }

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_Tables_CompileNatively() =>
        Tables_CompileNatively(BackendType.Metal);

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_Tables_CompileNatively() =>
        Tables_CompileNatively(BackendType.Cuda);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_Tables_CompileNatively() =>
        Tables_CompileNatively(BackendType.ROCm);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_Tables_CompileNatively() =>
        Tables_CompileNatively(BackendType.OpenCL);

    private async Task StructuresHoldingTables_CompileNatively(BackendType backend)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");
        using var helper = new CompilationHelper(backend);
        var structures = typeof(StaticArrayProbeTests.StructureKernels);
        var stores = typeof(StaticArrayProbeTests.StoreKernels);
        foreach (var (type, name, properties) in new[]
        {
            // A table and the output view in one structure, tuple or closure
            (structures, nameof(StaticArrayProbeTests.StructureKernels.D1_DecoderLoop),
                new CompilationProperties()),
            (structures, nameof(StaticArrayProbeTests.StructureKernels.D3_PairSelect),
                new CompilationProperties()),
            (structures, nameof(StaticArrayProbeTests.StructureKernels.D4_TupleLoop),
                new CompilationProperties()),
            (structures,
                nameof(StaticArrayProbeTests.StructureKernels
                    .D6_ClosureCapturesTableAndOutput),
                new CompilationProperties()),
            // Helpers that take the references of different fields and of locals
            (structures,
                nameof(StaticArrayProbeTests.StructureKernels
                    .FRX1_RefIntHelperFieldAndLocal),
                new CompilationProperties()),
            (structures,
                nameof(StaticArrayProbeTests.StructureKernels
                    .FRX2_RefIntHelperTwoFields),
                new CompilationProperties()),
            (structures,
                nameof(StaticArrayProbeTests.StructureKernels
                    .FRX3_ConditionalRefField),
                new CompilationProperties()),
            (structures,
                nameof(StaticArrayProbeTests.StructureKernels
                    .FRX4_InIntHelperFieldAndLocal),
                new CompilationProperties()),
            (structures,
                nameof(StaticArrayProbeTests.StructureKernels
                    .FRX5_DecoderPositionHelper),
                new CompilationProperties()),
            (stores, nameof(StaticArrayProbeTests.StoreKernels.V03_CtxByValueNoInline),
                InlineArrays),
            (stores, nameof(StaticArrayProbeTests.StoreKernels.V04_CtxByRefNoInline),
                InlineArrays),
            (stores, nameof(StaticArrayProbeTests.StoreKernels.V05_CursorLoopCarried),
                InlineArrays),
            (stores, nameof(StaticArrayProbeTests.StoreKernels.V06_CtxSelect),
                InlineArrays),
            (stores,
                nameof(StaticArrayProbeTests.StoreKernels.V08_IntFieldOfTableStruct),
                InlineArrays),
            (stores,
                nameof(StaticArrayProbeTests.StoreKernels
                    .V19_WritesBufferThroughOutOfTableStruct),
                InlineArrays),
        })
        {
            var kernel = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!;
            foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
            {
                var result = await AssertionRecorder.RunAsync(() =>
                    helper.CompileToNativeAsync(
                        kernel,
                        backend,
                        properties with { OptimizationLevel = level }));
                Assert.NotNull(result);
                Assert.True(result!.Success, $"{name} at {level}: {result.StdErr}");
            }
        }
    }

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_StructuresHoldingTables_CompileNatively() =>
        StructuresHoldingTables_CompileNatively(BackendType.Metal);

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_StructuresHoldingTables_CompileNatively() =>
        StructuresHoldingTables_CompileNatively(BackendType.Cuda);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_StructuresHoldingTables_CompileNatively() =>
        StructuresHoldingTables_CompileNatively(BackendType.ROCm);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_StructuresHoldingTables_CompileNatively() =>
        StructuresHoldingTables_CompileNatively(BackendType.OpenCL);

    /// <summary>
    /// Kernels whose methods load a table themselves and return it, or return a
    /// box holding a table: the return types of the methods are views of local
    /// memory, so that the tables they return have to have the same types. The
    /// helper that returns a reference to an element of the table is only
    /// expressible where the targets pass pointer views of the read-only data;
    /// Metal and OpenCL reject it with ILGPU1200 (see StaticArrayTests).
    /// </summary>
    private async Task ReturnedTables_CompileNatively(BackendType backend)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");
        using var helper = new CompilationHelper(backend);
        var kernels = new List<(Type Type, string Name)>
        {
            (typeof(StaticArrayTests.FlowKernels),
                nameof(StaticArrayTests.FlowKernels.ReadsThroughOwnTableGetter)),
            (typeof(StaticArrayProbeTests.StoreKernels),
                nameof(StaticArrayProbeTests.StoreKernels.V15_OwnBoxRead)),
        };
        if (backend is BackendType.Cuda or BackendType.ROCm)
        {
            kernels.Add((
                typeof(StaticArrayTests.FlowKernels),
                nameof(StaticArrayTests.FlowKernels.ReadsThroughOwnTableGetters)));
        }
        foreach (var (type, name) in kernels)
        {
            var kernel = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!;
            foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
            {
                var result = await AssertionRecorder.RunAsync(() =>
                    helper.CompileToNativeAsync(
                        kernel,
                        backend,
                        InlineArrays with { OptimizationLevel = level }));
                Assert.NotNull(result);
                Assert.True(result!.Success, $"{name} at {level}: {result.StdErr}");
            }
        }
    }

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_ReturnedTables_CompileNatively() =>
        ReturnedTables_CompileNatively(BackendType.Metal);

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_ReturnedTables_CompileNatively() =>
        ReturnedTables_CompileNatively(BackendType.Cuda);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_ReturnedTables_CompileNatively() =>
        ReturnedTables_CompileNatively(BackendType.ROCm);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_ReturnedTables_CompileNatively() =>
        ReturnedTables_CompileNatively(BackendType.OpenCL);
}

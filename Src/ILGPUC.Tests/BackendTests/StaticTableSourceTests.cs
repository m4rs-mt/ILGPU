// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticTableSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the source that every backend generates for the read-only tables of static
/// arrays: one declaration per module, in the constant memory of the target, or in
/// global memory if the tables exceed its limit.
/// </summary>
public sealed class StaticTableSourceTests
{
    private static readonly CompilationProperties InlineArrays =
        new(ArrayMode: ArrayMode.InlineMutableStaticArrays);

    private static string Generate(
        string kernelName,
        BackendType backend,
        OptimizationLevel level = OptimizationLevel.O1)
    {
        var kernel = typeof(StaticTableCases).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(
            kernel,
            backend,
            InlineArrays with { OptimizationLevel = level }).SourceCode;
    }

    public static TheoryData<BackendType, OptimizationLevel> Backends
    {
        get
        {
            var data = new TheoryData<BackendType, OptimizationLevel>();
            foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O1 })
            {
                data.Add(BackendType.CPU, level);
                data.Add(BackendType.Metal, level);
                data.Add(BackendType.Cuda, level);
                data.Add(BackendType.ROCm, level);
                data.Add(BackendType.OpenCL, level);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public void Table_IsDeclaredOnceAsReadOnlyData(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(
            nameof(StaticTableCases.TwoLoadSitesKernel),
            backend,
            level);

        string declaration = backend switch
        {
            BackendType.CPU =>
                @"private static readonly int\[\] _table_\d+ = PinTable\(new int\[\]",
            BackendType.Metal => @"constant int global_\d+\[100\] =",
            BackendType.Cuda or BackendType.ROCm =>
                @"__constant__ int global_\d+\[100\] =",
            _ => @"constant int global_\d+\[100\] =",
        };
        Assert.Single(Regex.Matches(source, declaration));

        // The contents are emitted once: no store per element and load site
        Assert.Contains("9801", source);
        Assert.Single(Regex.Matches(source, @"\b9801\b"));
        Assert.DoesNotMatch(@"\w+\[99\] = ", source);

        // The length is a compile-time constant
        Assert.DoesNotMatch(@"(?i)\bnew int\[100\]", source);
    }

    [Theory]
    [MemberData(nameof(Backends))]
    public void StructTable_UsesStructLiterals(
        BackendType backend,
        OptimizationLevel level)
    {
        var source = Generate(nameof(StaticTableCases.StructKernel), backend, level);

        Assert.Contains("1099511627776", source);
        if (backend == BackendType.CPU)
            Assert.Matches(@"new struct_\d+ \{ Field0 = 1, ", source);
        else
            Assert.Matches(@"\{ 1, ", source);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void MultiDimensionalTable_HasConstantLengths(BackendType backend)
    {
        var source = Generate(nameof(StaticTableCases.GridKernel), backend);

        // All 6 elements of the 2 x 3 table in row-major order
        Assert.Matches(
            backend == BackendType.CPU
                ? @"_table_\d+ = PinTable\(new int\[\]"
                : @"global_\d+\[6\] =",
            source);
        Assert.Contains("1, 2, 3, 4, 5, 6", source);
    }

    [Theory]
    [InlineData(BackendType.Cuda, "__device__ int")]
    [InlineData(BackendType.ROCm, "__device__ int")]
    [InlineData(BackendType.OpenCL, "global int")]
    [InlineData(BackendType.Metal, "constant int")]
    public void LargeTable_FallsBackToGlobalMemory(BackendType backend, string keyword)
    {
        var source = Generate(nameof(StaticTableCases.LargeKernel), backend);

        Assert.Matches($@"{keyword} global_\d+\[20000\] =", source);
        Assert.DoesNotContain("__constant__ int global", source);
        Assert.Contains("59998", source);
    }

    [Fact]
    public void LargeTable_OnCpu_IsAStaticArray()
    {
        var source = Generate(nameof(StaticTableCases.LargeKernel), BackendType.CPU);

        Assert.Matches(@"private static readonly int\[\] _table_\d+ = ", source);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    public void HalfTable_IsReadOnlyData(BackendType backend)
    {
        var source = Generate(nameof(StaticTableCases.HalfKernel), backend);

        Assert.Matches(
            backend == BackendType.CPU
                ? @"_table_\d+ = PinTable"
                : @"constant half global_\d+\[3\] =",
            source);
    }

    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void HalfTable_OnCudaAndROCm_HoldsBitPatterns(BackendType backend)
    {
        var source = Generate(nameof(StaticTableCases.HalfKernel), backend);

        // The half literals are calls, which cannot initialize read-only data: the
        // table holds the bit patterns of its values and is viewed as half values
        Assert.Matches(
            @"(?m)^__constant__ unsigned short global_\d+\[3\] = " +
            @"\{\s+0x3E00, 0x4100, 0x4300,",
            source);
        Assert.Matches(@"\(__half\*\)global_\d+", source);
        Assert.DoesNotContain("__ushort_as_half", source, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"_storage\[", source);
    }

    [Theory]
    [InlineData(nameof(StaticTableCases.HalfReadingHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.HalfReadingHelperKernel), BackendType.ROCm)]
    [InlineData(nameof(StaticTableCases.HalfElementHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.HalfElementHelperKernel), BackendType.ROCm)]
    public void HalfTablePassedToHelpers_OnCudaAndROCm_IsReadOnlyData(
        string kernel,
        BackendType backend)
    {
        var source = Generate(kernel, backend);

        // The method receives a view of the bit patterns as half values, or the
        // address of an element of them, and the table has no copy per thread
        Assert.DoesNotMatch(@"_storage\[", source);
        Assert.Single(Regex.Matches(source, @"(?m)^__constant__ unsigned short global_"));
        Assert.Matches(@"method_\w+\((\(struct_\d+\)\{ )?\(__half\*\)global_\d+", source);
    }

    [Theory]
    [InlineData(nameof(StaticTableCases.StructFieldHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.StructFieldHelperKernel), BackendType.ROCm)]
    [InlineData(nameof(StaticTableCases.GridElementHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.GridElementHelperKernel), BackendType.ROCm)]
    public void ElementOfStructOrGridTable_PassedToHelper_IsReadOnlyData(
        string kernel,
        BackendType backend)
    {
        var source = Generate(kernel, backend);

        Assert.DoesNotMatch(@"_storage\[", source);
        Assert.Single(Regex.Matches(source, @"(?m)^__constant__ \w+ global_\d+\["));
    }

    [Fact]
    public void HalfTable_OnOpenCL_IsInitializedPerThread()
    {
        var source = Generate(nameof(StaticTableCases.HalfKernel), BackendType.OpenCL);

        Assert.DoesNotMatch(@"constant \w+ global_\d+\[3\]", source);
        Assert.Matches(@"half global_\d+(_storage)?\[\d+\] = ", source);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void HalfTableAbove16KiB_ThatIsOnlyIndexed_IsReadOnlyData(BackendType backend)
    {
        // 20,000 bytes of half values, indexed only: no copy per thread
        var source = Generate(nameof(StaticTableCases.HalfLargeKernel), backend);

        Assert.DoesNotMatch(@"_storage\[", source);
        Assert.DoesNotMatch(@"_table_\d+\.AsSpan\(\)\.CopyTo", source);
        Assert.Matches(
            backend switch
            {
                BackendType.CPU => @"_table_\d+ = PinTable",
                BackendType.Metal => @"(?m)^constant half global_\d+\[10000\] = ",
                _ => @"(?m)^__constant__ unsigned short global_\d+\[10000\] = ",
            },
            source);
    }

    [Fact]
    public void HalfTableAbove16KiB_OnOpenCL_IsAnError()
    {
        var exception = Assert.Throws<KernelCompilationException>(() =>
            Generate(nameof(StaticTableCases.HalfLargeKernel), BackendType.OpenCL));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("20000 bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("half", exception.Message, StringComparison.Ordinal);
        AssertOnlyTheViewAdvice(exception);
        AssertAtTheUse(exception, "(float)HalfLarge[");
    }

    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void StructTableWithHalfFieldsAbove16KiB_IsAnError(BackendType backend)
    {
        // Structures with half fields cannot hold the bit patterns of the values: the
        // copy per thread of these targets is limited like every other copy
        var exception = Assert.Throws<KernelCompilationException>(() =>
            Generate(nameof(StaticTableCases.HalfEntryLargeKernel), backend));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("20000 bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("half", exception.Message, StringComparison.Ordinal);
        AssertOnlyTheViewAdvice(exception);
        AssertAtTheUse(exception, "HalfEntries[");
    }

    [Fact]
    public void StructTableWithHalfFields_OnMetal_IsReadOnlyData()
    {
        var source = Generate(
            nameof(StaticTableCases.HalfEntryLargeKernel),
            BackendType.Metal);

        Assert.DoesNotMatch(@"_storage\[", source);
        Assert.Matches(@"(?m)^constant struct_\d+ global_\d+\[2500\] = ", source);
    }

    [Theory]
    [InlineData(nameof(StaticTableCases.ReadingHelperKernel), BackendType.CPU)]
    [InlineData(nameof(StaticTableCases.RecursiveReadingHelperKernel), BackendType.CPU)]
    [InlineData(nameof(StaticTableCases.ReadingHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.RecursiveReadingHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.SharedHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.ReadingHelperKernel), BackendType.ROCm)]
    [InlineData(nameof(StaticTableCases.SharedHelperKernel), BackendType.ROCm)]
    public void TableOnlyReadByHelpers_IsReadOnlyData(string kernel, BackendType backend)
    {
        var source = Generate(kernel, backend);

        // The method that reads the table is not inlined, and the table is still one
        // declaration of read-only data, with no copy per thread
        string declaration = backend == BackendType.CPU
            ? @"private static readonly int\[\] _table_\d+ = PinTable\(new int\[\]"
            : @"(?m)^__constant__ int global_\d+\[100\] = \{\s+0, 1, 4, 9, 16, ";
        Assert.Single(Regex.Matches(source, declaration));
        Assert.Single(Regex.Matches(source, @"\b9801\b"));
        Assert.DoesNotMatch(@"(?m)^\s*(private )?int global_\d+_storage\[101\]", source);
        Assert.DoesNotMatch(@"_table_\d+\.AsSpan\(\)\.CopyTo", source);

        // Cuda and ROCm pass the read-only data to the method as the pointer view of
        // a local array
        if (backend is BackendType.Cuda or BackendType.ROCm)
            Assert.Matches(@"\(struct_\d+\)\{ global_\d+, 100L? \}", source);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void LargeTableOnlyReadByHelpers_IsReadOnlyData(BackendType backend)
    {
        var source = Generate(nameof(StaticTableCases.LargeReadingHelperKernel), backend);

        // The table of 80,000 bytes is passed to the method without a copy per thread
        string declaration = backend == BackendType.CPU
            ? @"private static readonly int\[\] _table_\d+ = PinTable\(new int\[\]"
            : @"(?m)^__device__ int global_\d+\[20000\] = \{\s+1, 4, ";
        Assert.Single(Regex.Matches(source, declaration));
        Assert.DoesNotMatch(@"_storage\[", source);
        Assert.DoesNotMatch(@"_table_\d+\.AsSpan\(\)\.CopyTo", source);
    }

    [Theory]
    [InlineData(nameof(StaticTableCases.LargeElementHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.LargeElementHelperKernel), BackendType.ROCm)]
    [InlineData(nameof(StaticTableCases.LargeInElementHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.LargeInElementHelperKernel), BackendType.ROCm)]
    public void ElementAddressOfLargeTable_OnPointerViewTargets_IsReadOnlyData(
        string kernel,
        BackendType backend)
    {
        var source = Generate(kernel, backend);

        // The address of an element goes to the method that is not inlined, and the
        // table of 80,000 bytes has no copy per thread
        Assert.DoesNotMatch(@"_storage\[", source);
        Assert.Single(Regex.Matches(
            source,
            @"(?m)^__device__ int global_\d+\[20000\] = "));
        Assert.Matches(@"method_\w+\(global_\d+ \+ ", source);
    }

    [Theory]
    [InlineData(nameof(StaticTableCases.LargeElementHelperKernel), BackendType.Metal)]
    [InlineData(nameof(StaticTableCases.LargeElementHelperKernel), BackendType.OpenCL)]
    [InlineData(nameof(StaticTableCases.LargeInElementHelperKernel), BackendType.Metal)]
    [InlineData(nameof(StaticTableCases.LargeInElementHelperKernel), BackendType.OpenCL)]
    public void ElementAddressOfLargeTable_OnTypedAddressSpaces_IsAnError(
        string kernel,
        BackendType backend)
    {
        var exception = Assert.Throws<KernelCompilationException>(() =>
            Generate(kernel, backend));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("80000 bytes", exception.Message, StringComparison.Ordinal);
        AssertAtTheUse(exception, "Large[index % 100]");
    }

    [Theory]
    [InlineData(BackendType.Metal, 4096, true)]
    [InlineData(BackendType.OpenCL, 4096, true)]
    [InlineData(BackendType.Cuda, 4096, true)]
    [InlineData(BackendType.ROCm, 4096, true)]
    [InlineData(BackendType.Metal, 4097, false)]
    [InlineData(BackendType.OpenCL, 4097, false)]
    [InlineData(BackendType.Cuda, 4097, false)]
    [InlineData(BackendType.ROCm, 4097, false)]
    public void MergedTable_IsLimitedTo16KiB_OnEveryGpuBackend(
        BackendType backend,
        int numElements,
        bool accepted)
    {
        // Exactly 16 KiB of a copy per thread is accepted, one element more is not
        string kernel = numElements == 4096
            ? nameof(StaticTableCases.MergedCopyLimitKernel)
            : nameof(StaticTableCases.MergedOverCopyLimitKernel);
        if (accepted)
        {
            var source = Generate(kernel, backend);
            Assert.Matches(@"int global_\d+(_storage)?\[\d+\] = ", source);
        }
        else
        {
            var exception = Assert.Throws<KernelCompilationException>(() =>
                Generate(kernel, backend));
            Assert.Contains("16388 bytes", exception.Message, StringComparison.Ordinal);
            AssertAtTheUse(exception, "index % 2 == 0 ? OverCopyLimit : Cubes");
        }
    }

    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void MergedLargeTables_AreAnErrorOnEveryGpuBackend(BackendType backend)
    {
        // Arrays that merge tables follow the types of local arrays, so that every
        // thread would hold a copy of 80,000 bytes
        var exception = Assert.Throws<KernelCompilationException>(() =>
            Generate(nameof(StaticTableCases.LargeMergingKernel), backend));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains("80000 bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("merged", exception.Message, StringComparison.Ordinal);
        Assert.Contains(
            "Index the array in the kernel",
            exception.Message,
            StringComparison.Ordinal);
        AssertAtTheUse(exception, "index % 2 == 0 ? Large : LargeOther");
    }

    [Fact]
    public void MergedLargeTables_OnCpu_AreCopied()
    {
        var source = Generate(
            nameof(StaticTableCases.LargeMergingKernel),
            BackendType.CPU);

        Assert.Contains(".AsSpan().CopyTo(new Span<int>(", source);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void TableThatIsIndexedAndPassed_IsOneReadOnlyDeclaration(BackendType backend)
    {
        var source = Generate(nameof(StaticTableCases.IndexAndPassKernel), backend);

        // The direct loads and the view that the method receives use the same data
        Assert.Single(Regex.Matches(source, @"\b9801\b"));
        Assert.DoesNotMatch(@"_storage\[", source);
        Assert.DoesNotMatch(@"_table_\d+\.AsSpan\(\)\.CopyTo", source);
    }

    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    public void TableReadByHelpers_OnTypedAddressSpaces_IsInitializedPerThread(
        BackendType backend)
    {
        var source = Generate(nameof(StaticTableCases.SharedHelperKernel), backend);

        // The method takes local arrays, and these targets type pointers with their
        // address space: the table is an initialized array of the thread
        Assert.DoesNotMatch(@"(?m)^(constant|global) int ", source);
        Assert.Single(Regex.Matches(source, @"\b9801\b"));
        Assert.Matches(
            @"(?m)^(private |thread )?int global_\d+(_storage)?\[\d+\] = \{",
            source);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void TableThatEscapes_IsInitializedPerThread(BackendType backend)
    {
        var source = Generate(nameof(StaticTableCases.MergingKernel), backend);

        // Arrays merged in conditionals follow the types of local arrays, so that
        // every thread holds an initialized copy of the table
        Assert.DoesNotMatch(
            @"(?m)^(__constant__ |constant |__device__ |global )int ",
            source);
        if (backend == BackendType.CPU)
            Assert.Contains(".AsSpan().CopyTo(new Span<int>(", source);
        else
            Assert.DoesNotContain("private static readonly int[] _table_", source);
        Assert.Contains("9801", source);
        Assert.Contains("117649", source);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(2, 1)]
    public void OpenCLTableOverConstantMemory_UsesProgramScopeGlobals(
        int major,
        int minor)
    {
        var source = GenerateOpenCL(major, minor, nameof(StaticTableCases.LargeKernel));

        Assert.Single(Regex.Matches(
            source,
            @"(?m)^global int global_\d+\[20000\] = \{\s+1, 4, "));
        Assert.DoesNotContain("_storage", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(3, 0)]
    public void OpenCLTableOverConstantMemory_WithoutProgramScopeGlobals_IsRejected(
        int major,
        int minor)
    {
        // OpenCL C 1.x has no program-scope arrays in global memory and OpenCL C 3.0
        // makes them optional: the table would be a copy of 80,000 bytes per thread
        var exception = Assert.Throws<KernelCompilationException>(() =>
            GenerateOpenCL(major, minor, nameof(StaticTableCases.LargeKernel)));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains(
            "StaticTableCases.Large",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains("80000 bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("16384 bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("program-scope", exception.Message, StringComparison.Ordinal);
        AssertOnlyTheViewAdvice(exception);
        AssertAtTheUse(exception, "Large[index * 97 % Large.Length]");
    }

    [Theory]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    public void CopiedTableAbove16KiB_IsAnError(BackendType backend)
    {
        var exception = Assert.Throws<KernelCompilationException>(() =>
            Generate(nameof(StaticTableCases.LargeReadingHelperKernel), backend));

        // The table is passed to a method that is not inlined and has no read-only
        // type on these targets: ILGPU1200 at the use in the kernel, with the reason
        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains(
            "StaticTableCases.Large",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains("80000 bytes", exception.Message, StringComparison.Ordinal);
        Assert.Contains("not inline", exception.Message, StringComparison.Ordinal);
        Assert.Contains(
            "Index the array in the kernel",
            exception.Message,
            StringComparison.Ordinal);
        AssertAtTheUse(exception, "Sum(Large, index % 100)");
    }

    [Theory]
    [InlineData(BackendType.Metal, 4096, true)]
    [InlineData(BackendType.OpenCL, 4096, true)]
    [InlineData(BackendType.Metal, 4097, false)]
    [InlineData(BackendType.OpenCL, 4097, false)]
    public void CopiedTable_IsLimitedTo16KiB(
        BackendType backend,
        int numElements,
        bool accepted)
    {
        // Exactly 16 KiB of a copy per thread is accepted, one element more is not
        string kernel = numElements == 4096
            ? nameof(StaticTableCases.CopyLimitHelperKernel)
            : nameof(StaticTableCases.OverCopyLimitHelperKernel);
        if (accepted)
        {
            var source = Generate(kernel, backend);
            Assert.Matches(
                @"(?m)^(private |thread )?int global_\d+(_storage)?\[\d+\] = \{",
                source);
        }
        else
        {
            var exception = Assert.Throws<KernelCompilationException>(() =>
                Generate(kernel, backend));
            Assert.Contains("16388 bytes", exception.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.CPU)]
    public void TableAbove16KiB_OnPointerViewTargets_IsNotAnError(BackendType backend)
    {
        // Cuda, ROCm and the CPU pass the table to the method without a copy
        var source = Generate(
            nameof(StaticTableCases.OverCopyLimitHelperKernel),
            backend);

        Assert.DoesNotMatch(@"_storage\[", source);
    }

    private static string GenerateOpenCL(int major, int minor, string kernelName)
    {
        var kernel = typeof(StaticTableCases).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        using var helper = new CompilationHelper(BackendType.OpenCL);
        return helper.GenerateBackendCode(
            kernel,
            BackendType.OpenCL,
            new OpenCLIntelBackend(major, minor),
            InlineArrays).SourceCode;
    }

    /// <summary>
    /// Asserts that the message only advises to pass the data in an ArrayView: the kernel
    /// indexes the table already, so indexing it in the kernel does not help.
    /// </summary>
    private static void AssertOnlyTheViewAdvice(KernelCompilationException exception)
    {
        Assert.Contains("ArrayView", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "Index the array",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Asserts that the error is located at the line of the kernel that uses the table.
    /// </summary>
    private static void AssertAtTheUse(
        KernelCompilationException exception,
        string expectedText)
    {
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal("StaticTableCases.cs", Path.GetFileName(location.FileName));
        Assert.True(File.Exists(location.FileName), location.FileName);
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(expectedText, line, StringComparison.Ordinal);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticTableIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests the IR of the read-only tables of static arrays: a module-level global with
/// constant contents that the frontend creates once per module and that the backend
/// pipeline places in the memory of the target.
/// </summary>
public sealed class StaticTableIRTests(ITestOutputHelper output)
    : CompilationTestBase(output)
{
    private static readonly CompilationProperties InlineArrays =
        new(ArrayMode: ArrayMode.InlineMutableStaticArrays);

    private static MethodInfo GetKernel(string name) =>
        typeof(StaticTableCases).GetMethod(
            name,
            BindingFlags.Public | BindingFlags.Static)!;

    private string Dump(
        string kernel,
        IRDumpPoint point,
        BackendType backend = BackendType.CPU) =>
        DumpIRString(GetKernel(kernel), point, InlineArrays, backend);

    private static int CountStores(string ir) =>
        ir.Split('\n').Count(line => line.TrimStart().StartsWith("store "));

    private static string[] GetTableGlobals(string ir) =>
        ir.Split('\n').Where(line => line.Contains("; table ")).ToArray();

    [Fact]
    public void Table_IsOneGlobalWithNoStoresPerElement()
    {
        var ir = Dump(
            nameof(StaticTableCases.TwoLoadSitesKernel),
            IRDumpPoint.AfterFrontend);

        // One global with the contents of the table, however often it is loaded,
        // instead of a local array with 100 stores per load
        var global = Assert.Single(GetTableGlobals(ir));
        Assert.Contains("[100 x i32]", global);
        Assert.Contains("table StaticTableCases.Squares", global);
        Assert.DoesNotContain("store i32 9801", ir);
    }

    [Fact]
    public void MultiDimensionalTable_IsOneFlatGlobal()
    {
        var ir = Dump(nameof(StaticTableCases.GridKernel), IRDumpPoint.AfterFrontend);

        var global = Assert.Single(GetTableGlobals(ir));
        Assert.Contains("[6 x i32]", global);
    }

    [Fact]
    public void StructTable_HasStructureElements()
    {
        var ir = Dump(nameof(StaticTableCases.StructKernel), IRDumpPoint.AfterFrontend);

        var global = Assert.Single(GetTableGlobals(ir));
        Assert.Contains("[3 x %struct.1]", global);
        Assert.DoesNotContain("store %struct.1", ir);
    }

    [Theory]
    [InlineData(BackendType.CPU, "constant")]
    [InlineData(BackendType.Metal, "constant")]
    [InlineData(BackendType.Cuda, "constant")]
    [InlineData(BackendType.ROCm, "constant")]
    [InlineData(BackendType.OpenCL, "constant")]
    public void IndexedTable_IsPlacedInConstantMemory(BackendType backend, string space)
    {
        var ir = Dump(
            nameof(StaticTableCases.TwoLoadSitesKernel),
            IRDumpPoint.AfterBackendTransforms,
            backend);

        var global = Assert.Single(GetTableGlobals(ir));
        Assert.Contains($"; {space} ;", global);
        Assert.True(CountStores(ir) < 10, "No store per element of the table");
    }

    [Theory]
    [InlineData(BackendType.Cuda, "global")]
    [InlineData(BackendType.ROCm, "global")]
    [InlineData(BackendType.OpenCL, "global")]
    [InlineData(BackendType.Metal, "constant")]
    [InlineData(BackendType.CPU, "constant")]
    public void LargeTable_FallsBackToGlobalMemory(BackendType backend, string space)
    {
        var ir = Dump(
            nameof(StaticTableCases.LargeKernel),
            IRDumpPoint.AfterBackendTransforms,
            backend);

        var global = Assert.Single(GetTableGlobals(ir));
        Assert.Contains($"; {space} ;", global);
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    public void MergedTables_BecomeLocalTables(BackendType backend)
    {
        var ir = Dump(
            nameof(StaticTableCases.MergingKernel),
            IRDumpPoint.AfterBackendTransforms,
            backend);

        var globals = GetTableGlobals(ir);
        Assert.Equal(2, globals.Length);
        Assert.All(globals, global => Assert.Contains("; local ;", global));
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    public void ElementAddressPassedToHelper_BecomesLocalTable(BackendType backend)
    {
        var ir = Dump(
            nameof(StaticTableCases.ElementReadingHelperKernel),
            IRDumpPoint.AfterBackendTransforms,
            backend);

        // Pointers to elements are typed as pointers to local memory
        var global = Assert.Single(GetTableGlobals(ir));
        Assert.Contains("; local ;", global);
    }

    [Theory]
    [InlineData(nameof(StaticTableCases.ElementReadingHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.ElementReadingHelperKernel), BackendType.ROCm)]
    [InlineData(nameof(StaticTableCases.LargeInElementHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.LargeInElementHelperKernel), BackendType.ROCm)]
    public void ElementAddressPassedToHelper_OnPointerViewTargets_StaysReadOnlyData(
        string kernel,
        BackendType backend)
    {
        var ir = Dump(kernel, IRDumpPoint.AfterBackendTransforms, backend);

        // The generic pointers of the target take the address of an element of the
        // read-only data: there is no copy per thread
        var global = Assert.Single(GetTableGlobals(ir));
        Assert.DoesNotContain("; local ;", global);
        Assert.Contains("call ", ir);
    }

    [Theory]
    [InlineData(nameof(StaticTableCases.ReadingHelperKernel), BackendType.CPU)]
    [InlineData(nameof(StaticTableCases.TransitiveReadingHelperKernel), BackendType.CPU)]
    [InlineData(nameof(StaticTableCases.RecursiveReadingHelperKernel), BackendType.CPU)]
    [InlineData(nameof(StaticTableCases.SharedHelperKernel), BackendType.CPU)]
    [InlineData(nameof(StaticTableCases.ReadingHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.TransitiveReadingHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.RecursiveReadingHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.SharedHelperKernel), BackendType.Cuda)]
    [InlineData(nameof(StaticTableCases.ReadingHelperKernel), BackendType.ROCm)]
    [InlineData(nameof(StaticTableCases.SharedHelperKernel), BackendType.ROCm)]
    public void TableOnlyReadByHelpers_StaysInConstantMemory(
        string kernel,
        BackendType backend)
    {
        var ir = Dump(kernel, IRDumpPoint.AfterBackendTransforms, backend);

        // The helper is not inlined, and the table has no copy per thread
        Assert.Contains("call ", ir);
        var global = Assert.Single(GetTableGlobals(ir));
        Assert.Contains("; constant ;", global);
    }

    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void TableReadByHelpers_OnGenericPointers_IsPassedAsViewOfLocalArrays(
        BackendType backend)
    {
        var ir = Dump(
            nameof(StaticTableCases.ReadingHelperKernel),
            IRDumpPoint.AfterBackendTransforms,
            backend);

        // The method takes a view of a local array: the call passes the read-only
        // data of the table as such a view, which the generic pointers accept
        Assert.Contains("addrspacecast", ir);
        Assert.Contains("; constant ;", Assert.Single(GetTableGlobals(ir)));
    }

    [Theory]
    [InlineData(BackendType.Cuda, "global")]
    [InlineData(BackendType.ROCm, "global")]
    [InlineData(BackendType.CPU, "constant")]
    public void LargeTableOnlyReadByHelpers_StaysInReadOnlyMemory(
        BackendType backend,
        string space)
    {
        var ir = Dump(
            nameof(StaticTableCases.LargeReadingHelperKernel),
            IRDumpPoint.AfterBackendTransforms,
            backend);

        Assert.Contains("call ", ir);
        Assert.Contains($"; {space} ;", Assert.Single(GetTableGlobals(ir)));
    }

    [Theory]
    [InlineData(nameof(StaticTableCases.ReadingHelperKernel), BackendType.Metal)]
    [InlineData(nameof(StaticTableCases.ReadingHelperKernel), BackendType.OpenCL)]
    [InlineData(
        nameof(StaticTableCases.TransitiveReadingHelperKernel),
        BackendType.Metal)]
    [InlineData(nameof(StaticTableCases.SharedHelperKernel), BackendType.Metal)]
    [InlineData(nameof(StaticTableCases.SharedHelperKernel), BackendType.OpenCL)]
    public void TableReadByHelpers_OnTypedAddressSpaces_BecomesLocalTable(
        string kernel,
        BackendType backend)
    {
        var ir = Dump(kernel, IRDumpPoint.AfterBackendTransforms, backend);

        // Metal and OpenCL C type pointers with their address spaces, so that a
        // method cannot take a table
        var global = Assert.Single(GetTableGlobals(ir));
        Assert.Contains("; local ;", global);
    }

    [Fact]
    public void TableAccess_UsesElementAddressesOfTheGlobal()
    {
        var ir = Dump(
            nameof(StaticTableCases.IndexKernel),
            IRDumpPoint.AfterBackendTransforms);

        // The view over the table has the constant length of the table, and the loads
        // index it, with no copy of the table
        Assert.Contains("@ilgpu.view.new(ptr @g0, i64 8)", ir);
        Assert.Matches(new Regex(@"getelementptr i32, ptr %\d+, i32 %\d+"), ir);
        Assert.Matches(new Regex(@"mul i32 %\d+, 100"), ir);
        Assert.Matches(new Regex(@"add i32 %\d+, 8"), ir);
    }
}

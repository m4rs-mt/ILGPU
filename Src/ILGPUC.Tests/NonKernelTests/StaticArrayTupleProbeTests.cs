// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticArrayTupleProbeTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tuples that hold a static array and are passed to or returned by methods that are
/// not inlined: a tuple with the table and the output view that a helper reads
/// compiles, a store through the table of a returned tuple is rejected with
/// ILGPU1200 at the store, on every backend (the probes with the outcome
/// "compile" must build, those with the outcome "store" are rejected). The
/// frontend of the units before this one does not support tuples as parameters
/// and results of such methods, so the rows start here.
/// </summary>
public sealed class StaticArrayTupleProbeTests
{
    private static unsafe class Kernels
    {
        public static readonly int[] Writable = [1, 2, 3];

        public static void TupleNoInline(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            RunTuple((Writable, data), index);
        }

        public static void ValueTupleReturn(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            TupleGet().Item1[0] = index;
            data[index] = Writable[0];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void RunTuple(
            (int[] Lut, ArrayView1D<int, Stride1D.Dense> Out) tuple,
            int i) => tuple.Out[i] = tuple.Lut[i % 3];

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (int[], int) TupleGet() => (Writable, 1);
    }

    private static readonly CompilationProperties Inline =
        new(ArrayMode: ArrayMode.InlineMutableStaticArrays);

    private static readonly BackendType[] AllBackends =
    [
        BackendType.CPU,
        BackendType.Cuda,
        BackendType.ROCm,
        BackendType.Metal,
        BackendType.OpenCL,
    ];

    private static readonly string[][] Probes =
    [
        ["TupleNoInline", "compile", ""],
        ["ValueTupleReturn", "store", "TupleGet().Item1[0] = index;"],
    ];

    public static TheoryData<string, string, string, BackendType> Rows
    {
        get
        {
            var data = new TheoryData<string, string, string, BackendType>();
            foreach (var probe in Probes)
            {
                foreach (var backend in AllBackends)
                    data.Add(probe[0], probe[1], probe[2], backend);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void Probe_CompilesOrIsRejectedAtTheStore(
        string kernelName,
        string outcome,
        string source,
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;
        if (outcome == "compile")
        {
            var code = helper.GenerateBackendCode(kernel, backend, Inline);
            Assert.False(string.IsNullOrWhiteSpace(code.SourceCode));
            return;
        }

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, Inline));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains(
            outcome == "store"
                ? "Cannot store to an element of the static array"
                : "Cannot use the address of an element of the static array",
            exception.Message,
            StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayTupleProbeTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(source, line, StringComparison.Ordinal);
    }
}

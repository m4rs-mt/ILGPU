// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticArrayNullRefProbeTests.cs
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
/// A table address converted to an integer and added to a null reference with
/// <c>Unsafe.AddByteOffset</c> is reported with ILGPU1200 at the use on every
/// backend: the address leaves the analysis of the stores to static arrays as an
/// integer. The frontend of the units before this one does not support
/// <c>Unsafe.NullRef</c>, so the row starts here.
/// </summary>
public sealed class StaticArrayNullRefProbeTests
{
    private static unsafe class Kernels
    {
        public static readonly int[] Writable = [1, 2, 3];

        public static void AddByteOffsetNullRef(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                nint a = (nint)p;
                Unsafe.AddByteOffset(ref Unsafe.NullRef<int>(), a) = index;
            }
            data[index] = Writable[0];
        }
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
        [
            "AddByteOffsetNullRef",
            "escape",
            "Unsafe.AddByteOffset(ref Unsafe.NullRef<int>(), a) = index;"
        ],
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
    public void Probe_IsRejectedAtTheUse(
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
            nameof(StaticArrayNullRefProbeTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(source, line, StringComparison.Ordinal);
    }
}

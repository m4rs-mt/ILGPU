// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticArrayAsRefProbeTests.cs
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
using System.Collections.Immutable;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Stores to the element of a static array through <c>Unsafe.AsRef</c> of an
/// <c>in</c> reference (a parameter of a helper that is not inlined, a
/// <c>ref readonly</c> local, the <c>ItemRef</c> of an <c>ImmutableArray</c>) are
/// rejected with ILGPU1200 at the store on every backend. The frontend of the units
/// before this one does not support these kernels, so the rows start here.
/// </summary>
public sealed class StaticArrayAsRefProbeTests
{
    private static unsafe class Kernels
    {
        public static readonly int[] Writable = [1, 2, 3];
        public static readonly ImmutableArray<int> Imm = ImmutableArray.Create(1, 2, 3);

        public static void AsRefInHelper(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            WriteIn(in Writable[1], index);
            data[index] = Writable[1];
        }

        public static void AsRefInInlined(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ref readonly int ro = ref Writable[1];
            Unsafe.AsRef(in ro) = index;
            data[index] = Writable[1];
        }

        public static void ImmutableItemRef(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            Unsafe.AsRef(in Imm.ItemRef(0)) = index;
            data[index] = Imm[0];
        }

        public static void ImmutableRefLocalFromItemRef(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            ref readonly int r = ref Imm.ItemRef(index % 3);
            ref int w = ref Unsafe.AsRef(in r);
            w = index;
            data[index] = Imm[0];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void WriteIn(in int x, int v) => Unsafe.AsRef(in x) = v;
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

    private static readonly (string Kernel, string Source)[] Probes =
    [
        ("AsRefInHelper", "Unsafe.AsRef(in x) = v;"),
        ("AsRefInInlined", "Unsafe.AsRef(in ro) = index;"),
        ("ImmutableItemRef", "Unsafe.AsRef(in Imm.ItemRef(0)) = index;"),
        ("ImmutableRefLocalFromItemRef", "w = index;"),
    ];

    public static TheoryData<string, string, BackendType> Rows
    {
        get
        {
            var data = new TheoryData<string, string, BackendType>();
            foreach (var (kernel, source) in Probes)
            {
                foreach (var backend in AllBackends)
                    data.Add(kernel, source, backend);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void Probe_IsRejectedAtTheUse(
        string kernelName,
        string source,
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;
        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, Inline));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains(
            "Cannot store to an element of the static array",
            exception.Message,
            StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayAsRefProbeTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(source, line, StringComparison.Ordinal);
    }
}

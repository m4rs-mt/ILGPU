// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticArrayInlineAsmTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPUC;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.IO;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Inline assembly can read and write through addresses that the analysis of the
/// stores to static arrays (<c>LowerStaticTables</c>) cannot follow, so every way in
/// which the address of a static array reaches it is reported with ILGPU1200 on every
/// backend, with the reason that names the use: the address converted to an integer
/// (at the conversion), the address as an argument of the statement (at the
/// statement), and the address stored to memory that the statement reads (at the
/// store).
/// </summary>
public sealed class StaticArrayInlineAsmTests
{
    public unsafe struct AddressBox
    {
        public int* P;
    }

    public unsafe struct PaddedSlot
    {
        public long Padding;
        public int* Slot;
    }

    private static class Kernels
    {
        public static readonly int[] Writable = [1, 2, 3];

        public static unsafe void WritesThroughAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
                CudaAsm.Emit("st.u32 [%0], %1;", (long)p, (int)index);
            data[index] = Writable[0];
        }

        public static unsafe void ConvertsAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                CudaAsm.Emit("mov.b64 %0, %1;", out long y, (long)p);
                *(int*)y = index;
            }
            data[index] = Writable[0];
        }

        public static unsafe void PassesAddressInStructure(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
                CudaAsm.Emit("st.u32 [%0], %1;", new AddressBox { P = p }, (int)index);
            data[index] = Writable[0];
        }

        public static unsafe void ReadsStoredAddress(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            fixed (int* p = Writable)
            {
                var slot = new PaddedSlot { Slot = p };
                PaddedSlot* address = &slot;
                CudaAsm.Emit("ld.u64 %0, [%1];", out long y, (long)&address->Slot);
                *(int*)y = index;
            }
            data[index] = Writable[0];
        }
    }

    private const string Integer = "an integer or another value that is not a pointer";
    private const string Statement = "an argument of an inline language statement";
    private const string Memory = "stored to memory that the compiler cannot follow";

    private static readonly CompilationProperties Inline =
        new(ArrayMode: ArrayMode.InlineMutableStaticArrays);

    public static TheoryData<string, string, string, BackendType> Rows
    {
        get
        {
            var data = new TheoryData<string, string, string, BackendType>();
            foreach (var backend in new[]
            {
                BackendType.CPU,
                BackendType.Cuda,
                BackendType.ROCm,
                BackendType.Metal,
                BackendType.OpenCL,
            })
            {
                // The conversion to an integer, which the statement then uses
                data.Add(
                    nameof(Kernels.WritesThroughAddress),
                    Integer,
                    "CudaAsm.Emit(\"st.u32 [%0], %1;\", (long)p",
                    backend);
                data.Add(
                    nameof(Kernels.ConvertsAddress),
                    Integer,
                    "CudaAsm.Emit(\"mov.b64 %0, %1;\"",
                    backend);

                // The address as an operand of the statement itself
                data.Add(
                    nameof(Kernels.PassesAddressInStructure),
                    Statement,
                    "CudaAsm.Emit(\"st.u32 [%0], %1;\", new AddressBox",
                    backend);

                // The address in memory that the statement reads
                data.Add(
                    nameof(Kernels.ReadsStoredAddress),
                    Memory,
                    "var slot = new PaddedSlot { Slot = p };",
                    backend);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void AddressReachingInlineAssembly_IsReportedWithItsReason(
        string kernelName,
        string reason,
        string source,
        BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var kernel = typeof(Kernels).GetMethod(kernelName)!;

        var exception = Assert.Throws<KernelCompilationException>(() =>
            helper.GenerateBackendCode(kernel, backend, Inline));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Contains(
            "Cannot use the address of an element of the static array",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(reason, exception.Message, StringComparison.Ordinal);
        var location = Assert.IsAssignableFrom<FileLocation>(exception.Location);
        Assert.Equal(
            nameof(StaticArrayInlineAsmTests) + ".cs",
            Path.GetFileName(location.FileName));
        var line = File.ReadAllLines(location.FileName)[location.StartLine - 1];
        Assert.Contains(source, line, StringComparison.Ordinal);
    }
}

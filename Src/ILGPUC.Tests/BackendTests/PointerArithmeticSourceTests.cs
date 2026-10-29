// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PointerArithmeticSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Reflection;
using Xunit;
using Xunit.Abstractions;
using Match = System.Text.RegularExpressions.Match;
using Regex = System.Text.RegularExpressions.Regex;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks the generated source of pointer arithmetic on pointers into shared
/// and local memory, and of integers that differ per thread and are converted
/// to pointers.
/// </summary>
public sealed unsafe class PointerArithmeticSourceTests(ITestOutputHelper output)
{
    /// <summary>
    /// Pointers into shared memory moved by elements, by bytes and by a native
    /// integer, compared with each other and with null.
    /// </summary>
    internal static void SharedPointersKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var shared = Group.GetSharedMemory<int>(32);
        int g = Group.Index;
        shared[g] = 10 * (g + 1);
        Group.Barrier();
        fixed (int* first = &shared[0])
        {
            int* p = (int*)((byte*)first + 4 * g);
            int* q = first + (3 - g);
            int* u = (int*)((nint)first + 4);
            int* n = (g & 1) == 0 ? p : null;
            data[index] = *p + *q + *u + (n == null ? -1 : (n > first ? 1 : 0));
        }
    }

    /// <summary>
    /// Pointers to a local structure moved by elements, by bytes and by a
    /// native integer, compared with each other and with null.
    /// </summary>
    internal static void LocalPointersKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        int3 t;
        t.A = data[index];
        t.B = 2 * data[index];
        t.C = 3;
        int* first = &t.A;
        int* p = first + (index.X & 1);
        int* q = (int*)((nint)first + 4);
        int* n = (index.X & 1) == 0 ? p : null;
        data[index] = *p + *q + *(int*)((byte*)first + 8) +
            (n == null ? -1 : (n > first ? 1 : 0));
    }

    struct int3
    {
        public int A;
        public int B;
        public int C;
    }

    /// <summary>
    /// Integers that differ per thread are converted to pointers.
    /// </summary>
    internal static void DivergentAddressKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> input,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        fixed (int* first = &input[0])
        {
            long address = (long)first + (long)index.X * 4;
            output[index] = *(int*)address;
        }
    }

    private string Generate(
        string kernelName,
        BackendType backend,
        OptimizationLevel opt)
    {
        var kernel = typeof(PointerArithmeticSourceTests).GetMethod(
            kernelName,
            BindingFlags.NonPublic | BindingFlags.Static)!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(
            kernel,
            backend,
            new CompilationProperties(OptimizationLevel: opt)).SourceCode;
        output.WriteLine(source);
        return source;
    }

    private static readonly Regex PointerVariable = new(@"\b(\w+) \w+\* tmp_\d+;");

    /// <summary>
    /// The backends and kernels whose pointers are checked, and the address
    /// space the pointers keep.
    /// </summary>
    public static TheoryData<BackendType, OptimizationLevel, string, string>
        MovedPointerCases()
    {
        var data = new TheoryData<BackendType, OptimizationLevel, string, string>();
        foreach (var opt in new[]
            { OptimizationLevel.O0, OptimizationLevel.O1, OptimizationLevel.O2 })
        {
            data.Add(
                BackendType.Metal, opt, nameof(SharedPointersKernel), "threadgroup");
            data.Add(BackendType.OpenCL, opt, nameof(SharedPointersKernel), "local");
            data.Add(BackendType.Metal, opt, nameof(LocalPointersKernel), "thread");
            data.Add(
                BackendType.OpenCL, opt, nameof(LocalPointersKernel), "private");
        }
        return data;
    }

    /// <summary>
    /// Pointers that are moved by elements, bytes and native integers, and
    /// compared with null and with each other, keep the address space of the
    /// memory they point into: every pointer variable and the null pointers
    /// they join with are declared in that address space, none of them in global
    /// memory.
    /// </summary>
    [Theory]
    [MemberData(nameof(MovedPointerCases))]
    public void MovedPointers_KeepTheirAddressSpace(
        BackendType backend,
        OptimizationLevel opt,
        string kernelName,
        string addressSpace)
    {
        var source = Generate(kernelName, backend, opt);

        var variables = PointerVariable.Matches(source);
        Assert.NotEmpty(variables);
        foreach (Match variable in variables)
            Assert.Equal(addressSpace, variable.Groups[1].Value);
        Assert.Contains($"(({addressSpace} int*)0)", source);
        Assert.DoesNotContain("device int*)0", source);
        Assert.DoesNotContain("global int*)0", source);
    }

    /// <summary>
    /// An integer that differs per thread, such as the sum of the address of
    /// an element and a multiple of the thread index, is converted to the
    /// pointers of all lanes one by one.
    /// </summary>
    [Theory]
    [InlineData(OptimizationLevel.O0)]
    [InlineData(OptimizationLevel.O1)]
    [InlineData(OptimizationLevel.O2)]
    public void DivergentAddress_ConvertsEveryLane(OptimizationLevel opt)
    {
        var source = Generate(nameof(DivergentAddressKernel), BackendType.CPU, opt);

        Assert.Contains("CPUMathIntrinsics.Convert<long, nint>(", source);
        Assert.Contains("CPUVectorIntrinsics.PointerLoad<int>(", source);
    }
}

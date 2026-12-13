// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableBoxBackendTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Boxed <see cref="Nullable{T}"/> values in generic helpers: a value without a
/// value boxes to null, so the null tests of the box test the hasValue field of
/// the value instead of comparing the address of a local copy with null, and the
/// box holds the underlying value.
/// </summary>
public sealed class NullableBoxBackendTests
{
    /// <summary>
    /// A structure for Nullable values of a structure type.
    /// </summary>
    private struct Pair
    {
        public int A;
        public int B;
    }

    /// <summary>
    /// Generic helpers that box their values.
    /// </summary>
    private static class Helpers
    {
        public static int NullTests<T>(T value)
        {
            int bits = value is null ? 1 : 0;
            if (value is not null)
                bits |= 2;
            bool equal = value == null;
            return equal ? bits | 4 : bits;
        }

        public static long Unbox<T>(T value) => (long)(object)value!;

        public static int UnboxInt<T>(T value) => (int)(object)value!;

        public static int TypeTests<T>(T value)
        {
            int bits = 0;
            if (value!.GetType() == typeof(int))
                bits |= 1;
            if (value.GetType() == typeof(T))
                bits |= 2;
            if (((object)value).GetType() == typeof(int))
                bits |= 4;
            return bits;
        }
    }

    /// <summary>
    /// Kernels that box Nullable values in the helpers.
    /// </summary>
    private static class Kernels
    {
        public static void NullTestKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> flags,
            ArrayView1D<int, Stride1D.Dense> output)
        {
            int flag = flags[index];
            int? a = flag != 0 ? flag : null;
            long? b = flag != 0 ? flag : null;
            Pair? c = flag != 0 ? new Pair { A = flag, B = 1 } : null;
            output[index] = Helpers.NullTests(a) + Helpers.NullTests(b) * 8 +
                Helpers.NullTests(c) * 64;
        }

        public static void UnboxKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> flags,
            ArrayView1D<long, Stride1D.Dense> output)
        {
            int flag = flags[index];
            long? value = flag != 0 ? flag : null;
            output[index] = flag != 0 ? Helpers.Unbox(value) : -1;
        }

        public static void UnboxMismatchKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> flags,
            ArrayView1D<int, Stride1D.Dense> output)
        {
            long? value = flags[index];
            output[index] = Helpers.UnboxInt(value);
        }

        public static void GetTypeKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> flags,
            ArrayView1D<int, Stride1D.Dense> output)
        {
            int flag = flags[index];
            int? a = flag != 0 ? flag : null;
            long? b = flag;
            output[index] = Helpers.TypeTests(a) + Helpers.TypeTests(b) * 8;
        }
    }

    private static readonly string[] KernelNames =
    [
        nameof(Kernels.NullTestKernel),
        nameof(Kernels.UnboxKernel),
        nameof(Kernels.GetTypeKernel),
    ];

    /// <summary>
    /// The null tests read the hasValue field: no local copy of the value remains
    /// whose address they would compare with null. (Without optimizations, the
    /// temporaries of the Nullable constructors remain.)
    /// </summary>
    [Fact]
    public void NullTests_TestHasValue()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var ir = helper.GetNormalizedIR(
            typeof(Kernels).GetMethod(nameof(Kernels.NullTestKernel))!,
            IRDumpPoint.AfterGlobalOpt,
            new CompilationProperties { OptimizationLevel = OptimizationLevel.O2 });

        Assert.DoesNotContain("alloca", ir, StringComparison.Ordinal);
    }

    /// <summary>
    /// The box of a Nullable value holds the underlying value, which unboxing
    /// loads: a 64-bit integer, not the structure of the Nullable value.
    /// </summary>
    [Fact]
    public void Unbox_LoadsUnderlyingValue()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var ir = helper.GetNormalizedIR(
            typeof(Kernels).GetMethod(nameof(Kernels.UnboxKernel))!,
            IRDumpPoint.AfterGlobalOpt);

        Assert.Contains("alloca i64", ir, StringComparison.Ordinal);
        Assert.DoesNotContain("alloca %struct", ir, StringComparison.Ordinal);
    }

    /// <summary>
    /// Unboxing a boxed Nullable value as another type throws in .NET, so it is
    /// rejected as for other boxed value types.
    /// </summary>
    [Fact]
    public void MismatchedUnbox_IsAnInvalidCast()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var exception = Assert.ThrowsAny<Exception>(() =>
            helper.GenerateBackendCode(
                typeof(Kernels).GetMethod(nameof(Kernels.UnboxMismatchKernel))!,
                BackendType.CPU));

        var messages = new List<string>();
        for (var current = exception;
             current is not null;
             current = current.InnerException)
        {
            messages.Add(current.Message);
        }
        Assert.Contains(
            "'InvalidCastException'",
            string.Join("\n", messages),
            StringComparison.Ordinal);
    }

    public static TheoryData<BackendType, OptimizationLevel, string> KernelCases()
    {
        var data = new TheoryData<BackendType, OptimizationLevel, string>();
        var backends = new[]
        {
            BackendType.Metal,
            BackendType.Cuda,
            BackendType.ROCm,
            BackendType.OpenCL,
        };
        foreach (var backend in backends)
        {
            foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
            {
                foreach (var name in KernelNames)
                    data.Add(backend, level, name);
            }
        }
        return data;
    }

    private async Task NullableBoxes_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");

        using var helper = new CompilationHelper(backend);
        var result = await helper.CompileToNativeAsync(
            typeof(Kernels).GetMethod(kernelName)!,
            backend,
            new CompilationProperties { OptimizationLevel = level });

        Assert.NotNull(result);
        Assert.True(
            result!.Success,
            $"Native compilation failed: {result.StdErr}");
    }

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.Metal)]
    [Trait("Backend", "Metal")]
    public Task Metal_NullableBoxes_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName) =>
        NullableBoxes_CompileNatively(backend, level, kernelName);

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.Cuda)]
    [Trait("Backend", "Cuda")]
    public Task Cuda_NullableBoxes_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName) =>
        NullableBoxes_CompileNatively(backend, level, kernelName);

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.ROCm)]
    [Trait("Backend", "ROCm")]
    public Task ROCm_NullableBoxes_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName) =>
        NullableBoxes_CompileNatively(backend, level, kernelName);

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.OpenCL)]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_NullableBoxes_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName) =>
        NullableBoxes_CompileNatively(backend, level, kernelName);

    public static IEnumerable<object?[]> KernelCasesOf(BackendType backend) =>
        BackendRows.Select(KernelCases(), backend);
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ObjectLocalBackendTests.cs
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
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Boxes stored in <see cref="object"/> locals (<c>object o = x</c>), which the C#
/// compiler keeps in Debug builds, such as the build of this test project, and for
/// locals that are used several times. The locals hold the box references as they
/// are, as the IL stack does in Release builds.
/// </summary>
public sealed class ObjectLocalBackendTests
{
    /// <summary>
    /// Helpers that store boxes in object locals.
    /// </summary>
    private static class Helpers
    {
        public static int NullTests<T>(T value)
        {
            object o = value!;
            int bits = 0;
            if (o == null)
                bits |= 1;
            if (o != null)
                bits |= 2;
            return bits;
        }

        public static int Unbox(int value)
        {
            object o = value;
            return (int)o + 1;
        }

        public static int IsInt<T>(T value)
        {
            object o = value!;
            return o is int i ? i : -1;
        }
    }

    /// <summary>
    /// Kernels that call the helpers.
    /// </summary>
    private static class Kernels
    {
        public static void NullTestKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> flags,
            ArrayView1D<int, Stride1D.Dense> output)
        {
            int flag = flags[index];
            int? value = flag != 0 ? flag : null;
            output[index] = Helpers.NullTests(flag) + Helpers.NullTests(value) * 4;
        }

        public static void UnboxKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> flags,
            ArrayView1D<int, Stride1D.Dense> output)
        {
            int flag = flags[index];
            output[index] = Helpers.Unbox(flag) + Helpers.IsInt(flag) +
                Helpers.IsInt((long)flag);
        }
    }

    private static readonly string[] KernelNames =
    [
        nameof(Kernels.NullTestKernel),
        nameof(Kernels.UnboxKernel),
    ];

    /// <summary>
    /// The null tests of a boxed value in an object local are folded, and those of
    /// a boxed Nullable value test its hasValue field, as for boxes on the IL
    /// stack: the kernel compiles, and no local copy remains whose address they
    /// would compare with null.
    /// </summary>
    [SkippableFact]
    public void NullTests_FoldWithObjectLocals()
    {
        var helper = typeof(Helpers).GetMethod(nameof(Helpers.NullTests))!;
        Skip.IfNot(
            helper.GetMethodBody()!.LocalVariables.Any(
                local => local.LocalType == typeof(object)),
            "The test project is built without object locals");

        var kernel = typeof(Kernels).GetMethod(nameof(Kernels.NullTestKernel))!;
        var properties = new CompilationProperties
        {
            OptimizationLevel = OptimizationLevel.O2,
        };
        using var compilation = new CompilationHelper(BackendType.CPU);
        var result = compilation.GenerateBackendCode(
            kernel,
            BackendType.CPU,
            properties);
        Assert.NotEmpty(result.SourceCode);

        var ir = compilation.GetNormalizedIR(
            kernel,
            IRDumpPoint.AfterGlobalOpt,
            properties);

        Assert.False(ir.Contains("alloca", StringComparison.Ordinal), ir);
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

    [SkippableTheory]
    [MemberData(nameof(KernelCases))]
    public async Task ObjectLocals_CompileNatively(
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
}

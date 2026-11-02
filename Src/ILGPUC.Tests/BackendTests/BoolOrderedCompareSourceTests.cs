// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolOrderedCompareSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using Microsoft.CodeAnalysis;
using System.IO;
using System.Reflection;
using Xunit;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks ordered comparisons of bools, which optimized IL produces for bools
/// turned into ints (<c>ldc.i4.0; cgt.un</c>) and compared with 0, 1 or another
/// such bool: false compares as 0 and true as 1. The test assembly is built from
/// debug IL, which branches on the bools instead, so the kernels are compiled from
/// source with optimizations.
/// </summary>
public sealed class BoolOrderedCompareSourceTests
{
    private const string KernelSource =
        """
        using ILGPU;
        using ILGPU.Runtime;

        public static class BoolOrderedKernels
        {
            public static void BoolOrderedKernel(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> data)
            {
                bool a = data[index] != 0;
                data[index] = 5000 +
                    ((a ? 1 : 0) > 1 ? 1000 : 0) +
                    ((a ? 1 : 0) < 0 ? 100 : 0) +
                    ((a ? 1 : 0) >= 0 ? 10 : 0) +
                    ((uint)(a ? 1 : 0) <= 1u ? 1 : 0);
            }

            public static void BoolOrderedPairKernel(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> data)
            {
                bool a = (data[index] & 1) != 0;
                bool b = (data[index] & 2) != 0;
                data[index] =
                    ((a ? 1 : 0) < (b ? 1 : 0) ? 1000 : 0) +
                    ((a ? 1 : 0) <= (b ? 1 : 0) ? 100 : 0) +
                    ((a ? 1 : 0) > (b ? 1 : 0) ? 10 : 0) +
                    ((uint)(a ? 1 : 0) >= (uint)(b ? 1 : 0) ? 1 : 0);
            }
        }
        """;

    private static MethodInfo CompileKernel(string name)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [KernelSource],
            "BoolOrderedKernels",
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: RoslynOptimizationLevel.Release);
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var assembly = Assembly.Load(stream.ToArray());
        return assembly.GetType("BoolOrderedKernels")!
            .GetMethod(name)!;
    }

    /// <summary>
    /// Every comparison is constant (0 &gt; 1 and 1 &gt; 1 are false, 0 &lt; 0 and
    /// 1 &lt; 0 are false, 0 &gt;= 0 and 1 &gt;= 0 are true, 0 &lt;= 1 and 1 &lt;= 1
    /// are true), so the kernel stores the constant 5011.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void BoolComparedWithConstant_FoldsToConstant(BackendType backend)
    {
        var kernel = CompileKernel("BoolOrderedKernel");
        using var helper = new CompilationHelper(backend);

        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend).SourceCode);
        // An assignment on the GPUs, a scatter of the constant on the CPU
        Assert.Matches(@"(= |, )5011(;|,)", source);
    }

    /// <summary>
    /// Ordered comparisons of two bools become logical operations: C# has no
    /// ordered bool operators, so the CPU kernel did not compile.
    /// </summary>
    [Fact]
    public void BoolsComparedWithEachOther_AreLogicalOperationsOnCPU()
    {
        var kernel = CompileKernel("BoolOrderedPairKernel");
        using var helper = new CompilationHelper(BackendType.CPU);

        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, BackendType.CPU).SourceCode);
        Assert.DoesNotContain("LessThan<bool>", source);
        Assert.DoesNotContain("LessEqual<bool>", source);
        Assert.DoesNotContain("GreaterThan<bool>", source);
        Assert.DoesNotContain("GreaterEqual<bool>", source);
    }
}

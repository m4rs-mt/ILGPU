// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolConstantSourceTests.cs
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
/// Checks that constant bools turned into ints in optimized IL, which compares
/// them as unsigned integers with 0 (<c>ldc.i4.0; cgt.un</c>), fold to constants,
/// also when compared with integers other than 0 and 1. The test assembly is built
/// from debug IL, which branches on the bools instead, so the kernels are compiled
/// from source with optimizations.
/// </summary>
public sealed class BoolConstantSourceTests
{
    private const string KernelSource =
        """
        using ILGPU;
        using ILGPU.Runtime;

        public static class BoolConstantKernels
        {
            static readonly bool On = true;
            static readonly bool Off = false;

            static int ToInt(bool value) => value ? 1 : 0;

            public static void BoolConstantKernel(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> data)
            {
                data[index] = (On ? 1 : 0) * 1000 + (Off ? 1 : 0) * 100 +
                    ToInt(true) * 10 + ToInt(false) + 3000;
            }

            public static void BoolIntCompareKernel(
                Index1D index,
                ArrayView1D<int, Stride1D.Dense> data)
            {
                data[index] = ((On ? 1 : 0) < 2 ? 1 : 0) * 1000 +
                    ((On ? 1 : 0) == 2 ? 1 : 0) * 100 +
                    ((Off ? 1 : 0) > -1 ? 1 : 0) * 10 +
                    ((On ? 1 : 0) >= 2 ? 1 : 0) + 6000;
            }
        }
        """;

    private static MethodInfo CompileKernel(string name)
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [KernelSource],
            "BoolConstantKernels",
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: RoslynOptimizationLevel.Release);
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        var assembly = Assembly.Load(stream.ToArray());
        return assembly.GetType("BoolConstantKernels")!
            .GetMethod(name)!;
    }

    /// <summary>
    /// Asserts that the source stores the constant: an assignment on the GPUs, a
    /// scatter of the constant on the CPU.
    /// </summary>
    private static void AssertStoresConstant(string source, string constant) =>
        Assert.Matches($@"(= |, ){constant}(;|,)", source);

    /// <summary>
    /// The kernel stores the folded constant 4010 (1000 from the static readonly
    /// field that is true, 10 from the literal true passed to the helper).
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void BoolConstantToInt_FoldsToConstant(BackendType backend)
    {
        var kernel = CompileKernel("BoolConstantKernel");
        using var helper = new CompilationHelper(backend);

        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        AssertStoresConstant(source, "4010");
    }

    /// <summary>
    /// The kernel stores the folded constant 7010 (1000 from true &lt; 2, 10 from
    /// false &gt; -1; true == 2 and true &gt;= 2 are false): the constant bools
    /// compare with 2 and -1 as the integers 0 and 1, not with the bools 2 != 0
    /// and -1 != 0.
    /// </summary>
    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    public void BoolConstantComparedWithInt_FoldsToConstant(BackendType backend)
    {
        var kernel = CompileKernel("BoolIntCompareKernel");
        using var helper = new CompilationHelper(backend);

        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        AssertStoresConstant(source, "7010");
    }
}

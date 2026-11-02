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
/// them as unsigned integers with 0 (<c>ldc.i4.0; cgt.un</c>), fold to constants.
/// The test assembly is built from debug IL, which branches on the bools instead,
/// so the kernel is compiled from source with optimizations.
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
        }
        """;

    private static MethodInfo CompileKernel()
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
            .GetMethod("BoolConstantKernel")!;
    }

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
        var kernel = CompileKernel();
        using var helper = new CompilationHelper(backend);

        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;
        Assert.Contains("4010", source);
    }
}

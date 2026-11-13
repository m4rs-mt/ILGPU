// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchArgumentAnalysisTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that the parameters captured from a kernel call at a launch site have
/// the types of the kernel parameters, not those of the arguments, so that the
/// generated launcher receives the arguments converted as in the kernel call.
/// </summary>
public sealed class LaunchArgumentAnalysisTests
{
    /// <summary>
    /// Analyzes a program with the given main body, after declarations of the
    /// kernels and of structures with implicit conversions.
    /// </summary>
    private static AnalysisResult Analyze(string mainBody)
    {
        var source = $$"""
            using System;
            using ILGPU;
            using ILGPU.Runtime;

            struct Meters
            {
                public float Value;
            }

            struct Centimeters
            {
                public int Value;

                public static implicit operator Meters(Centimeters centimeters) =>
                    new Meters { Value = centimeters.Value / 100f };
            }

            enum Mode : long
            {
                None,
                Wide = 1L << 40,
            }

            static class Kernels
            {
                public static void ModeKernel(
                    Index1D index,
                    ArrayView<float> output,
                    Mode mode,
                    float scale)
                {
                }

                public static void Kernel(
                    Index1D index,
                    ArrayView<float> output,
                    float scale,
                    long offset,
                    double factor,
                    Meters length)
                {
                }

                public static void Generic<T>(
                    Index1D index,
                    ArrayView<float> output,
                    T value)
                    where T : unmanaged
                {
                }
            }

            static class Program
            {
                static void Main()
                {
                    using var context = Context.Create(b => b.Default());
                    using var accelerator = context.GetPreferredDevice(preferCPU: true)
                        .CreateAccelerator(context);
                    var stream = accelerator.DefaultStream;

                    using var buffer = stream.Allocate1D<float>(4);
                    var view = buffer.View;
                    var centimeters = new Centimeters { Value = 125 };
                    byte small = 2;

                    {{mainBody}}

                    stream.Synchronize();
                }
            }
            """;

        var compilation = RoslynCompiler.CreateCompilation(
            [source], "LaunchArgumentTest");
        var analysis = CompilationRewriter.Analyze(compilation);
        Assert.Empty(analysis.Diagnostics);
        return analysis;
    }

    private static IEnumerable<string> GetParameterTypes(KernelDescriptor kernel) =>
        kernel.Parameters.Select(p => p.Type.ToDisplayString());

    /// <summary>
    /// Arguments that convert implicitly to their parameters, by a numeric, a
    /// user-defined and a view conversion, keep their expressions but take the
    /// types of the parameters.
    /// </summary>
    [Fact]
    public void ImplicitlyConvertedArguments_TakeParameterTypes()
    {
        var analysis = Analyze("""
            stream.Launch(
                (Index1D)4,
                i => Kernels.Kernel(i, view, 3, small, 2.5f, centimeters));
            """);

        var kernel = Assert.Single(analysis.UniqueKernels);
        Assert.Equal(
            ["ILGPU.ArrayView<float>", "float", "long", "double", "Meters"],
            GetParameterTypes(kernel));
        Assert.Equal(
            ["view", "3", "small", "2.5f", "centimeters"],
            kernel.Parameters.Select(p => p.SourceExpression.ToString()));
    }

    /// <summary>
    /// The literal 0 passed to a parameter of an enum with a long underlying type
    /// takes the enum type, not int: a launcher that took an int would receive
    /// four bytes for an eight-byte parameter.
    /// </summary>
    [Fact]
    public void ZeroLiteral_TakesEnumParameterType()
    {
        var analysis = Analyze("""
            stream.Launch((Index1D)4, i => Kernels.ModeKernel(i, view, 0, 2.5f));
            """);

        var kernel = Assert.Single(analysis.UniqueKernels);
        Assert.Equal(
            ["ILGPU.ArrayView<float>", "Mode", "float"],
            GetParameterTypes(kernel));
    }

    /// <summary>
    /// A generic kernel launched with explicit type arguments takes the type
    /// argument for an argument of another type.
    /// </summary>
    [Fact]
    public void ExplicitTypeArgument_TakesParameterType()
    {
        var analysis = Analyze("""
            stream.Launch((Index1D)4, i => Kernels.Generic<double>(i, view, 3));
            """);

        var kernel = Assert.Single(analysis.UniqueKernels);
        Assert.Equal(["ILGPU.ArrayView<float>", "double"], GetParameterTypes(kernel));
    }

    /// <summary>
    /// Launch sites that pass arguments of different types to the same
    /// parameters share one compiled kernel.
    /// </summary>
    [Fact]
    public void ArgumentsOfDifferentTypes_ShareKernel()
    {
        var analysis = Analyze("""
            stream.Launch(
                (Index1D)4,
                i => Kernels.Kernel(i, view, 3, 4, 5, centimeters));
            stream.Launch(
                (Index1D)4,
                i => Kernels.Kernel(i, view, 3.5f, 4L, 5.0, default));
            """);

        Assert.Equal(2, analysis.AllKernels.Count);
        var kernel = Assert.Single(analysis.UniqueKernels);
        Assert.Equal(
            ["ILGPU.ArrayView<float>", "float", "long", "double", "Meters"],
            GetParameterTypes(kernel));
    }
}

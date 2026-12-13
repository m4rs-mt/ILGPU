// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MethodGroupLaunchTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using System.Linq;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that the launch which the backend tests derive from the symbol of a
/// kernel method (<see cref="KernelExtractor.GetMethodGroupLaunch"/>, used by
/// <see cref="CpuSourceCompiler"/>) is the launch that the analysis of a launch
/// site that passes the kernel as a method group derives, so that the tests
/// generate the launchers as the build command does.
/// </summary>
public sealed class MethodGroupLaunchTests
{
    [Theory]
    [InlineData("stream.Launch(new Index1D(4), Kernel1D);", "Kernel1D")]
    [InlineData("stream.Launch(new LongIndex1D(4), KernelLong1D);", "KernelLong1D")]
    [InlineData("stream.Launch(new Index2D(4, 2), Kernel2D);", "Kernel2D")]
    [InlineData("stream.Launch2D(new Index2D(4, 2), Kernel2D);", "Kernel2D")]
    [InlineData(
        "stream.Launch2D<Stride2D.DenseX>(new Index2D(4, 2), Kernel2D);",
        "Kernel2D")]
    [InlineData(
        "stream.Launch(new LongIndex2D(4, 2), KernelLong2D);",
        "KernelLong2D")]
    [InlineData(
        "stream.Launch2D<Stride2D.DenseX>(new LongIndex2D(4, 2), KernelLong2D);",
        "KernelLong2D")]
    [InlineData("stream.Launch(new Index3D(4, 2, 2), Kernel3D);", "Kernel3D")]
    [InlineData("stream.Launch3D(new Index3D(4, 2, 2), Kernel3D);", "Kernel3D")]
    [InlineData(
        "stream.Launch3D<Stride3D.DenseXY>(new Index3D(4, 2, 2), Kernel3D);",
        "Kernel3D")]
    [InlineData(
        "stream.Launch(new LongIndex3D(4, 2, 2), KernelLong3D);",
        "KernelLong3D")]
    [InlineData(
        "stream.Launch3D<Stride3D.DenseXY>(new LongIndex3D(4, 2, 2), KernelLong3D);",
        "KernelLong3D")]
    [InlineData("stream.Launch(new KernelConfig(2, 2), KernelGrouped);", "KernelGrouped")]
    public void MethodGroupLaunchMatchesTheLaunchSite(string launch, string kernel)
    {
        var source = $$"""
            using ILGPU;
            using ILGPU.Runtime;

            static class Program
            {
                static void Kernel1D(Index1D index) { }
                static void KernelLong1D(LongIndex1D index) { }
                static void Kernel2D(Index2D index) { }
                static void KernelLong2D(LongIndex2D index) { }
                static void Kernel3D(Index3D index) { }
                static void KernelLong3D(LongIndex3D index) { }
                static void KernelGrouped(KernelIndex index) { }

                static void Main()
                {
                    using var context = Context.Create(b => b.Default());
                    using var accelerator = context.GetPreferredDevice(preferCPU: true)
                        .CreateAccelerator(context);
                    var stream = accelerator.DefaultStream;
                    {{launch}}
                    stream.Synchronize();
                }
            }
            """;

        var compilation = RoslynCompiler.CreateCompilation(
            [source], "MethodGroupLaunchTest");
        var analysis = CompilationRewriter.Analyze(compilation);

        var descriptor = Assert.Single(analysis.UniqueKernels);
        Assert.Equal(kernel, descriptor.KernelName);
        Assert.Equal(
            descriptor.GetEntryPointLaunch(),
            KernelExtractor.GetMethodGroupLaunch(descriptor.KernelMethod!));
        Assert.Equal(
            descriptor.Parameters.Length,
            KernelExtractor.GetLaunchParameters(descriptor.KernelMethod!).Count());
    }
}

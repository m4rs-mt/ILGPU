// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpReduceSitesIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.OpenCL;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests that <see cref="LowerWarpCollectives"/> lowers all reductions of a block
/// to shuffles in a single pass over the module, so that the compile time does not
/// grow with a pass per reduction of a block.
/// </summary>
public sealed class WarpReduceSitesIRTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This
    /// class is intentionally outside the <c>ILGPUC.Tests.Kernels</c>
    /// namespace so <see cref="KernelRegistry"/> does not enroll it in the
    /// backend test matrix. An OpenCL target does not reduce products natively.
    /// </summary>
    private static class SiteKernels
    {
        public static void OneReduceKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = Warp.AllReduce(data[index], (a, b) => a * b);
        }

        public static void ChainedReducesKernel(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int first = Warp.AllReduce(data[index], (a, b) => a * b);
            data[index] = first;
            int second = Warp.AllReduce(first + data[index], (a, b) => a * b);
            data[index] = second;
            int third = Warp.Reduce(second ^ data[index], (a, b) => a * b);
            data[index] = third;
        }
    }

    private const int WarpSize = 16;

    private static (Method Method, Generation Generation) Lower(string kernelName)
    {
        using var helper = new CompilationHelper();
        var kernel = typeof(SiteKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        var properties = new CompilationProperties();
        var specification = new ArchitectureSpecification(
            new CLAcceleratorCapabilities(),
            WarpSize,
            new AcceleratorArchitecture(0, 0),
            SupportsViews: false,
            MaxNumThreadsPerGroup: 1024);
        var lowered = AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(kernel, properties);
            module = properties.OptimizationLevel.CreateTransformer().Apply(
                properties,
                helper.TypeManager,
                module);
            var transformer = Transformer.Create(
                args => new RecognizeCollectiveOps(args),
                args => new LowerWarpCollectives(args, specification));
            return transformer.Apply(properties, helper.TypeManager, module);
        });
        Method? method = null;
        foreach (var candidate in lowered.Methods)
        {
            if (candidate.HasImplementation && candidate.Source == kernel)
                method = candidate;
        }
        Assert.NotNull(method);
        return (method, lowered.Generation);
    }

    private static int Count(Method method, ShuffleKind kind)
    {
        int count = 0;
        foreach (var block in method.Blocks)
        {
            foreach (var value in block.Values)
            {
                // The count of the running lanes is a native sum
                Assert.False(
                    value is WarpReduce { IntrinsicOp: not BinaryArithmeticKind.Add },
                    $"{value} is not lowered");
                if (value is Shuffle shuffle && shuffle.Kind == kind)
                    ++count;
            }
        }
        return count;
    }

    /// <summary>
    /// Every reduction of a block is lowered: a full warp reduces with a butterfly
    /// or with shuffles down, and the running lanes of a partial warp with shuffles
    /// down.
    /// </summary>
    [Fact]
    public void ChainedReductions_AreAllLowered()
    {
        var (method, _) = Lower(nameof(SiteKernels.ChainedReducesKernel));

        int steps = int.Log2(WarpSize);
        Assert.Equal(2 * steps, Count(method, ShuffleKind.Xor));
        Assert.Equal(4 * steps, Count(method, ShuffleKind.Down));
    }

    /// <summary>
    /// The reductions of a block are lowered in the same single pass as one
    /// reduction.
    /// </summary>
    [Fact]
    public void ChainedReductions_AreLoweredInOnePass()
    {
        var (_, single) = Lower(nameof(SiteKernels.OneReduceKernel));
        var (_, chained) = Lower(nameof(SiteKernels.ChainedReducesKernel));

        Assert.Equal(single, chained);
    }
}

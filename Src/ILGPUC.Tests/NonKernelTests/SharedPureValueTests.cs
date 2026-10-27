// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SharedPureValueTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that kernels whose arithmetic shares values deeply, like unrolled
/// iterations that use their input twice, compile in a bounded time: the IR
/// transformations and the analyses of the backends visit every pure value once
/// instead of once per path to it, also if the arithmetic is part of a loop that carries
/// the result.
/// </summary>
public sealed class SharedPureValueTests
{
    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry. Every step uses its input twice and every helper applies the
    // helper below twice, so that the arithmetic of the kernel is a DAG of 48 levels
    // with 2^48 paths from the result to the input.
    private static class Kernels
    {
        private static float Step(float x) => x * x + x;
        private static float Steps2(float x) => Step(Step(x));
        private static float Steps4(float x) => Steps2(Steps2(x));
        private static float Steps8(float x) => Steps4(Steps4(x));
        private static float Steps16(float x) => Steps8(Steps8(x));
        private static float Steps32(float x) => Steps16(Steps16(x));

        public static void SharedArithmeticKernel(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data)
        {
            data[index] = Steps32(Steps16(data[index]));
        }

        // The same arithmetic on a value that is uniform for all threads
        public static void UniformArithmeticKernel(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data,
            float value)
        {
            data[index] = Steps32(Steps16(value));
        }

        private struct Pair
        {
            public float X;
            public float Y;
        }

        // The arithmetic in a loop that carries a structure of two values. The
        // analysis of the CPU backend assumes the structure of the loop header to be
        // uniform while it visits the values of the loop body, which reach it over
        // every path of the arithmetic.
        public static void LoopArithmeticKernel(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data,
            float value,
            int count)
        {
            Pair pair = default;
            pair.X = value;
            pair.Y = value + 1f;
            for (int i = 0; i < count; i++)
            {
                Pair next = default;
                next.X = Steps32(pair.X + pair.Y);
                next.Y = Steps16(pair.X);
                pair = next;
            }
            data[index] = pair.X + pair.Y;
        }

        // The same loop whose trip count differs per thread
        public static void DivergentLoopArithmeticKernel(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data,
            ArrayView1D<int, Stride1D.Dense> counts,
            float value)
        {
            Pair pair = default;
            pair.X = value;
            pair.Y = value + 1f;
            int count = counts[index];
            for (int i = 0; i < count; i++)
            {
                Pair next = default;
                next.X = Steps16(Steps16(pair.X + pair.Y));
                next.Y = Steps16(pair.X);
                pair = next;
            }
            data[index] = pair.X + pair.Y;
        }
    }

    /// <summary>
    /// The kernel compiles for every backend within the time limit, which is orders
    /// of magnitude above the compile time and far below the time of a walk over
    /// all paths of the arithmetic.
    /// </summary>
    [Theory]
    [InlineData(nameof(Kernels.SharedArithmeticKernel), BackendType.CPU)]
    [InlineData(nameof(Kernels.SharedArithmeticKernel), BackendType.Cuda)]
    [InlineData(nameof(Kernels.SharedArithmeticKernel), BackendType.Metal)]
    [InlineData(nameof(Kernels.SharedArithmeticKernel), BackendType.OpenCL)]
    [InlineData(nameof(Kernels.SharedArithmeticKernel), BackendType.ROCm)]
    [InlineData(nameof(Kernels.UniformArithmeticKernel), BackendType.CPU)]
    [InlineData(nameof(Kernels.UniformArithmeticKernel), BackendType.Cuda)]
    [InlineData(nameof(Kernels.UniformArithmeticKernel), BackendType.Metal)]
    [InlineData(nameof(Kernels.UniformArithmeticKernel), BackendType.OpenCL)]
    [InlineData(nameof(Kernels.UniformArithmeticKernel), BackendType.ROCm)]
    [InlineData(nameof(Kernels.LoopArithmeticKernel), BackendType.CPU)]
    [InlineData(nameof(Kernels.LoopArithmeticKernel), BackendType.Cuda)]
    [InlineData(nameof(Kernels.LoopArithmeticKernel), BackendType.Metal)]
    [InlineData(nameof(Kernels.LoopArithmeticKernel), BackendType.OpenCL)]
    [InlineData(nameof(Kernels.LoopArithmeticKernel), BackendType.ROCm)]
    [InlineData(nameof(Kernels.DivergentLoopArithmeticKernel), BackendType.CPU)]
    [InlineData(nameof(Kernels.DivergentLoopArithmeticKernel), BackendType.Cuda)]
    [InlineData(nameof(Kernels.DivergentLoopArithmeticKernel), BackendType.Metal)]
    [InlineData(nameof(Kernels.DivergentLoopArithmeticKernel), BackendType.OpenCL)]
    [InlineData(nameof(Kernels.DivergentLoopArithmeticKernel), BackendType.ROCm)]
    public async Task SharedArithmetic_Compiles(string kernelName, BackendType backend)
    {
        var kernel = typeof(Kernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        var compile = Task.Run(() =>
        {
            using var helper = new CompilationHelper(backend);
            helper.GenerateBackendCode(kernel, backend);
        });
        var finished = await Task.WhenAny(compile, Task.Delay(TimeSpan.FromSeconds(60)));
        Assert.True(
            finished == compile,
            "Compiling the shared arithmetic exceeded the time limit");
        await compile;
    }
}

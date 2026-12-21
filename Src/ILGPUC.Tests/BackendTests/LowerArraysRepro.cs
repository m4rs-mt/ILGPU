// Copyright (c) ILGPU Project. Licensed under the University of Illinois Open Source License.

using ILGPU;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

public sealed class LowerArraysRepro(ITestOutputHelper output)
    : BackendTestBase(output, BackendType.Cuda)
{
    private readonly record struct Pair(int X, int Y);

    private static void SwapArrays(Index1D index, ArrayView<int> output, int rounds)
    {
        var left = new Pair[2];
        var right = new Pair[2];
        left[0] = new Pair(index, 2);
        left[1] = new Pair(3, index);
        for (int r = 0; r < rounds; ++r)
        {
            right[0] = left[1];
            right[1] = left[0];
            var temp = left;
            left = right;
            right = temp;
        }
        int sum = 0;
        for (int i = 0; i < 2; ++i)
        {
            var a = left[i];
            var b = left[1 - i];
            sum += a.X * b.Y + i * a.Y;
        }
        output[index] = sum;
    }

    [Fact]
    public void CompilesSwappedArraysOfStructs() =>
        AssertSourceGenerationSucceeds(
            GetKernel(typeof(LowerArraysRepro), nameof(SwapArrays)),
            new CompilationProperties { OptimizationLevel = OptimizationLevel.O2 });
}

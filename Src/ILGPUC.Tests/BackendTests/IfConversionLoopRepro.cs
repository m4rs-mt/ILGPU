// Copyright (c) ILGPU Project. Licensed under the University of Illinois Open Source License.

using ILGPU;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Numerics;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

public sealed class IfConversionLoopRepro(ITestOutputHelper output)
    : BackendTestBase(output, BackendType.Cuda)
{
    private static int SelectBit(int bits, int index)
    {
        for (int i = 0; i < index; ++i)
            bits &= bits - 1;
        return BitOperations.TrailingZeroCount((uint)bits);
    }

    private static void Kernel(
        Index1D index,
        ArrayView<int> output,
        int bits,
        int bitIndex,
        int useBit) =>
        output[index] = useBit != 0 ? SelectBit(bits, bitIndex) : -1;

    [Fact]
    public void CompilesLoopInConditionalArm() =>
        AssertSourceGenerationSucceeds(
            GetKernel(typeof(IfConversionLoopRepro), nameof(Kernel)),
            new CompilationProperties { OptimizationLevel = OptimizationLevel.O2 });
}

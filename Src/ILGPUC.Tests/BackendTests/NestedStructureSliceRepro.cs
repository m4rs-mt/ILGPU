// Copyright (c) ILGPU Project. Licensed under the University of Illinois Open Source License.

using ILGPU;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using Xunit;
using Xunit.Abstractions;

namespace ILGPUC.Tests.BackendTests;

public sealed class NestedStructureSliceRepro(ITestOutputHelper output)
    : BackendTestBase(output, BackendType.Cuda)
{
    private readonly record struct Pair(float X, float Y);

    private readonly record struct Triple(float X, float Y, float Z);

    private readonly record struct TwoPairs(Pair First, Pair Second);

    private readonly struct WeightedDirection(float weight, Triple direction)
    {
        public readonly float Weight = weight;
        public readonly Triple Direction = direction;
    }

    private static float Sum(Triple value) => value.X + value.Y + value.Z;

    private static void Kernel(Index1D index, ArrayView<float> output, TwoPairs pairs, WeightedDirection sample) =>
        output[index] = Sum(sample.Direction) * sample.Weight + pairs.First.X + pairs.Second.Y;

    [Fact]
    public void SlicesAcrossAdjacentNestedFields()
    {
        var module = new ModuleBuilder(new CompilationProperties(), new Generation(), Location.Unknown,
            new TypeInformationManager());
        var component = module.GetPrimitiveType(BasicValueType.Float32);
        var pairBuilder = module.CreateStructureType(2);
        pairBuilder.Add(component);
        pairBuilder.Add(component);
        var pair = pairBuilder.Seal();

        var structureBuilder = module.CreateStructureType(2);
        structureBuilder.Add(pair);
        structureBuilder.Add(pair);
        var structure = Assert.IsType<StructureType>(structureBuilder.Seal());

        var slice = Assert.IsType<StructureType>(structure.Get(module, new FieldSpan(1, 3)));
        Assert.Equal(3, slice.NumFields);
        Assert.Equal(12, slice.Size);
    }

    [Fact]
    public void CompilesNestedAggregateSlice() =>
        AssertSourceGenerationSucceeds(GetKernel(typeof(NestedStructureSliceRepro), nameof(Kernel)),
            new CompilationProperties { OptimizationLevel = OptimizationLevel.O2 });
}

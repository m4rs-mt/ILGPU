// Copyright (c) ILGPU Project. Licensed under the University of Illinois Open Source License.

using ILGPU;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.PureValues.Construction;
using ILGPUC.IR.Transformations;
using System;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

public sealed class SharedPureValuesRepro
{
    private sealed class ObserveArithmetic(TransformationArgs args, Action visit)
        : Transformation(args)
    {
        protected override void OnMap(ModuleTransform transform) =>
            MapPureValue<BinaryArithmeticValue>((_, value) =>
            {
                visit();
                return value;
            });
    }

    [Fact]
    public void VisitsSharedSubexpressionsOnce()
    {
        const int depth = 32;
        var properties = new CompilationProperties();
        var types = new TypeInformationManager();
        var module = new ModuleBuilder(properties, new Generation(), Location.Unknown, types);
        var intType = module.GetPrimitiveType(BasicValueType.Int32);
        var handle = MethodHandle.Create("SharedArithmetic");
        var method = module.GetOrCreateMethod(
            new MethodDeclaration(handle, intType, MethodFlags.None));

        Value result = method.CreateParameter(intType, "input");
        for (int i = 0; i < depth; ++i)
            result = method.CreateArithmetic(
                Location.Unknown, result, result, BinaryArithmeticKind.Mul)!;
        method.EntryBuilder.CreateReturnTermination(result);

        int visited = 0;
        var transformer = Transformer.Create(args => new ObserveArithmetic(args, () => ++visited));
        transformer.Apply(properties, types, module.Seal(handle));
        Assert.Equal(depth, visited);
    }
}

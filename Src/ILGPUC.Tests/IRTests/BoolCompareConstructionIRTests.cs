// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: BoolCompareConstructionIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests that comparisons of a non-constant bool with a constant bool fold to the
/// result for the integers 0 and 1, which is how IL compares bools, for all six
/// compare kinds, such as <c>flag &lt; false</c> (false) and <c>flag &gt;= false</c>
/// (true), which the builder previously folded like <c>flag != false</c>.
/// </summary>
public sealed class BoolCompareConstructionIRTests
{
    private enum Result { False, True, Flag, NotFlag }

    private static (ModuleBuilder Module, Value Flag, MethodBuilder Method) Setup()
    {
        var module = new ModuleBuilder(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());
        var boolType = module.GetPrimitiveType(BasicValueType.Int1);
        var method = module.GetOrCreateMethod(
            new MethodDeclaration(
                MethodHandle.Create("Method"),
                boolType,
                MethodFlags.None));
        var flag = method.CreateParameter(boolType, "flag");
        return (module, flag, method);
    }

    [Theory]
    [InlineData("Equal", false, "NotFlag")]
    [InlineData("Equal", true, "Flag")]
    [InlineData("NotEqual", false, "Flag")]
    [InlineData("NotEqual", true, "NotFlag")]
    [InlineData("LessThan", false, "False")]
    [InlineData("LessThan", true, "NotFlag")]
    [InlineData("LessEqual", false, "NotFlag")]
    [InlineData("LessEqual", true, "True")]
    [InlineData("GreaterThan", false, "Flag")]
    [InlineData("GreaterThan", true, "False")]
    [InlineData("GreaterEqual", false, "True")]
    [InlineData("GreaterEqual", true, "Flag")]
    public void BoolComparedWithConstantBool_FoldsLikeIntegers(
        string kindName,
        bool constant,
        string expectedName)
    {
        var kind = Enum.Parse<CompareKind>(kindName);
        var expected = Enum.Parse<Result>(expectedName);
        var (_, flag, method) = Setup();
        var builder = method.EntryBuilder;
        var location = Location.Unknown;

        var result = builder.CreateCompare(
            location,
            flag,
            builder.CreatePrimitiveValue(location, constant),
            kind);

        switch (expected)
        {
            case Result.False:
            case Result.True:
                var primitive = Assert.IsAssignableFrom<PrimitiveValue>(result);
                Assert.Equal(expected == Result.True, primitive.Int1Value);
                break;
            case Result.Flag:
                Assert.Same(flag, result);
                break;
            default:
                var not = Assert.IsType<UnaryArithmeticValue>(result);
                Assert.Equal(UnaryArithmeticKind.Not, not.Kind);
                Assert.Same(flag, not.Value);
                break;
        }
    }
}

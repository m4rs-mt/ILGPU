// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ConvertFoldIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Folds of nested conversions built directly with the IR builder: truncating an
/// extended conversion back to its size, as stores of byte and ushort values
/// widened on the evaluation stack do, yields one conversion of the inner operand
/// with the requested signedness.
/// </summary>
public sealed class ConvertFoldIRTests
{
    private const ConvertFlags TargetUnsigned = ConvertFlags.TargetUnsigned;
    private const ConvertFlags Unsigned =
        ConvertFlags.SourceUnsigned | TargetUnsigned;

    /// <summary>
    /// Creates the entry block of a method with a parameter of the given type.
    /// </summary>
    private static (BasicBlockBuilder Builder, Value Parameter) CreateMethod(
        BasicValueType parameterType)
    {
        var moduleBuilder = new ModuleBuilder(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());
        var methodBuilder = moduleBuilder.GetOrCreateMethod(new MethodDeclaration(
            MethodHandle.Create("ConvertFold"),
            moduleBuilder.VoidType,
            MethodFlags.None));
        var parameter = methodBuilder.CreateParameter(
            moduleBuilder.GetPrimitiveType(parameterType),
            "x");
        return (methodBuilder.EntryBuilder, parameter);
    }

    private static Value Convert(
        BasicBlockBuilder builder,
        Value value,
        BasicValueType type,
        ConvertFlags flags) =>
        builder.CreateConvert(
            Location.Unknown,
            value,
            builder.ModuleBuilder.GetPrimitiveType(type),
            flags);

    /// <summary>
    /// Returns the conversion of the given value and checks its operand, type and
    /// signedness.
    /// </summary>
    private static ConvertValue AssertConversion(
        Value value,
        Value operand,
        BasicValueType type,
        bool isSourceUnsigned,
        bool isResultUnsigned)
    {
        var convert = Assert.IsType<ConvertValue>(value);
        Assert.Same(operand, convert.Value);
        Assert.Equal(type, convert.BasicValueType);
        Assert.Equal(isSourceUnsigned, convert.IsSourceUnsigned);
        Assert.Equal(isResultUnsigned, convert.IsResultUnsigned);
        return convert;
    }

    /// <summary>
    /// A byte or ushort value (conv.u1, conv.u2) zero-extended on the evaluation
    /// stack and stored with stind.i1 or stind.i2 (a signed truncation): one
    /// truncation of the original value.
    /// </summary>
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void UnsignedNarrowing_TruncatedSigned_FoldsToOneTruncation(int bits)
    {
        var type = bits == 8 ? BasicValueType.Int8 : BasicValueType.Int16;
        var (builder, x) = CreateMethod(BasicValueType.Int32);
        var narrow = Convert(builder, x, type, TargetUnsigned);
        var wide = Convert(builder, narrow, BasicValueType.Int32, Unsigned);
        var stored = Convert(builder, wide, type, ConvertFlags.None);

        AssertConversion(stored, x, type, false, false);
    }

    /// <summary>
    /// (sbyte)(byte)x: the signed truncation folds and the sign extension of the
    /// result (conv.i1 pushes it sign-extended) reads it as signed.
    /// </summary>
    [Fact]
    public void UnsignedNarrowing_NarrowedSigned_IsSignExtended()
    {
        var (builder, x) = CreateMethod(BasicValueType.Int32);
        var narrow = Convert(builder, x, BasicValueType.Int8, TargetUnsigned);
        var wide = Convert(builder, narrow, BasicValueType.Int32, Unsigned);
        var signed = Convert(builder, wide, BasicValueType.Int8, ConvertFlags.None);
        var extended = Convert(builder, signed, BasicValueType.Int32, ConvertFlags.None);

        AssertConversion(signed, x, BasicValueType.Int8, false, false);
        AssertConversion(extended, signed, BasicValueType.Int32, false, false);
    }

    /// <summary>
    /// (byte)(sbyte)x: the unsigned truncation folds and the zero extension of the
    /// result reads it as unsigned.
    /// </summary>
    [Fact]
    public void SignedNarrowing_NarrowedUnsigned_IsZeroExtended()
    {
        var (builder, x) = CreateMethod(BasicValueType.Int32);
        var narrow = Convert(builder, x, BasicValueType.Int8, ConvertFlags.None);
        var wide = Convert(builder, narrow, BasicValueType.Int32, ConvertFlags.None);
        var unsigned = Convert(
            builder,
            wide,
            BasicValueType.Int8,
            TargetUnsigned);
        var extended = Convert(builder, unsigned, BasicValueType.Int32, Unsigned);

        AssertConversion(unsigned, x, BasicValueType.Int8, false, true);
        AssertConversion(extended, unsigned, BasicValueType.Int32, true, true);
    }

    /// <summary>
    /// A truncation of the same signedness returns the inner conversion itself.
    /// </summary>
    [Fact]
    public void UnsignedNarrowing_TruncatedUnsigned_ReturnsInnerConversion()
    {
        var (builder, x) = CreateMethod(BasicValueType.Int32);
        var narrow = Convert(builder, x, BasicValueType.Int8, TargetUnsigned);
        var wide = Convert(builder, narrow, BasicValueType.Int32, Unsigned);
        var stored = Convert(
            builder,
            wide,
            BasicValueType.Int8,
            TargetUnsigned);

        Assert.Same(narrow, stored);
    }

    /// <summary>
    /// A float converted to byte and truncated back as signed keeps the unsigned
    /// float conversion: a signed one of the float could yield other bits.
    /// </summary>
    [Fact]
    public void FloatToByte_TruncatedSigned_KeepsFloatConversion()
    {
        var (builder, f) = CreateMethod(BasicValueType.Float32);
        var narrow = Convert(builder, f, BasicValueType.Int8, TargetUnsigned);
        var wide = Convert(builder, narrow, BasicValueType.Int32, Unsigned);
        var stored = Convert(builder, wide, BasicValueType.Int8, ConvertFlags.None);

        AssertConversion(stored, wide, BasicValueType.Int8, false, false);
    }
}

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

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using ILGPUC.Tests.Framework;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Folds of nested conversions built directly with the IR builder: truncating an
/// extended conversion back to its size, as stores of byte and ushort values
/// widened on the evaluation stack do, yields one conversion of the inner operand
/// with the requested signedness. Zero extensions of the results of signed
/// truncations, such as loads of byte values that such a truncation stored or
/// returned, extend them with zeros.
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

    /// <summary>
    /// A zero extension of the result of a signed truncation to byte or ushort,
    /// such as the load of a byte value that stind.i1 stored or a method returned
    /// as a signed truncation, extends the truncated value with zeros, to 32 and to
    /// 64 bits.
    /// </summary>
    [Theory]
    [InlineData(8, 32)]
    [InlineData(16, 32)]
    [InlineData(8, 64)]
    [InlineData(16, 64)]
    public void SignedNarrowing_ZeroExtended_ExtendsTheNarrowValue(
        int bits,
        int targetBits)
    {
        var type = bits == 8 ? BasicValueType.Int8 : BasicValueType.Int16;
        var targetType = targetBits == 32 ? BasicValueType.Int32 : BasicValueType.Int64;
        var (builder, x) = CreateMethod(BasicValueType.Int32);
        var narrow = Convert(builder, x, type, ConvertFlags.None);
        var extended = Convert(builder, narrow, targetType, ConvertFlags.SourceUnsigned);

        AssertConversion(extended, narrow, targetType, true, false);
    }

    /// <summary>
    /// conv.i8 of such a zero-extended value, such as the long of a returned byte,
    /// folds into one zero extension of the truncated value.
    /// </summary>
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void SignedNarrowing_ZeroExtendedAndWidened_ExtendsTheNarrowValue(int bits)
    {
        var type = bits == 8 ? BasicValueType.Int8 : BasicValueType.Int16;
        var (builder, x) = CreateMethod(BasicValueType.Int32);
        var narrow = Convert(builder, x, type, ConvertFlags.None);
        var wide = Convert(
            builder,
            narrow,
            BasicValueType.Int32,
            ConvertFlags.SourceUnsigned);
        var widened = Convert(builder, wide, BasicValueType.Int64, ConvertFlags.None);

        AssertConversion(widened, narrow, BasicValueType.Int64, true, false);
    }

    /// <summary>
    /// A sign extension of the result of a signed truncation stays a sign
    /// extension.
    /// </summary>
    [Fact]
    public void SignedNarrowing_SignExtended_ExtendsWithItsSign()
    {
        var (builder, x) = CreateMethod(BasicValueType.Int32);
        var narrow = Convert(builder, x, BasicValueType.Int16, ConvertFlags.None);
        var extended = Convert(builder, narrow, BasicValueType.Int64, ConvertFlags.None);

        AssertConversion(extended, narrow, BasicValueType.Int64, false, false);
    }

    /// <summary>
    /// (ulong)(uint)(short)x: the sign-extended short on the evaluation stack is
    /// extended with zeros from 32 bits.
    /// </summary>
    [Fact]
    public void SignedNarrowing_SignExtendedThenZeroExtended_KeepsBothExtensions()
    {
        var (builder, x) = CreateMethod(BasicValueType.Int32);
        var narrow = Convert(builder, x, BasicValueType.Int16, ConvertFlags.None);
        var signed = Convert(builder, narrow, BasicValueType.Int32, ConvertFlags.None);
        var extended = Convert(
            builder,
            signed,
            BasicValueType.Int64,
            ConvertFlags.SourceUnsigned);

        AssertConversion(signed, narrow, BasicValueType.Int32, false, false);
        AssertConversion(extended, signed, BasicValueType.Int64, true, false);
    }

    /// <summary>
    /// A method returning a byte, ushort or char value of a local returns the
    /// result of an unsigned conversion: the truncation of the zero-extended local
    /// keeps its unsigned type, which uses of the returned value read.
    /// </summary>
    [Theory]
    [InlineData(nameof(ConvertFoldKernels.ReturnByte))]
    [InlineData(nameof(ConvertFoldKernels.ReturnUShort))]
    [InlineData(nameof(ConvertFoldKernels.ReturnChar))]
    public void SmallUnsignedReturn_ReturnsUnsignedResult(string methodName)
    {
        using var helper = new CompilationHelper();
        var module = helper.CompileToModule(typeof(ConvertFoldKernels).GetMethod(
            nameof(ConvertFoldKernels.ReturnKernel),
            BindingFlags.Public | BindingFlags.Static)!);
        Method? returning = null;
        foreach (var method in module.Methods)
        {
            if (method.Source?.Name == methodName)
                returning = method;
        }
        Assert.NotNull(returning);

        var result = Assert.IsType<ConvertValue>(returning.ExitBlock.TerminationValue);
        Assert.True(result.IsResultUnsigned);
    }
}

/// <summary>
/// Kernels of <see cref="ConvertFoldIRTests"/>.
/// </summary>
public static class ConvertFoldKernels
{
    public static byte ReturnByte(int x)
    {
        byte value = (byte)x;
        return value;
    }

    public static ushort ReturnUShort(int x)
    {
        ushort value = (ushort)x;
        return value;
    }

    public static char ReturnChar(int x)
    {
        char value = (char)x;
        return value;
    }

    public static void ReturnKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> values)
    {
        int x = values[index];
        values[index] = ReturnByte(x) + ReturnUShort(x) + ReturnChar(x);
    }
}

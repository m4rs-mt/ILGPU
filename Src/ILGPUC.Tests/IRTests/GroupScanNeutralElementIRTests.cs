// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupScanNeutralElementIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using System;
using System.Numerics;
using Xunit;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests the neutral elements that <see cref="LowerGroupCollectives"/> scans the
/// warps of a group scan from, if the identity of the scan is not the neutral
/// element of its operation. A wrong constant of a type or operation gives wrong
/// scan results on every backend, which the execution tests only notice for the
/// types they scan, so every type and operation is checked against the
/// arithmetic of its type: combining the neutral element with any value of the
/// type is the value.
/// </summary>
public sealed class GroupScanNeutralElementIRTests
{
    private static readonly BinaryArithmeticKind[] Operations =
    [
        BinaryArithmeticKind.Add,
        BinaryArithmeticKind.Mul,
        BinaryArithmeticKind.Min,
        BinaryArithmeticKind.Max,
        BinaryArithmeticKind.And,
        BinaryArithmeticKind.Or,
        BinaryArithmeticKind.Xor,
    ];

    private static readonly long[] Samples =
    [
        0, 1, 2, 5, 7, 100, 127, -1, -2, -5, -100, -128, 255, 12345, -12345,
        int.MaxValue, int.MinValue, long.MaxValue, long.MinValue,
    ];

    private static bool IsBitwise(BinaryArithmeticKind operation) =>
        operation is BinaryArithmeticKind.And or BinaryArithmeticKind.Or or
        BinaryArithmeticKind.Xor;

    /// <summary>
    /// Returns the neutral element of the operation, which must exist.
    /// </summary>
    private static PrimitiveValueBox GetNeutral(
        BinaryArithmeticKind operation,
        BasicValueType type,
        bool isUnsigned)
    {
        var neutral = LowerGroupCollectives.GetNeutralElement(
            operation,
            type,
            isUnsigned);
        Assert.True(
            neutral.HasValue,
            $"{operation} of {type} (unsigned: {isUnsigned}) has no neutral element");
        Assert.Equal(type, neutral!.Value.BasicValueType);
        return neutral.Value;
    }

    /// <summary>
    /// Checks the neutral element of every operation of an integer type against
    /// the arithmetic of the type, from either side.
    /// </summary>
    private static void CheckInteger<T>(
        BasicValueType type,
        bool isUnsigned,
        Func<PrimitiveValueBox, T> unbox)
        where T : IBinaryInteger<T>, IMinMaxValue<T>
    {
        var values = new System.Collections.Generic.List<T> { T.MinValue, T.MaxValue };
        foreach (long sample in Samples)
            values.Add(T.CreateTruncating(sample));

        foreach (var operation in Operations)
        {
            var neutral = unbox(GetNeutral(operation, type, isUnsigned));
            foreach (var value in values)
            {
                T first = Apply(operation, neutral, value);
                T second = Apply(operation, value, neutral);
                Assert.True(
                    first == value && second == value,
                    $"{neutral} is not the neutral element of {operation} of " +
                    $"{typeof(T).Name}: {neutral} {operation} {value} = {first}, " +
                    $"{value} {operation} {neutral} = {second}");
            }
        }
    }

    private static T Apply<T>(BinaryArithmeticKind operation, T first, T second)
        where T : IBinaryInteger<T> =>
        operation switch
        {
            BinaryArithmeticKind.Add => first + second,
            BinaryArithmeticKind.Mul => first * second,
            BinaryArithmeticKind.Min => T.Min(first, second),
            BinaryArithmeticKind.Max => T.Max(first, second),
            BinaryArithmeticKind.And => first & second,
            BinaryArithmeticKind.Or => first | second,
            BinaryArithmeticKind.Xor => first ^ second,
            _ => throw new NotSupportedException(),
        };

    /// <summary>
    /// Checks the neutral element of every operation of a floating-point type
    /// against the arithmetic of the type, from either side.
    /// </summary>
    private static void CheckFloat<T>(
        BasicValueType type,
        Func<PrimitiveValueBox, T> unbox)
        where T : IFloatingPointIeee754<T>
    {
        var values = new[]
        {
            T.Zero, T.NegativeZero, T.One, -T.One, T.CreateTruncating(0.5),
            T.CreateTruncating(5), -T.CreateTruncating(300),
            T.CreateTruncating(1000), T.PositiveInfinity, T.NegativeInfinity,
        };
        foreach (var operation in Operations)
        {
            if (IsBitwise(operation))
            {
                Assert.Null(
                    LowerGroupCollectives.GetNeutralElement(operation, type, false));
                continue;
            }
            var neutral = unbox(GetNeutral(operation, type, false));
            foreach (var value in values)
            {
                T first = ApplyFloat(operation, neutral, value);
                T second = ApplyFloat(operation, value, neutral);
                Assert.True(
                    first == value && second == value,
                    $"{neutral} is not the neutral element of {operation} of " +
                    $"{typeof(T).Name}: {neutral} {operation} {value} = {first}, " +
                    $"{value} {operation} {neutral} = {second}");
                // The sign of a zero is kept as well
                Assert.Equal(T.IsNegative(value), T.IsNegative(first));
                Assert.Equal(T.IsNegative(value), T.IsNegative(second));
            }
        }
    }

    private static T ApplyFloat<T>(BinaryArithmeticKind operation, T first, T second)
        where T : IFloatingPointIeee754<T> =>
        operation switch
        {
            BinaryArithmeticKind.Add => first + second,
            BinaryArithmeticKind.Mul => first * second,
            BinaryArithmeticKind.Min => T.Min(first, second),
            BinaryArithmeticKind.Max => T.Max(first, second),
            _ => throw new NotSupportedException(),
        };

    [Fact]
    public void Int8_NeutralElementsAreNeutral() =>
        CheckInteger(BasicValueType.Int8, false, box => box.Int8Value);

    [Fact]
    public void UInt8_NeutralElementsAreNeutral() =>
        CheckInteger(BasicValueType.Int8, true, box => box.UInt8Value);

    [Fact]
    public void Int16_NeutralElementsAreNeutral() =>
        CheckInteger(BasicValueType.Int16, false, box => box.Int16Value);

    [Fact]
    public void UInt16_NeutralElementsAreNeutral() =>
        CheckInteger(BasicValueType.Int16, true, box => box.UInt16Value);

    [Fact]
    public void Int32_NeutralElementsAreNeutral() =>
        CheckInteger(BasicValueType.Int32, false, box => box.Int32Value);

    [Fact]
    public void UInt32_NeutralElementsAreNeutral() =>
        CheckInteger(BasicValueType.Int32, true, box => box.UInt32Value);

    [Fact]
    public void Int64_NeutralElementsAreNeutral() =>
        CheckInteger(BasicValueType.Int64, false, box => box.Int64Value);

    [Fact]
    public void UInt64_NeutralElementsAreNeutral() =>
        CheckInteger(BasicValueType.Int64, true, box => box.UInt64Value);

    [Fact]
    public void Float16_NeutralElementsAreNeutral() =>
        CheckFloat(BasicValueType.Float16, box => box.Float16Value);

    [Fact]
    public void Float32_NeutralElementsAreNeutral() =>
        CheckFloat(BasicValueType.Float32, box => box.Float32Value);

    [Fact]
    public void Float64_NeutralElementsAreNeutral() =>
        CheckFloat(BasicValueType.Float64, box => box.Float64Value);

    /// <summary>
    /// A bool has no neutral element of an addition and a multiplication, which
    /// arithmetic of a bool does not have, and the neutral elements of a minimum,
    /// maximum, and, or and exclusive or of false and true.
    /// </summary>
    [Fact]
    public void Bool_NeutralElementsAreNeutral()
    {
        foreach (var operation in Operations)
        {
            var neutral = LowerGroupCollectives.GetNeutralElement(
                operation,
                BasicValueType.Int1,
                false);
            if (operation is BinaryArithmeticKind.Add or BinaryArithmeticKind.Mul)
            {
                Assert.Null(neutral);
                continue;
            }
            Assert.True(neutral.HasValue);
            bool identity = neutral!.Value.Int1Value;
            foreach (bool value in new[] { false, true })
            {
                bool Combine(bool a, bool b) => operation switch
                {
                    BinaryArithmeticKind.Min or BinaryArithmeticKind.And => a & b,
                    BinaryArithmeticKind.Max or BinaryArithmeticKind.Or => a | b,
                    _ => a ^ b,
                };
                Assert.Equal(value, Combine(identity, value));
                Assert.Equal(value, Combine(value, identity));
            }
        }
    }

    /// <summary>
    /// Floating-point numbers have the neutral elements of an addition, a
    /// multiplication, a minimum and a maximum, which is negative zero, one and
    /// the infinities, and none of the bitwise operations.
    /// </summary>
    [Fact]
    public void Float_AdditionNeutralElementIsNegativeZero()
    {
        foreach (var type in new[]
        {
            BasicValueType.Float16,
            BasicValueType.Float32,
            BasicValueType.Float64,
        })
        {
            Assert.True(GetNeutral(BinaryArithmeticKind.Add, type, false)
                .IsNegativeZero);
        }
    }

    /// <summary>
    /// Checks <see cref="LowerGroupCollectives.IsNeutralElement"/> of constants
    /// built the way the frontend and the optimizer build them.
    /// </summary>
    [Fact]
    public void IsNeutralElement_ComparesConstantsOfEveryType()
    {
        var module = new ModuleBuilder(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());
        var declaration = new MethodDeclaration(
            MethodHandle.Create("Method"),
            module.GetPrimitiveType(BasicValueType.Int32),
            MethodFlags.None);
        var block = module.GetOrCreateMethod(declaration).EntryBuilder;
        var location = Location.Unknown;

        bool IsNeutral(
            BinaryArithmeticKind operation,
            BasicValueType type,
            long raw,
            bool isUnsigned = false) =>
            LowerGroupCollectives.IsNeutralElement(
                block.CreatePrimitiveValue(location, type, raw),
                operation,
                type,
                isUnsigned);

        // Every neutral element is neutral, and no other value of the type
        foreach (var operation in Operations)
        {
            foreach (var type in new[]
            {
                BasicValueType.Int8,
                BasicValueType.Int16,
                BasicValueType.Int32,
                BasicValueType.Int64,
            })
            {
                foreach (bool isUnsigned in new[] { false, true })
                {
                    var neutral = GetNeutral(operation, type, isUnsigned);
                    Assert.True(
                        IsNeutral(operation, type, neutral.RawValue, isUnsigned));
                    Assert.False(IsNeutral(
                        operation,
                        type,
                        neutral.RawValue ^ 2,
                        isUnsigned));
                }
            }
        }

        // The upper bits of a raw value beyond the width of the type do not count
        Assert.True(IsNeutral(BinaryArithmeticKind.And, BasicValueType.Int8, 0xff));
        Assert.True(IsNeutral(BinaryArithmeticKind.And, BasicValueType.Int16, 0xffff));
        Assert.True(IsNeutral(
            BinaryArithmeticKind.Min,
            BasicValueType.Int32,
            uint.MaxValue,
            true));
        Assert.True(IsNeutral(
            BinaryArithmeticKind.Max,
            BasicValueType.Int8,
            sbyte.MinValue & 0xff));
        Assert.False(IsNeutral(
            BinaryArithmeticKind.Max,
            BasicValueType.Int8,
            sbyte.MaxValue));

        // The extremes of the signed and unsigned types are told apart
        Assert.True(IsNeutral(
            BinaryArithmeticKind.Min,
            BasicValueType.Int16,
            short.MaxValue));
        Assert.False(IsNeutral(BinaryArithmeticKind.Min, BasicValueType.Int16, -1));
        Assert.True(IsNeutral(BinaryArithmeticKind.Min, BasicValueType.Int16, -1, true));
        Assert.True(IsNeutral(
            BinaryArithmeticKind.Max,
            BasicValueType.Int64,
            long.MinValue));
        Assert.True(IsNeutral(BinaryArithmeticKind.Max, BasicValueType.Int64, 0, true));
        Assert.False(IsNeutral(BinaryArithmeticKind.Max, BasicValueType.Int64, 0));

        // Either zero is the neutral element of a float addition
        Assert.True(IsNeutralFloat(block, BinaryArithmeticKind.Add, 0.0f));
        Assert.True(IsNeutralFloat(block, BinaryArithmeticKind.Add, -0.0f));
        Assert.False(IsNeutralFloat(block, BinaryArithmeticKind.Add, 0.5f));
        Assert.True(IsNeutralFloat(block, BinaryArithmeticKind.Mul, 1.0f));
        Assert.False(IsNeutralFloat(block, BinaryArithmeticKind.Mul, 0.0f));
        Assert.True(IsNeutralFloat(
            block,
            BinaryArithmeticKind.Min,
            float.PositiveInfinity));
        Assert.False(IsNeutralFloat(block, BinaryArithmeticKind.Min, 1.0f));
        Assert.True(IsNeutralFloat(
            block,
            BinaryArithmeticKind.Max,
            float.NegativeInfinity));
        Assert.False(IsNeutralFloat(block, BinaryArithmeticKind.Max, 0.0f));
        Assert.True(LowerGroupCollectives.IsNeutralElement(
            block.CreatePrimitiveValue(location, -0.0),
            BinaryArithmeticKind.Add,
            BasicValueType.Float64,
            false));
        Assert.False(LowerGroupCollectives.IsNeutralElement(
            block.CreatePrimitiveValue(location, 2.0),
            BinaryArithmeticKind.Mul,
            BasicValueType.Float64,
            false));
        Assert.True(LowerGroupCollectives.IsNeutralElement(
            block.CreatePrimitiveValue(location, Half.NegativeInfinity),
            BinaryArithmeticKind.Max,
            BasicValueType.Float16,
            false));
        Assert.False(LowerGroupCollectives.IsNeutralElement(
            block.CreatePrimitiveValue(location, Half.One),
            BinaryArithmeticKind.Max,
            BasicValueType.Float16,
            false));

        // A bool
        Assert.True(IsNeutral(BinaryArithmeticKind.And, BasicValueType.Int1, 1));
        Assert.False(IsNeutral(BinaryArithmeticKind.And, BasicValueType.Int1, 0));
        Assert.True(IsNeutral(BinaryArithmeticKind.Or, BasicValueType.Int1, 0));
        Assert.False(IsNeutral(BinaryArithmeticKind.Or, BasicValueType.Int1, 1));
    }

    private static bool IsNeutralFloat(
        BasicBlockBuilder block,
        BinaryArithmeticKind operation,
        float value) =>
        LowerGroupCollectives.IsNeutralElement(
            block.CreatePrimitiveValue(Location.Unknown, value),
            operation,
            BasicValueType.Float32,
            false);
}

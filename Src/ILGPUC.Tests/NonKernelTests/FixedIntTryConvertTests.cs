// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: FixedIntTryConvertTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.FixedPrecision;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests on the host that the TryConvertFrom methods of the generic math interfaces
/// convert from every fixed-point type, their own type included, like the explicit
/// conversion operators do.
/// </summary>
public sealed class FixedIntTryConvertTests
{
    /// <summary>
    /// The fixed-point types.
    /// </summary>
    private static readonly Type[] FixedTypes =
    [
        typeof(FixedInt2DP),
        typeof(FixedInt4DP),
        typeof(FixedInt6DP),
        typeof(FixedLong2DP),
        typeof(FixedLong4DP),
        typeof(FixedLong6DP),
        typeof(FixedLong8DP),
    ];

    /// <summary>
    /// Every pair of fixed-point types, the pairs of a type with itself included.
    /// </summary>
    public static IEnumerable<object[]> FixedTypePairs =>
        FixedTypes.SelectMany(target => FixedTypes.Select(
            source => new object[] { target.Name, source.Name }));

    private static Type GetFixedType(string name) =>
        FixedTypes.Single(type => type.Name == name);

    /// <summary>
    /// Calls the public static generic method of the given type with the given type
    /// argument: the generic math interfaces declare the TryConvert methods
    /// protected, so the tests call those of the fixed-point types through
    /// reflection.
    /// </summary>
    private static bool InvokeTryConvert<TResult>(
        Type type,
        string methodName,
        Type typeArgument,
        object value,
        out TResult result)
    {
        var method = type
            .GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)!
            .MakeGenericMethod(typeArgument);
        var arguments = new object?[] { value, null };
        bool converted = (bool)method.Invoke(null, arguments)!;
        result = (TResult)arguments[1]!;
        return converted;
    }

    /// <summary>
    /// Asserts that every TryConvertFrom method of TSelf converts the value of TOther
    /// like the explicit conversion operator, which TryConvertToChecked of TOther
    /// uses.
    /// </summary>
    private static void AssertTryConvertFrom<TSelf, TOther>(double input)
        where TSelf : INumberBase<TSelf>
        where TOther : INumberBase<TOther>
    {
        TOther value = TOther.CreateChecked(input);
        Assert.True(InvokeTryConvert(
            typeof(TOther),
            nameof(FixedInt2DP.TryConvertToChecked),
            typeof(TSelf),
            value,
            out TSelf expected));

        foreach (var methodName in new[]
        {
            nameof(FixedInt2DP.TryConvertFromChecked),
            nameof(FixedInt2DP.TryConvertFromSaturating),
            nameof(FixedInt2DP.TryConvertFromTruncating),
        })
        {
            Assert.True(
                InvokeTryConvert(
                    typeof(TSelf),
                    methodName,
                    typeof(TOther),
                    value,
                    out TSelf result),
                $"{typeof(TSelf).Name}.{methodName}<{typeof(TOther).Name}>");
            Assert.Equal(expected, result);
        }
    }

    private static readonly MethodInfo AssertTryConvertFromMethod =
        typeof(FixedIntTryConvertTests).GetMethod(
            nameof(AssertTryConvertFrom),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// The TryConvertFrom methods convert from every fixed-point type, their own
    /// type included, instead of failing.
    /// </summary>
    [Theory]
    [MemberData(nameof(FixedTypePairs))]
    public void TryConvertFromConvertsFixedTypes(string target, string source)
    {
        var assert = AssertTryConvertFromMethod.MakeGenericMethod(
            GetFixedType(target),
            GetFixedType(source));
        foreach (double value in new[] { -12.25, -0.5, 0.0, 0.75, 21.5 })
        {
            try
            {
                assert.Invoke(null, [value]);
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            }
        }
    }

    /// <summary>
    /// The TryConvertFrom methods convert from the fixed-point types with the
    /// value the target type represents.
    /// </summary>
    [Fact]
    public void TryConvertFromKeepsValues()
    {
        Assert.True(FixedInt2DP.TryConvertFromChecked(
            new FixedLong4DP(-37035), out var fromLong));
        Assert.Equal(-370, fromLong.RawValue);

        Assert.True(FixedLong8DP.TryConvertFromSaturating(
            new FixedInt2DP(2121), out var fromInt));
        Assert.Equal(2121000000L, fromInt.RawValue);

        Assert.True(FixedInt4DP.TryConvertFromTruncating(
            new FixedInt4DP(147), out var fromSelf));
        Assert.Equal(147, fromSelf.RawValue);

        Assert.True(FixedInt2DP.TryConvertFromChecked(21, out var fromInteger));
        Assert.Equal(2100, fromInteger.RawValue);
    }

    /// <summary>
    /// All TryConvertFrom methods wrap a value outside of the representable range
    /// like the explicit conversion operator: TryConvertFromChecked does not throw
    /// and TryConvertFromSaturating does not saturate.
    /// </summary>
    [Fact]
    public void TryConvertFromWrapsOutOfRangeValues()
    {
        // 30 billion times 100 does not fit into the 32-bit raw value.
        const long OutOfRange = 30_000_000_000L;
        var expected = (FixedInt2DP)OutOfRange;
        Assert.NotEqual(OutOfRange * 100L, expected.RawValue);

        Assert.True(FixedInt2DP.TryConvertFromChecked(OutOfRange, out var checkedResult));
        Assert.True(
            FixedInt2DP.TryConvertFromSaturating(OutOfRange, out var saturatingResult));
        Assert.True(
            FixedInt2DP.TryConvertFromTruncating(OutOfRange, out var truncatingResult));
        Assert.Equal(expected, checkedResult);
        Assert.Equal(expected, saturatingResult);
        Assert.Equal(expected, truncatingResult);
    }
}

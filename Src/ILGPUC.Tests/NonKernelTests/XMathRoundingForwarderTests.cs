// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: XMathRoundingForwarderTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using System;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// The public <c>XMath.RoundToNegativeInfinity</c> and
/// <c>XMath.RoundToPositiveInfinity</c> overloads remain available as obsolete
/// forwarders to <see cref="XMath.Floor(float)"/> and
/// <see cref="XMath.Ceiling(float)"/>, which keep the sign of zero results.
/// </summary>
public sealed class XMathRoundingForwarderTests
{
    private static readonly double[] Values =
    [
        0.0, -0.0, 0.4, -0.4, 0.5, -0.5, 1.5, -1.5, 2.5, -2.5, 123.456, -123.456,
        1e30, -1e30, double.PositiveInfinity, double.NegativeInfinity, double.NaN,
    ];

    public static TheoryData<string, Type> Forwarders => new()
    {
        { nameof(Math.Floor), typeof(float) },
        { nameof(Math.Floor), typeof(double) },
        { nameof(Math.Ceiling), typeof(float) },
        { nameof(Math.Ceiling), typeof(double) },
    };

    [Theory]
    [MemberData(nameof(Forwarders))]
    public void RoundToInfinity_IsObsoleteForwarder(string target, Type type)
    {
        string name = target == nameof(Math.Floor)
            ? "RoundToNegativeInfinity"
            : "RoundToPositiveInfinity";
        var method = typeof(XMath).GetMethod(
            name,
            BindingFlags.Public | BindingFlags.Static,
            [type]);
        Assert.NotNull(method);
        Assert.Equal(type, method.ReturnType);
        var obsolete = method.GetCustomAttribute<ObsoleteAttribute>();
        Assert.NotNull(obsolete);
        Assert.Equal($"Use XMath.{target} instead", obsolete.Message);

        foreach (double value in Values)
        {
            if (type == typeof(float))
            {
                float x = (float)value;
                float expected = target == nameof(Math.Floor)
                    ? MathF.Floor(x)
                    : MathF.Ceiling(x);
                float actual = (float)method.Invoke(null, [x])!;
                Assert.Equal(
                    BitConverter.SingleToInt32Bits(expected),
                    BitConverter.SingleToInt32Bits(actual));
            }
            else
            {
                double expected = target == nameof(Math.Floor)
                    ? Math.Floor(value)
                    : Math.Ceiling(value);
                double actual = (double)method.Invoke(null, [value])!;
                Assert.Equal(
                    BitConverter.DoubleToInt64Bits(expected),
                    BitConverter.DoubleToInt64Bits(actual));
            }
        }
    }
}

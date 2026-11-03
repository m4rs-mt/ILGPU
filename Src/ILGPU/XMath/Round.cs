// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Round.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Intrinsic;
using ILGPU.Util;
using System;
using System.Runtime.CompilerServices;

namespace ILGPU;

partial class XMath
{
    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded to even).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The nearest value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Round(double value) =>
        Round(value, 0, MidpointRounding.ToEven);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded to even).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The nearest value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Round(float value) =>
        Round(value, 0, MidpointRounding.ToEven);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded to even).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The nearest value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [OverloadResolutionPriority(-1)]
    public static Half Round(Half value) => (Half)Round((float)value);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded to even).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="digits">
    /// The number of fractional digits in the return value.
    /// </param>
    /// <returns>The nearest value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Round(double value, int digits) =>
        Round(value, digits, MidpointRounding.ToEven);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded to even).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="digits">
    /// The number of fractional digits in the return value.
    /// </param>
    /// <returns>The nearest value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Round(float value, int digits) =>
        Round(value, digits, MidpointRounding.ToEven);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded to even).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="digits">
    /// The number of fractional digits in the return value.
    /// </param>
    /// <returns>The nearest value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [OverloadResolutionPriority(-1)]
    public static Half Round(Half value, int digits) => (Half)Round((float)value, digits);

    /// <summary>
    /// Rounds the value to the nearest value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="mode">
    /// Specifies how to round value if it is midway between two numbers.
    /// </param>
    /// <returns>The nearest value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Round(double value, MidpointRounding mode) =>
        mode switch
        {
            MidpointRounding.AwayFromZero => RoundAwayFromZero(value),
            MidpointRounding.ToZero => Truncate(value),
            MidpointRounding.ToNegativeInfinity => Floor(value),
            MidpointRounding.ToPositiveInfinity => Ceiling(value),
            _ => RoundToEven(value)
        };

    /// <summary>
    /// Rounds the value to the nearest value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="mode">
    /// Specifies how to round value if it is midway between two numbers.
    /// </param>
    /// <returns>The nearest value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Round(float value, MidpointRounding mode) =>
        mode switch
        {
            MidpointRounding.AwayFromZero => RoundAwayFromZero(value),
            MidpointRounding.ToZero => Truncate(value),
            MidpointRounding.ToNegativeInfinity => Floor(value),
            MidpointRounding.ToPositiveInfinity => Ceiling(value),
            _ => RoundToEven(value)
        };

    /// <summary>
    /// Rounds the value to the nearest value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="mode">
    /// Specifies how to round value if it is midway between two numbers.
    /// </param>
    /// <returns>The nearest value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [OverloadResolutionPriority(-1)]
    public static Half Round(Half value, MidpointRounding mode) =>
        (Half)Round((float)value, mode);

    /// <summary>
    /// Rounds the value to the nearest value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="digits">
    /// The number of fractional digits in the return value.
    /// </param>
    /// <param name="mode">
    /// Specifies how to round value if it is midway between two numbers.
    /// </param>
    /// <returns>The nearest value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Round(double value, int digits, MidpointRounding mode) =>
        RoundingModes.Round(value, digits, mode);

    /// <summary>
    /// Rounds the value to the nearest value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="digits">
    /// The number of fractional digits in the return value.
    /// </param>
    /// <param name="mode">
    /// Specifies how to round value if it is midway between two numbers.
    /// </param>
    /// <returns>The nearest value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Round(float value, int digits, MidpointRounding mode) =>
        RoundingModes.Round(value, digits, mode);

    /// <summary>
    /// Rounds the value to the nearest value.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="digits">
    /// The number of fractional digits in the return value.
    /// </param>
    /// <param name="mode">
    /// Specifies how to round value if it is midway between two numbers.
    /// </param>
    /// <returns>The nearest value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [OverloadResolutionPriority(-1)]
    public static Half Round(Half value, int digits, MidpointRounding mode) =>
        (Half)Round((float)value, digits, mode);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded away from
    /// zero).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The nearest value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double RoundAwayFromZero(double value) =>
        RoundingModes.RoundAwayFromZero(value);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded away from
    /// zero).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The nearest value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float RoundAwayFromZero(float value) =>
        RoundingModes.RoundAwayFromZero(value);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded away from
    /// zero).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The nearest value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [OverloadResolutionPriority(-1)]
    public static Half RoundAwayFromZero(Half value) =>
        (Half)RoundAwayFromZero((float)value);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded to even).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The nearest value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double RoundToEven(double value) =>
        RoundingModes.RoundToEven(value);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded to even).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The nearest value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float RoundToEven(float value) =>
        RoundingModes.RoundToEven(value);

    /// <summary>
    /// Rounds the value to the nearest value (halfway cases are rounded to even).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The nearest value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [OverloadResolutionPriority(-1)]
    public static Half RoundToEven(Half value) => (Half)RoundToEven((float)value);

    /// <summary>
    /// Truncates the given value.
    /// </summary>
    /// <param name="value">The value to truncate.</param>
    /// <returns>The truncated value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double Truncate(double value) =>
        Utilities.Select(value < 0.0, Ceiling(value), Floor(value));

    /// <summary>
    /// Truncates the given value.
    /// </summary>
    /// <param name="value">The value to truncate.</param>
    /// <returns>The truncated value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float Truncate(float value) =>
        Utilities.Select(value < 0.0f, Ceiling(value), Floor(value));

    /// <summary>
    /// Truncates the given value.
    /// </summary>
    /// <param name="value">The value to truncate.</param>
    /// <returns>The truncated value.</returns>
    [MathIntrinsic]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [OverloadResolutionPriority(-1)]
    public static Half Truncate(Half value) => (Half)Truncate((float)value);

    /// <summary>
    /// Rounds the given value towards negative infinity, as
    /// <see cref="Floor(double)"/> does.
    /// </summary>
    /// <param name="value">The value to round.</param>
    /// <returns>The rounded value.</returns>
    [Obsolete("Use XMath.Floor instead")]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double RoundToNegativeInfinity(double value) => Floor(value);

    /// <summary>
    /// Rounds the given value towards negative infinity, as
    /// <see cref="Floor(float)"/> does.
    /// </summary>
    /// <param name="value">The value to round.</param>
    /// <returns>The rounded value.</returns>
    [Obsolete("Use XMath.Floor instead")]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float RoundToNegativeInfinity(float value) => Floor(value);

    /// <summary>
    /// Rounds the given value towards positive infinity, as
    /// <see cref="Ceiling(double)"/> does.
    /// </summary>
    /// <param name="value">The value to round.</param>
    /// <returns>The rounded value.</returns>
    [Obsolete("Use XMath.Ceiling instead")]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double RoundToPositiveInfinity(double value) => Ceiling(value);

    /// <summary>
    /// Rounds the given value towards positive infinity, as
    /// <see cref="Ceiling(float)"/> does.
    /// </summary>
    /// <param name="value">The value to round.</param>
    /// <returns>The rounded value.</returns>
    [Obsolete("Use XMath.Ceiling instead")]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float RoundToPositiveInfinity(float value) => Ceiling(value);
}

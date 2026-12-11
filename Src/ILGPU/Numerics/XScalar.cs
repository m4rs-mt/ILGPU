// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: XScalar.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Runtime.CompilerServices;

namespace ILGPU.Numerics;

/// <summary>
/// Scalar helpers shared by the per-component reimplementations of the
/// <see cref="System.Numerics"/> vector types. They follow the semantics of the
/// BCL vector operations (.NET 9 and later), which differ from the scalar
/// <see cref="XMath"/> functions: the vector minimum and maximum propagate NaN and
/// order negative zero before positive zero, and the interpolation is exact at both
/// ends.
/// </summary>
internal static class XScalar
{
    private const uint SignMask = 0x80000000u;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNegative(float value) =>
        (Interop.FloatAsInt(value) & SignMask) != 0;

    /// <summary>
    /// Returns the smaller value, propagating NaN and ordering -0 below +0 like
    /// <c>Vector128.Min</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Min(float x, float y)
    {
        bool takeX = x < y | XMath.IsNaN(x) | (x == y & IsNegative(x));
        return takeX ? x : y;
    }

    /// <summary>
    /// Returns the larger value, propagating NaN and ordering +0 above -0 like
    /// <c>Vector128.Max</c>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Max(float x, float y)
    {
        bool takeX = x > y | XMath.IsNaN(x) | (x == y & IsNegative(y));
        return takeX ? x : y;
    }

    /// <summary>
    /// Interpolates like the BCL vector <c>Lerp</c>: <c>x * (1 - t) + y * t</c>, which
    /// yields exactly <paramref name="x"/> at 0 and <paramref name="y"/> at 1.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Lerp(float x, float y, float t) =>
        x * (1f - t) + y * t;
}

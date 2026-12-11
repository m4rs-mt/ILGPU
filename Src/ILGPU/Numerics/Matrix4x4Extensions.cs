// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Matrix4x4Extensions.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Numerics;
using System.Runtime.CompilerServices;

namespace ILGPU.Numerics;

/// <summary>
/// Public extension methods on <see cref="Matrix4x4"/> that complement
/// the BCL surface with GPU-friendly numerical helpers.
/// </summary>
public static class Matrix4x4Extensions
{
    /// <summary>
    /// Iteratively decomposes an affine <see cref="Matrix4x4"/> into
    /// translation, rotation, and scale components using Higham's polar
    /// iteration on the upper-left 3×3.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Unlike <see cref="Matrix4x4.Decompose"/>, this overload tolerates
    /// inputs whose upper-left 3×3 rows are not exactly orthogonal — the
    /// result is the *closest* TRS factorization (in the Frobenius-norm
    /// sense) to <paramref name="matrix"/>. Use this when decomposing
    /// matrices accumulated from many transforms (FP-drifted), or matrices
    /// containing small amounts of shear that the closed-form algorithm
    /// would silently corrupt.
    /// </para>
    /// <para>
    /// Convergence is quadratic: typical inputs reach <paramref name="tolerance"/>
    /// in 3–8 iterations. The default <paramref name="maxIterations"/> of
    /// 16 is comfortable for any reasonably-conditioned input. Returning
    /// <c>true</c> at the budget limit means the result is the best
    /// approximation found so far — re-run with a larger budget to verify
    /// convergence on borderline-conditioned input.
    /// </para>
    /// <para>
    /// GPU-safe: scalar arithmetic only, bounded loop, no allocations,
    /// no calls into <c>System.Runtime.Intrinsics</c>.
    /// </para>
    /// </remarks>
    /// <param name="matrix">The affine matrix to decompose.</param>
    /// <param name="scale">
    /// Per-axis scale magnitudes. Sign-disambiguated so the resulting
    /// rotation has a positive determinant (X is folded with the sign of
    /// <c>det(matrix.upper3x3)</c>).
    /// </param>
    /// <param name="rotation">
    /// The rotation quaternion (proper rotation, det &gt; 0).
    /// </param>
    /// <param name="translation">The translation vector (matrix.M41..M43).</param>
    /// <param name="tolerance">
    /// Convergence threshold on max-elementwise change between iterations.
    /// Defaults to <c>1e-6f</c>.
    /// </param>
    /// <param name="maxIterations">
    /// Hard upper bound on iteration count. Defaults to <c>16</c>.
    /// </param>
    /// <returns>
    /// <c>false</c> when the upper-left 3×3 is degenerate (|det| &lt; 1e-30 or a
    /// NaN determinant at any iteration step); otherwise <c>true</c>.
    /// </returns>
    public static bool TryDecomposeIterative(
        this Matrix4x4 matrix,
        out Vector3 scale,
        out Quaternion rotation,
        out Vector3 translation,
        float tolerance = 1e-6f,
        int maxIterations = 16)
    {
        scale = default;
        rotation = default;
        translation = default;

        translation.X = matrix.M41;
        translation.Y = matrix.M42;
        translation.Z = matrix.M43;

        // Higham polar iteration: A_{n+1} = 0.5 * (A_n + (A_n^T)^{-1}).
        // For the row-vector convention used by System.Numerics, A_n
        // converges to the orthogonal factor R such that A_0 = D * R
        // (D = diagonal scale; left-polar form). We exploit
        // (A^T)^{-1} = (A^{-1})^T = cofactor(A) / det(A), i.e., the
        // cofactor matrix of A divided by det(A) is exactly what we need,
        // no explicit transpose required.
        Matrix4x4 a = default;
        a.M11 = matrix.M11; a.M12 = matrix.M12; a.M13 = matrix.M13;
        a.M21 = matrix.M21; a.M22 = matrix.M22; a.M23 = matrix.M23;
        a.M31 = matrix.M31; a.M32 = matrix.M32; a.M33 = matrix.M33;
        a.M44 = 1f;

        for (int iter = 0; iter < maxIterations; iter++)
        {
            float c11 = a.M22 * a.M33 - a.M23 * a.M32;
            float c12 = a.M23 * a.M31 - a.M21 * a.M33;
            float c13 = a.M21 * a.M32 - a.M22 * a.M31;
            float c21 = a.M13 * a.M32 - a.M12 * a.M33;
            float c22 = a.M11 * a.M33 - a.M13 * a.M31;
            float c23 = a.M12 * a.M31 - a.M11 * a.M32;
            float c31 = a.M12 * a.M23 - a.M13 * a.M22;
            float c32 = a.M13 * a.M21 - a.M11 * a.M23;
            float c33 = a.M11 * a.M22 - a.M12 * a.M21;

            float det = a.M11 * c11 + a.M12 * c12 + a.M13 * c13;
            // A NaN determinant (a NaN element) also fails the comparison
            if (!(XMath.Abs(det) >= 1e-30f))
                return false;
            float invDet = 1f / det;

            float n11 = 0.5f * (a.M11 + c11 * invDet);
            float n12 = 0.5f * (a.M12 + c12 * invDet);
            float n13 = 0.5f * (a.M13 + c13 * invDet);
            float n21 = 0.5f * (a.M21 + c21 * invDet);
            float n22 = 0.5f * (a.M22 + c22 * invDet);
            float n23 = 0.5f * (a.M23 + c23 * invDet);
            float n31 = 0.5f * (a.M31 + c31 * invDet);
            float n32 = 0.5f * (a.M32 + c32 * invDet);
            float n33 = 0.5f * (a.M33 + c33 * invDet);

            float maxDiff = XMath.Abs(n11 - a.M11);
            maxDiff = XMath.Max(maxDiff, XMath.Abs(n12 - a.M12));
            maxDiff = XMath.Max(maxDiff, XMath.Abs(n13 - a.M13));
            maxDiff = XMath.Max(maxDiff, XMath.Abs(n21 - a.M21));
            maxDiff = XMath.Max(maxDiff, XMath.Abs(n22 - a.M22));
            maxDiff = XMath.Max(maxDiff, XMath.Abs(n23 - a.M23));
            maxDiff = XMath.Max(maxDiff, XMath.Abs(n31 - a.M31));
            maxDiff = XMath.Max(maxDiff, XMath.Abs(n32 - a.M32));
            maxDiff = XMath.Max(maxDiff, XMath.Abs(n33 - a.M33));

            a.M11 = n11; a.M12 = n12; a.M13 = n13;
            a.M21 = n21; a.M22 = n22; a.M23 = n23;
            a.M31 = n31; a.M32 = n32; a.M33 = n33;

            if (maxDiff < tolerance)
                break;
        }

        // Recover scale: D = M * R^T  =>  D_ii = M.row_i . R.row_i.
        // For aligned TRS this collapses to ||M.row_i||; for non-aligned
        // input it gives the projection of M's row onto R's row, which is
        // the *signed* scale magnitude in the closest-rotation sense.
        float sX = matrix.M11 * a.M11 + matrix.M12 * a.M12 + matrix.M13 * a.M13;
        float sY = matrix.M21 * a.M21 + matrix.M22 * a.M22 + matrix.M23 * a.M23;
        float sZ = matrix.M31 * a.M31 + matrix.M32 * a.M32 + matrix.M33 * a.M33;

        // Sign-disambiguate via det(R): if R encodes a reflection rather
        // than a proper rotation, fold one axis flip into scale.X and flip row
        // 1 of R. Unlike Matrix4x4.Decompose, which flips the axis of the
        // largest scale, this always flips X. Row-flip (not column-flip)
        // preserves the row-vector A = D * R relationship.
        float detR =
            a.M11 * (a.M22 * a.M33 - a.M23 * a.M32) -
            a.M12 * (a.M21 * a.M33 - a.M23 * a.M31) +
            a.M13 * (a.M21 * a.M32 - a.M22 * a.M31);
        if (detR < 0f)
        {
            sX = -sX;
            a.M11 = -a.M11;
            a.M12 = -a.M12;
            a.M13 = -a.M13;
        }

        scale.X = sX;
        scale.Y = sY;
        scale.Z = sZ;
        rotation = XQuaternion.CreateFromRotationMatrix(a);
        return true;
    }
}

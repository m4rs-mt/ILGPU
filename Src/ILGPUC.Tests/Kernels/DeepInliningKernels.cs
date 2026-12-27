// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DeepInliningKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for testing deep inlining scenarios that trigger the
/// inliner/seal bug. These kernels have nested method calls with conditional
/// branches that force deep inlining chains.
/// </summary>
static class DeepInliningKernels
{
    /// <summary>
    /// Simple addition helper.
    /// </summary>
    static ulong Add(ulong x, ulong y) => x + y;

    /// <summary>
    /// Absolute difference helper with conditional branch.
    /// </summary>
    static ulong AbsDiff(ulong x, ulong y)
    {
        if (x > y)
            return x - y;
        else
            return y - x;
    }

    /// <summary>
    /// Complex operation that chains multiple helper calls.
    /// This forces deep inlining and triggers the seal bug.
    /// </summary>
    static ulong ComplexCombine(ulong a, ulong b, ulong c)
    {
        ulong sum = Add(a, b);
        ulong diff = AbsDiff(sum, c);

        if (diff != 0)
            return Add(diff, a);
        else
            return AbsDiff(c, b);
    }

    /// <summary>
    /// Kernel that invokes the complex combination operation.
    /// </summary>
    public static void ComplexCombinationKernel(
        Index1D index,
        ArrayView<ulong> inputs,
        ArrayView<ulong> outputs)
    {
        ulong a = inputs[index];
        ulong b = (inputs[index] << 32) | (inputs[index] >> 32);
        ulong c = inputs[index] ^ 0xDEADBEEFUL;

        outputs[index] = ComplexCombine(a, b, c);
    }

    /// <summary>
    /// Kernel with multiple levels of nested calls.
    /// </summary>
    public static void TripleNestedKernel(
        Index1D index,
        ArrayView<ulong> inputs,
        ArrayView<ulong> outputs)
    {
        ulong x = inputs[index];
        ulong y = (x >> 16) | (x << 48);

        // Force three levels of nesting
        ulong level1 = Add(x, y);
        ulong level2 = AbsDiff(level1, x);
        ulong level3 = Add(level2, y);

        outputs[index] = level3;
    }
}

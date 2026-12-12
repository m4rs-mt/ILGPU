// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PermuteCallSamples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Tests.Framework;
using System.Collections.Generic;

namespace ILGPUC.Tests.NonKernelTests.AlgorithmSamples;

/// <summary>
/// Sample calls of Permute, with every overload, and of its planners.
/// </summary>
public sealed class PermuteCallSamples : IAlgorithmCallSamples
{
    /// <inheritdoc/>
    public string Declarations => string.Empty;

    /// <inheritdoc/>
    public IEnumerable<AlgorithmCallSample> Samples =>
    [
        new("Permute", "stream.Permute<int, XorShift64Star>(intView);"),
        new("Permute struct", "stream.Permute<UserStruct, XorShift128Plus>(structView);"),
        new(
            "Permute general",
            "stream.Permute<float, Stride1D.General, XorShift64Star>(floatGeneralView);"),
        new(
            "Permute static",
            "Permutor.Permute<long, Stride1D.Dense, XorShift32>(" +
                "stream, longView.AsDense());"),
        new(
            "Permute planned",
            "builder.AddPermutationBuffer<byte>(16); " +
                "builder.AddPermutationBuffer(3, 16); " +
                "stream.Permute<byte, XorShift64Star>(byteView);"),
    ];
}

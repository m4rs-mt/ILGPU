// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ElementwiseCallSamples.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Tests.Framework;
using System.Collections.Generic;

namespace ILGPUC.Tests.NonKernelTests.AlgorithmSamples;

/// <summary>
/// Sample calls of the element-wise algorithms: Initialize, Sequence, Transform,
/// Reorder and FillUniform, with every overload.
/// </summary>
public sealed class ElementwiseCallSamples : IAlgorithmCallSamples
{
    /// <inheritdoc/>
    public string Declarations => """
        internal static class ElementwiseOperations
        {
            public static float Half(int value) => value * 0.5f;
            public static long Identity(long index) => index;
        }
        """;

    /// <inheritdoc/>
    public IEnumerable<AlgorithmCallSample> Samples =>
    [
        new("Initialize value", "stream.Initialize(intView, 1);"),
        new("Initialize value general", "stream.Initialize(intGeneralView, 2);"),
        new(
            "Initialize struct",
            "stream.Initialize(structView, new UserStruct { A = 1 });"),
        new("Initialize func", "stream.Initialize(intView, index => (int)index);"),
        new(
            "Initialize func general",
            "stream.Initialize(intGeneralView, index => (int)(index * 2));"),
        new("Sequence", "stream.Sequence(longView, index => index);"),
        new(
            "Sequence method group",
            "stream.Sequence(longView, ElementwiseOperations.Identity, 8, 2);"),
        new(
            "Sequence general",
            "stream.Sequence(intGeneralView, index => (int)index, sequenceLength: 4);"),
        new("Transform", "stream.Transform(intView, floatView, value => value * 0.5f);"),
        new(
            "Transform method group",
            "stream.Transform(intView, floatView, ElementwiseOperations.Half);"),
        new(
            "Transform general",
            "stream.Transform(intGeneralView, floatGeneralView, value => (float)value);"),
        new(
            "Transform explicit type arguments",
            "stream.Transform<int, uint>(intView, uintView, value => (uint)value);"),
        new("Reorder", "stream.Reorder(intView, intView, (index, value) => index);"),
        new(
            "Reorder general",
            "stream.Reorder(intGeneralView, intGeneralView, (index, value) => index);"),
        new(
            "Reorder transform",
            "stream.Reorder(intView, floatView, (index, value) => index, " +
                "value => value * 2f);"),
        new(
            "Reorder transform general",
            "stream.Reorder(intGeneralView, floatGeneralView, (index, value) => index, " +
                "value => (float)value);"),
        new(
            "Static Initialize",
            "Initializer.Initialize(stream, longView, 5L);"),
        new(
            "FillUniform",
            "stream.FillUniform(floatView, (ref XorShift64Star random) => " +
                "random.NextFloat());"),
    ];
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ElementwiseAlgorithms.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: ElementwiseAlgorithms
// Runs every element-wise algorithm (Initialize with a value and a function, all
// Sequence overloads, Transform, Reorder and FillUniform) on dense and general views
// of int, float and a user struct, with lambdas and static method groups, for lengths
// that end inside a warp and inside a group, and prints the mismatches against a CPU
// reference for each length.
// Expected output: "n <n> mismatches 0" for n in 1, 31, 33, 1025, 1000003.

using System;
using ILGPU;
using ILGPU.Initialization;
using ILGPU.Random;
using ILGPU.Runtime;

public struct Pair
{
    public int Key;
    public float Value;
}

static class Operations
{
    public static float Scale(int value) => value * 0.25f;
    public static long Square(long index) => index * index % 1000;
    public static Pair MakePair(long index) =>
        new Pair { Key = (int)index, Value = index };
}

static class Program
{
    static int _mismatches;
    static string _section = string.Empty;
    static string? _firstMismatch;

    static void Check(bool condition)
    {
        if (!condition)
        {
            ++_mismatches;
            _firstMismatch ??= _section;
        }
    }

    static void Run(AcceleratorStream stream, int n)
    {
        _mismatches = 0;
        _firstMismatch = null;
        using var ints = stream.Allocate1D<int>(n);
        using var otherInts = stream.Allocate1D<int>(n);
        using var floats = stream.Allocate1D<float>(n);
        using var longs = stream.Allocate1D<long>(n);
        using var pairs = stream.Allocate1D<Pair>(n);

        _section = "Initialize";
        // Initialize with a value and with a function, dense and general
        stream.Initialize(ints.View, 42);
        stream.Synchronize();
        foreach (var value in ints.GetAsArray1D())
            Check(value == 42);
        stream.Initialize(ints.View.AsGeneral(), 17);
        stream.Synchronize();
        foreach (var value in ints.GetAsArray1D())
            Check(value == 17);
        stream.Initialize(pairs.View, new Pair { Key = 3, Value = 1.5f });
        stream.Synchronize();
        foreach (var pair in pairs.GetAsArray1D())
            Check(pair.Key == 3 && pair.Value == 1.5f);
        stream.Initialize(ints.View, index => (int)(index * 3));
        stream.Synchronize();
        var initialized = ints.GetAsArray1D();
        for (int i = 0; i < n; ++i)
            Check(initialized[i] == i * 3);
        stream.Initialize(pairs.View.AsGeneral(), Operations.MakePair);
        stream.Synchronize();
        var madePairs = pairs.GetAsArray1D();
        for (int i = 0; i < n; ++i)
            Check(madePairs[i].Key == i && madePairs[i].Value == i);

        _section = "Sequence";
        // Sequence: plain, batched and repeated, with a method group
        stream.Sequence(longs.View, index => index);
        stream.Synchronize();
        var sequence = longs.GetAsArray1D();
        for (int i = 0; i < n; ++i)
            Check(sequence[i] == i);
        stream.Sequence(longs.View, Operations.Square, 5, 3);
        stream.Synchronize();
        sequence = longs.GetAsArray1D();
        for (int i = 0; i < n; ++i)
        {
            long index = i / 3 % 5;
            Check(sequence[i] == index * index % 1000);
        }
        stream.Sequence(ints.View.AsGeneral(), index => (int)index + 1, 7);
        stream.Synchronize();
        var generalSequence = ints.GetAsArray1D();
        for (int i = 0; i < n; ++i)
            Check(generalSequence[i] == i % 7 + 1);

        _section = "Transform";
        // Transform with a lambda and a method group
        stream.Initialize(ints.View, index => (int)index);
        stream.Transform(ints.View, floats.View, Operations.Scale);
        stream.Synchronize();
        var transformed = floats.GetAsArray1D();
        for (int i = 0; i < n; ++i)
            Check(transformed[i] == i * 0.25f);
        stream.Transform(ints.View.AsGeneral(), otherInts.View.AsGeneral(), v => -v);
        stream.Synchronize();
        var negated = otherInts.GetAsArray1D();
        for (int i = 0; i < n; ++i)
            Check(negated[i] == -i);

        _section = "Reorder";
        // Reorder: the values of a reversed sequence are their target indices, so
        // reordering by value sorts them, with and without a transformation
        var reversedInput = new int[n];
        for (int i = 0; i < n; ++i)
            reversedInput[i] = n - 1 - i;
        ints.View.CopyFromCPU(stream, reversedInput);
        stream.Reorder(ints.View, otherInts.View, (index, value) => value);
        stream.Synchronize();
        var sorted = otherInts.GetAsArray1D();
        for (int i = 0; i < n; ++i)
            Check(sorted[i] == i);
        stream.Initialize(ints.View, index => (int)index);
        stream.Reorder(
            ints.View.AsGeneral(),
            floats.View.AsGeneral(),
            (index, value) => index,
            value => value * 2f);
        stream.Synchronize();
        var doubled = floats.GetAsArray1D();
        for (int i = 0; i < n; ++i)
            Check(doubled[i] == i * 2f);

        _section = "FillUniform";
        // FillUniform: every element is written with a value in [0, 1] (a float
        // sample of [0, 1) can round to 1 on some devices), and the values differ
        stream.Initialize(floats.View, -1f);
        stream.FillUniform(
            floats.View,
            (ref XorShift64Star random) => random.NextFloat());
        stream.Synchronize();
        var samples = floats.GetAsArray1D();
        foreach (var value in samples)
            Check(value >= 0f && value <= 1f);
        if (n > 1000)
            Check(new System.Collections.Generic.HashSet<float>(samples).Count > n / 2);

        Console.WriteLine(
            $"n {n} mismatches {_mismatches}" +
            (_firstMismatch is null ? string.Empty : $" first in {_firstMismatch}"));
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        foreach (int n in new[] { 1, 31, 33, 1025, 1_000_003 })
            Run(accelerator.DefaultStream, n);
    }
}

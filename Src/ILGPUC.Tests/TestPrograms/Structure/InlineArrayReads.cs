// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InlineArrayReads.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: Structure InlineArrayReads
// Every thread reads the elements of inline arrays through read-only references:
// static readonly fields, ref readonly locals and in parameters, with constant and
// dynamic indices, through read-only spans, and with foreach loops. A second
// kernel writes elements through spans and references of a local inline array,
// and through the references Unsafe.AsRef returns for an in parameter. A third
// kernel writes fields of the elements of a local inline array of structures
// with padding through a span and a reference with dynamic indices.
// Expected output: the values .NET reads, one line per thread.

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

[InlineArray(4)]
struct Int4 { private int _element0; }

struct Pair { public short A; public int B; }

[InlineArray(3)]
struct Pair3 { private Pair _element0; }

static class Kernels
{
    public const int Width = 12;

    static readonly Int4 Values = MakeValues(10);
    static readonly Pair3 Pairs = MakePairs();

    static Int4 MakeValues(int start)
    {
        var values = new Int4();
        for (int i = 0; i < 4; ++i)
            values[i] = start + i;
        return values;
    }

    static Pair3 MakePairs()
    {
        var pairs = new Pair3();
        for (int i = 0; i < 3; ++i)
            pairs[i] = new Pair { A = (short)(20 + i), B = 30 + i };
        return pairs;
    }

    static int ReadIn(in Int4 values, int k) => values[k] + values[3];

    static int Sum(ReadOnlySpan<int> values)
    {
        int sum = 0;
        foreach (var value in values)
            sum += value;
        return sum;
    }

    public static void ReadKernel(
        Index1D index,
        ArrayView<Int4> inputs,
        ArrayView<int> output)
    {
        int k = index;
        var o = output.SubView(k * Width, Width);

        // Static readonly fields with constant and dynamic indices
        o[0] = Values[2];
        o[1] = Values[k];
        o[2] = Pairs[k % 3].A + Pairs[1].B;

        // A ref readonly local of a view element
        ref readonly Int4 input = ref inputs[k];
        o[3] = input[1];
        o[4] = input[3 - k];

        // Dynamic indices of a local copy and of an in parameter
        var copy = inputs[k];
        o[5] = copy[k];
        o[6] = ReadIn(in copy, k);
        o[7] = ReadIn(in Values, 3 - k);

        // Read-only spans over inline arrays
        ReadOnlySpan<int> span = Values;
        o[8] = span[k] * 10 + span.Length;
        o[9] = Sum(copy) + Sum(input);

        // Foreach loops over a static readonly field and a ref readonly local
        int sum = 0;
        foreach (var value in Values)
            sum += value;
        foreach (var value in input)
            sum += value * 100;
        o[10] = sum;

        int pairs = 0;
        foreach (var pair in Pairs)
            pairs += pair.A * pair.B;
        o[11] = pairs;
    }

    // Unsafe.AsRef returns the reference it receives, as in .NET, so the
    // element of the caller changes
    static unsafe void Add(in int value, int amount)
    {
        Unsafe.AsRef(in value) += amount;
        fixed (int* pointer = &value)
            Unsafe.AsRef<int>(pointer) += amount * 10;
    }

    public static void WriteKernel(
        Index1D index,
        ArrayView<Int4> inputs,
        ArrayView<Int4> outputs)
    {
        int k = index;
        var values = inputs[k];
        Span<int> span = values;
        span[k] += 1000;
        ref int element = ref values[3 - k];
        element += 100;
        Add(in values[0], k);
        outputs[k] = values;
    }

    public static void PairWriteKernel(Index1D index, ArrayView<Pair3> outputs)
    {
        int k = index;
        var pairs = Pairs;
        Span<Pair> span = pairs;
        span[k % 3].B += 1000;
        span[(k + 1) % 3].A = (short)(span[(k + 1) % 3].A * 2 + k);
        ref Pair pair = ref pairs[2 - k % 3];
        pair.B -= k;
        outputs[k] = pairs;
    }
}

static class Program
{
    static Int4[] MakeInputs()
    {
        var inputs = new Int4[4];
        for (int i = 0; i < 4; ++i)
        {
            for (int j = 0; j < 4; ++j)
                inputs[i][j] = (i + 1) * 10 + j;
        }
        return inputs;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var inputs = stream.Allocate1D(MakeInputs());
        using var output = stream.Allocate1D<int>(4 * Kernels.Width);
        stream.Launch(
            (Index1D)4,
            index => Kernels.ReadKernel(index, inputs.View, output.View));
        stream.Synchronize();

        var values = output.GetAsArray1D();
        for (int i = 0; i < 4; ++i)
        {
            Console.WriteLine(string.Join(
                " ",
                values[(i * Kernels.Width)..((i + 1) * Kernels.Width)]));
        }

        using var outputs = stream.Allocate1D<Int4>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.WriteKernel(index, inputs.View, outputs.View));
        stream.Synchronize();

        foreach (var v in outputs.GetAsArray1D())
            Console.WriteLine($"{v[0]} {v[1]} {v[2]} {v[3]}");

        using var pairOutputs = stream.Allocate1D<Pair3>(4);
        stream.Launch(
            (Index1D)4,
            index => Kernels.PairWriteKernel(index, pairOutputs.View));
        stream.Synchronize();

        foreach (var p in pairOutputs.GetAsArray1D())
        {
            Console.WriteLine(
                $"{p[0].A} {p[0].B} {p[1].A} {p[1].B} {p[2].A} {p[2].B}");
        }
    }
}

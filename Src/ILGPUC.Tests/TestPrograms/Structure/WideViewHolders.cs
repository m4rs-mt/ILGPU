// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WideViewHolders.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideViewHolders
// Structures hold views next to Int128, UInt128, decimal and long-and-byte values, and
// kernels store these values into the views and load them back: from structures chosen
// by the index, also behind a byte, from a structure carried through a loop, from a
// structure passed to a helper and nested in another structure, also with a view of
// shared memory.
// Expected output: one line per kernel, True if the bytes of the stored and loaded
// values match the bytes of the values on the host.

using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;

struct LongByte
{
    public long Long;
    public byte Byte;
}

struct Int128Holder
{
    public ArrayView<Int128> Values;
    public Int128 Value;
}

struct UInt128Holder
{
    public UInt128 Value;
    public ArrayView<UInt128> Values;
}

struct DecimalHolder
{
    public ArrayView<decimal> Values;
    public decimal Value;
}

struct LongByteHolder
{
    public ArrayView<LongByte> Values;
    public LongByte Value;
}

struct PaddedHolder
{
    public ArrayView<Int128> Values;
    public byte Tag;
    public Int128 Value;
}

struct Outer
{
    public int Shift;
    public Int128Holder Inner;
}

static class Kernels
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Put(Int128Holder holder, int index) =>
        holder.Values[index] = holder.Value;

    public static void ChooseKernel(
        Index1D index,
        ArrayView<Int128> signed,
        ArrayView<UInt128> unsigned,
        ArrayView<decimal> amounts,
        ArrayView<LongByte> pairs,
        ArrayView<Int128> padded,
        ArrayView<Int128> signedSource,
        ArrayView<UInt128> unsignedSource,
        ArrayView<decimal> amountSource)
    {
        bool even = index % 2 == 0;
        var signedHolder = even
            ? new Int128Holder { Values = signed, Value = signedSource[0] }
            : new Int128Holder { Values = signed, Value = signedSource[1] };
        signedHolder.Values[index] = signedHolder.Value;
        var unsignedHolder = even
            ? new UInt128Holder { Value = unsignedSource[2], Values = unsigned }
            : new UInt128Holder { Value = unsignedSource[3], Values = unsigned };
        unsignedHolder.Values[index] = unsignedHolder.Value;
        var amountHolder = even
            ? new DecimalHolder { Values = amounts, Value = amountSource[0] }
            : new DecimalHolder { Values = amounts, Value = amountSource[1] };
        amountHolder.Values[index] = amountHolder.Value;
        var pairHolder = even
            ? new LongByteHolder { Values = pairs, Value = new() { Long = 1L << 40 } }
            : new LongByteHolder { Values = pairs, Value = new() { Byte = 0xA9 } };
        pairHolder.Values[index] = pairHolder.Value;
        var paddedHolder = even
            ? new PaddedHolder { Values = padded, Tag = 1, Value = signedSource[2] }
            : new PaddedHolder { Values = padded, Tag = 2, Value = signedSource[3] };
        paddedHolder.Values[index] = paddedHolder.Value;
    }

    public static void LoopKernel(
        Index1D index,
        ArrayView<Int128> values,
        ArrayView<Int128> source,
        int count)
    {
        var holder = new Int128Holder { Values = values, Value = source[index] };
        for (int i = 0; i < count; ++i)
        {
            holder.Values[index * 4 + i] = holder.Value;
            holder.Value = source[(index + i + 1) % 4];
        }
    }

    public static void HelperKernel(
        Index1D index,
        ArrayView<Int128> values,
        ArrayView<Int128> source)
    {
        var holder = new Int128Holder { Values = values, Value = source[index] };
        Put(holder, (index + 1) % 4);
    }

    public static void OuterKernel(
        Index1D index,
        ArrayView<Int128> values,
        ArrayView<Int128> source)
    {
        var outer = new Outer { Shift = 1 };
        outer.Inner.Values = values;
        outer.Inner.Value = source[(index + outer.Shift) % 4];
        outer.Inner.Values[index] = outer.Inner.Value;
    }

    public static void SharedKernel(ArrayView<Int128> values, ArrayView<Int128> source)
    {
        var outer = new Outer { Shift = 1 };
        outer.Inner.Values = Group.GetSharedMemory<Int128>(4);
        outer.Inner.Value = source[Group.Index];
        outer.Inner.Values[Group.Index] = outer.Inner.Value;
        Group.Barrier();
        values[Group.Index] = outer.Inner.Values[(Group.Index + outer.Shift) % 4];
    }
}

static class Program
{
    static bool SameBytes<T>(T[] expected, T[] actual) where T : struct =>
        MemoryMarshal.AsBytes(expected.AsSpan())
            .SequenceEqual(MemoryMarshal.AsBytes(actual.AsSpan()));

    static T[] Alternate<T>(T even, T odd) => [even, odd, even, odd];

    static T[] Rotate<T>(T[] values, int shift) =>
        Enumerable.Range(0, values.Length)
            .Select(i => values[(i + shift) % values.Length])
            .ToArray();

    static bool SamePairs(LongByte[] expected, LongByte[] actual) =>
        expected.Zip(actual).All(pair =>
            pair.First.Long == pair.Second.Long &&
            pair.First.Byte == pair.Second.Byte);

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var signedValues = new Int128[]
        {
            Int128.MinValue,
            new(0x0123456789ABCDEF, 0xFEDCBA9876543210),
            -1,
            new(0xA5A5A5A5A5A5A5A5, 0x5A5A5A5A5A5A5A5A),
        };
        var unsignedValues = new UInt128[]
        {
            UInt128.MaxValue,
            new(1, 2),
            0,
            new(0x8000000000000000, 0x7FFFFFFFFFFFFFFF),
        };
        var amountValues = new decimal[]
        {
            -79228162514264337593543950335m,
            0.0001m,
            1.5m,
            0m,
        };

        using var signedSource = stream.Allocate1D(signedValues);
        using var unsignedSource = stream.Allocate1D(unsignedValues);
        using var amountSource = stream.Allocate1D(amountValues);
        using var signed = stream.Allocate1D<Int128>(4);
        using var unsigned = stream.Allocate1D<UInt128>(4);
        using var amounts = stream.Allocate1D<decimal>(4);
        using var pairs = stream.Allocate1D<LongByte>(4);
        using var padded = stream.Allocate1D<Int128>(4);
        using var looped = stream.Allocate1D<Int128>(16);
        using var helped = stream.Allocate1D<Int128>(4);
        using var nested = stream.Allocate1D<Int128>(4);
        using var shared = stream.Allocate1D<Int128>(4);

        var ss = signedSource.View;
        var us = unsignedSource.View;
        var @as = amountSource.View;
        var sv = signed.View;
        var uv = unsigned.View;
        var av = amounts.View;
        var pv = pairs.View;
        var dv = padded.View;
        var lv = looped.View;
        var hv = helped.View;
        var nv = nested.View;
        var shv = shared.View;

        stream.Launch(
            (Index1D)4,
            index => Kernels.ChooseKernel(index, sv, uv, av, pv, dv, ss, us, @as));
        stream.Launch((Index1D)4, index => Kernels.LoopKernel(index, lv, ss, 4));
        stream.Launch((Index1D)4, index => Kernels.HelperKernel(index, hv, ss));
        stream.Launch((Index1D)4, index => Kernels.OuterKernel(index, nv, ss));
        stream.Launch(new KernelConfig(1, 4), index => Kernels.SharedKernel(shv, ss));
        stream.Synchronize();

        Console.WriteLine(
            SameBytes(
                Alternate(signedValues[0], signedValues[1]),
                signed.GetAsArray1D()) &&
            SameBytes(
                Alternate(unsignedValues[2], unsignedValues[3]),
                unsigned.GetAsArray1D()) &&
            SameBytes(
                Alternate(amountValues[0], amountValues[1]),
                amounts.GetAsArray1D()) &&
            SamePairs(
                Alternate(
                    new LongByte { Long = 1L << 40 },
                    new LongByte { Byte = 0xA9 }),
                pairs.GetAsArray1D()) &&
            SameBytes(
                Alternate(signedValues[2], signedValues[3]),
                padded.GetAsArray1D()));
        Console.WriteLine(
            SameBytes(
                Enumerable.Range(0, 16)
                    .Select(i => signedValues[(i / 4 + i % 4) % 4])
                    .ToArray(),
                looped.GetAsArray1D()));
        Console.WriteLine(SameBytes(Rotate(signedValues, 3), helped.GetAsArray1D()));
        Console.WriteLine(SameBytes(Rotate(signedValues, 1), nested.GetAsArray1D()));
        Console.WriteLine(SameBytes(Rotate(signedValues, 1), shared.GetAsArray1D()));
    }
}

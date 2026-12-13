// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StaticWideValues.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: StaticWideValues
// Kernels copy static readonly Int128, UInt128 and decimal values, and a structure
// mixing them with smaller fields, whose values are inlined into the kernels, and
// elements of static readonly immutable arrays of Int128 and UInt128, which are tables.
// Expected output: one line per kernel, True if the bytes of the copied values
// match the bytes of the static values on the host.

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;

struct Holder
{
    public int Tag;
    public Int128 Value;
    public decimal Amount;
    public short Small;
    public UInt128 Unsigned;
}

static class Kernels
{
    public static readonly Int128 Signed = new(0x0123456789ABCDEF, 0xFEDCBA9876543210);
    public static readonly Int128 Negative = Int128.MinValue + 3;
    public static readonly UInt128 Unsigned = new(0x8000000000000001, 0x7FFFFFFFFFFFFFFE);
    public static readonly decimal Amount = -1234567.0089m;
    public static readonly Holder Mixed = new()
    {
        Tag = 7,
        Value = -2,
        Amount = 0.0001m,
        Small = -3,
        Unsigned = UInt128.MaxValue - 4,
    };

    public static readonly ImmutableArray<Int128> SignedTable =
        [Signed, Negative, -5, Int128.MaxValue];
    public static readonly ImmutableArray<UInt128> UnsignedTable =
        [Unsigned, UInt128.MaxValue - 9, 0, 17];

    public static void TableKernel(
        Index1D index,
        ArrayView1D<Int128, Stride1D.Dense> signed,
        ArrayView1D<UInt128, Stride1D.Dense> unsigned)
    {
        signed[index] = SignedTable[index.X % SignedTable.Length];
        unsigned[index] = UnsignedTable[(index.X + 1) % UnsignedTable.Length];
    }

    public static void ValueKernel(
        Index1D index,
        ArrayView1D<Int128, Stride1D.Dense> signed,
        ArrayView1D<UInt128, Stride1D.Dense> unsigned,
        ArrayView1D<decimal, Stride1D.Dense> amounts)
    {
        signed[index] = index == 0 ? Signed : Negative;
        unsigned[index] = Unsigned;
        amounts[index] = Amount;
    }

    public static void StructKernel(
        Index1D index,
        ArrayView1D<Holder, Stride1D.Dense> holders,
        ArrayView1D<Int128, Stride1D.Dense> values)
    {
        holders[index] = Mixed;
        values[index] = Mixed.Value;
    }
}

static class Program
{
    static bool SameBytes<T>(T[] expected, T[] actual) where T : struct =>
        MemoryMarshal.AsBytes(expected.AsSpan())
            .SequenceEqual(MemoryMarshal.AsBytes(actual.AsSpan()));

    // Compares the bytes of each field, as the padding between them is not copied
    static bool SameFields(Holder expected, Holder[] actual) =>
        actual.All(holder =>
            holder.Tag == expected.Tag &&
            SameBytes([expected.Value], [holder.Value]) &&
            SameBytes([expected.Amount], [holder.Amount]) &&
            holder.Small == expected.Small &&
            SameBytes([expected.Unsigned], [holder.Unsigned]));

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var signed = stream.Allocate1D<Int128>(2);
        using var unsigned = stream.Allocate1D<UInt128>(2);
        using var amounts = stream.Allocate1D<decimal>(2);
        using var holders = stream.Allocate1D<Holder>(2);
        using var values = stream.Allocate1D<Int128>(2);

        var sv = signed.View;
        var uv = unsigned.View;
        var av = amounts.View;
        var hv = holders.View;
        var vv = values.View;
        stream.Launch((Index1D)2, index => Kernels.ValueKernel(index, sv, uv, av));
        stream.Launch((Index1D)2, index => Kernels.StructKernel(index, hv, vv));
        using var signedTable = stream.Allocate1D<Int128>(5);
        using var unsignedTable = stream.Allocate1D<UInt128>(5);
        var stv = signedTable.View;
        var utv = unsignedTable.View;
        stream.Launch((Index1D)5, index => Kernels.TableKernel(index, stv, utv));
        stream.Synchronize();

        Console.WriteLine(
            SameBytes([Kernels.Signed, Kernels.Negative], signed.GetAsArray1D()) &&
            SameBytes([Kernels.Unsigned, Kernels.Unsigned], unsigned.GetAsArray1D()) &&
            SameBytes([Kernels.Amount, Kernels.Amount], amounts.GetAsArray1D()));
        Console.WriteLine(
            SameFields(Kernels.Mixed, holders.GetAsArray1D()) &&
            SameBytes([Kernels.Mixed.Value, Kernels.Mixed.Value], values.GetAsArray1D()));
        var expectedSigned = new Int128[5];
        var expectedUnsigned = new UInt128[5];
        for (int i = 0; i < 5; ++i)
        {
            expectedSigned[i] = Kernels.SignedTable[i % Kernels.SignedTable.Length];
            expectedUnsigned[i] =
                Kernels.UnsignedTable[(i + 1) % Kernels.UnsignedTable.Length];
        }
        Console.WriteLine(
            SameBytes(expectedSigned, signedTable.GetAsArray1D()) &&
            SameBytes(expectedUnsigned, unsignedTable.GetAsArray1D()));
    }
}

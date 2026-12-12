// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableBoxes.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: generic helpers instantiated with Nullable types box their values,
// which is null for a value without a value and a box of the underlying value
// otherwise, as in .NET. Lane 0 has values, lane 1 has none.
// Expected output:
//   138 138 138 138 5 15 6 20 0 0 1
//   117 117 117 138 -1 -1 -1 10 1 1 1

using System;
using ILGPU;
using ILGPU.Runtime;

struct Pair
{
    public int A;
    public int B;
}

static class Checks
{
    // 138 (2 | 8 | 128) for a value that is not null, 117 for null
    public static int NullTests<T>(T value)
    {
        int bits = 0;
        if (value is null)
            bits |= 1;
        if (value is not null)
            bits |= 2;
        bool equal = value == null;
        bits |= equal ? 4 : 0;
        bool notEqual = value != null;
        bits |= notEqual ? 8 : 0;
        if (ReferenceEquals(value, null))
            bits |= 16;
        if ((object)value == null)
            bits |= 32;
        bool isNull = value is null;
        bits |= isNull ? 64 : 0;
        if (value is { })
            bits |= 128;
        return bits;
    }

    public static int UnboxInt<T>(T value) => (int)(object)value;

    public static long UnboxLong<T>(T value) => (long)(object)value;

    public static int UnboxPair<T>(T value) => ((Pair)(object)value).A;

    public static int Branch<T>(T value)
    {
        if (value == null)
            return 10;
        return 20;
    }

    public static bool SameObject<T, U>(T left, U right) =>
        (object)left == (object)right;

    public static int DefaultIsNull<T>() => default(T) is null ? 1 : 0;
}

static class Kernels
{
    public static void NullableBoxKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> flags,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int flag = flags[index];
        int? a = flag != 0 ? flag : null;
        long? b = flag != 0 ? flag * 3L : null;
        Pair? c = flag != 0 ? new Pair { A = flag + 1, B = 2 } : null;
        int? none = null;

        int offset = index * 11;
        output[offset + 0] = Checks.NullTests(a);
        output[offset + 1] = Checks.NullTests(b);
        output[offset + 2] = Checks.NullTests(c);
        output[offset + 3] = Checks.NullTests(flag);
        output[offset + 4] = flag != 0 ? Checks.UnboxInt(a) : -1;
        output[offset + 5] = flag != 0 ? (int)Checks.UnboxLong(b) : -1;
        output[offset + 6] = flag != 0 ? Checks.UnboxPair(c) : -1;
        output[offset + 7] = Checks.Branch(c);
        output[offset + 8] = Checks.SameObject(a, none) ? 1 : 0;
        output[offset + 9] = Checks.SameObject(a, a) ? 1 : 0;
        output[offset + 10] = Checks.DefaultIsNull<int?>();
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var flags = stream.Allocate1D(new[] { 5, 0 });
        using var output = stream.Allocate1D<int>(22);
        var flagsView = flags.View;
        var outputView = output.View;
        stream.Launch(
            (Index1D)2,
            i => Kernels.NullableBoxKernel(i, flagsView, outputView));
        stream.Synchronize();

        var result = output.GetAsArray1D();
        for (int lane = 0; lane < 2; ++lane)
            Console.WriteLine(string.Join(" ", result[(lane * 11)..((lane + 1) * 11)]));
    }
}

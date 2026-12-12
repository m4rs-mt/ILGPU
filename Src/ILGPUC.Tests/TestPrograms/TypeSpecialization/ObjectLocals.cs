// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ObjectLocals.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: boxes stored in object locals (object o = x), which the C# compiler
// keeps in Debug builds and for locals that are used several times. Lane 0 has
// values, lane 1 has none.
// Expected output:
//   2 2 2 6 7 1 3 8 -3 15 5 2 6 105 5 5 315 300
//   2 5 5 1 -2 1 3 3 -3 0 -1 2 1 0 0 -1 300 300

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
    public static int NullTests<T>(T value)
    {
        object o = value!;
        int bits = 0;
        if (o == null)
            bits |= 1;
        if (o != null)
            bits |= 2;
        if (o is null)
            bits |= 4;
        return bits;
    }

    public static int UnboxInt(int value)
    {
        object o = value;
        return (int)o + 1;
    }

    public static int UnboxNullable(int? value)
    {
        object o = value!;
        return (int)o + 2;
    }

    public static int TypeTests<T>(T value)
    {
        object o = value!;
        int bits = 0;
        if (o.GetType() == typeof(int))
            bits |= 1;
        if (o.GetType() == typeof(T))
            bits |= 2;
        return bits;
    }

    public static int IsInt<T>(T value)
    {
        object o = value!;
        return o is int i ? i + 3 : -3;
    }

    public static int Loop(int value, int count)
    {
        object o = value;
        int sum = 0;
        for (int i = 0; i < count; ++i)
        {
            if (o != null)
                sum += (int)o;
        }
        return sum;
    }

    // A box that is kept from the first iteration must not see the boxes of the
    // following iterations
    public static int KeepFirst(int value, int count)
    {
        object first = null!;
        for (int i = 0; i < count; ++i)
        {
            object b = value + i;
            if (first == null)
                first = b;
        }
        return (int)first;
    }

    public static int KeepFirstNullable(int value, int count)
    {
        object first = null!;
        for (int i = 0; i < count; ++i)
        {
            int? v = value != 0 ? value + i : null;
            object b = v!;
            if (first == null && b != null)
                first = b;
        }
        return first == null ? -1 : (int)first;
    }

    // Type tests of a box hoisted out of a loop fold inside the loop
    public static int TypeTestsInLoop<T>(T value, int count)
    {
        object o = value!;
        int sum = 0;
        for (int i = 0; i < count; ++i)
        {
            if (o is int k)
                sum += k;
            if (o.GetType() == typeof(T))
                sum += 100;
        }
        return sum;
    }

    public static int Merge(int value, int flag)
    {
        object o = flag != 0 ? value : null!;
        if (o == null)
            return -1;
        return (int)o;
    }

    public static int ValueTypeLocal(int value)
    {
        ValueType v = value;
        int bits = 0;
        if (v == null)
            bits |= 1;
        if (v != null)
            bits |= 2;
        return bits;
    }

    public static int NullLocal(int value)
    {
        object o = null!;
        if (o == null)
            return value + 1;
        return -1;
    }

    public static int Reassign(int value, long other)
    {
        object o = value;
        int result = (int)o;
        o = other;
        return result + (int)(long)o * 10;
    }
}

static class Kernels
{
    public static void ObjectLocalKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> flags,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int flag = flags[index];
        int? a = flag;
        int? n = flag != 0 ? flag : null;
        Pair? m = flag != 0 ? new Pair { A = flag } : null;

        int offset = index * 18;
        output[offset + 0] = Checks.NullTests(flag);
        output[offset + 1] = Checks.NullTests(n);
        output[offset + 2] = Checks.NullTests(m);
        output[offset + 3] = Checks.UnboxInt(flag);
        output[offset + 4] = flag != 0 ? Checks.UnboxNullable(n) : -2;
        output[offset + 5] = Checks.TypeTests(a);
        output[offset + 6] = Checks.TypeTests(flag);
        output[offset + 7] = Checks.IsInt(flag);
        output[offset + 8] = Checks.IsInt((long)flag);
        output[offset + 9] = Checks.Loop(flag, 3);
        output[offset + 10] = Checks.Merge(flag, flag);
        output[offset + 11] = Checks.ValueTypeLocal(flag);
        output[offset + 12] = Checks.NullLocal(flag);
        output[offset + 13] = Checks.Reassign(flag, 2L * flag);
        output[offset + 14] = Checks.KeepFirst(flag, 3);
        output[offset + 15] = Checks.KeepFirstNullable(flag, 3);
        output[offset + 16] = Checks.TypeTestsInLoop(flag, 3);
        output[offset + 17] = Checks.TypeTestsInLoop((long)flag, 3);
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
        using var output = stream.Allocate1D<int>(36);
        var flagsView = flags.View;
        var outputView = output.View;
        stream.Launch(
            (Index1D)2,
            i => Kernels.ObjectLocalKernel(i, flagsView, outputView));
        stream.Synchronize();

        var result = output.GetAsArray1D();
        for (int lane = 0; lane < 2; ++lane)
            Console.WriteLine(string.Join(" ", result[(lane * 18)..((lane + 1) * 18)]));
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableGetType.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: GetType() in generic helpers instantiated with Nullable types returns
// the underlying type, as in .NET, both on the value (a constrained call) and on its
// box. The last column is a value without a value, for which .NET throws a
// NullReferenceException; kernels return the underlying type as well.
// Expected output:
//   33 4 8 113 84 33
//   33 4 8 113 84 33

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
    public static int TypeTests<T>(T value)
    {
        int bits = 0;
        if (value!.GetType() == typeof(int))
            bits |= 1;
        if (value.GetType() == typeof(int?))
            bits |= 2;
        if (value.GetType() == typeof(long))
            bits |= 4;
        if (value.GetType() == typeof(Pair))
            bits |= 8;
        if (value.GetType() == typeof(T))
            bits |= 16;
        if (((object)value).GetType() == typeof(int))
            bits |= 32;
        if (((object)value).GetType() == typeof(T))
            bits |= 64;
        return bits;
    }
}

static class Kernels
{
    public static void NullableGetTypeKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> flags,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        int flag = flags[index];
        int? a = flag;
        long? b = flag;
        Pair? c = new Pair { A = flag };
        int? none = null;

        int offset = index * 6;
        output[offset + 0] = Checks.TypeTests(a);
        output[offset + 1] = Checks.TypeTests(b);
        output[offset + 2] = Checks.TypeTests(c);
        output[offset + 3] = Checks.TypeTests(flag);
        output[offset + 4] = Checks.TypeTests((long)flag);
        output[offset + 5] = Checks.TypeTests(none);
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

        using var flags = stream.Allocate1D(new[] { 5, 7 });
        using var output = stream.Allocate1D<int>(12);
        var flagsView = flags.View;
        var outputView = output.View;
        stream.Launch(
            (Index1D)2,
            i => Kernels.NullableGetTypeKernel(i, flagsView, outputView));
        stream.Synchronize();

        var result = output.GetAsArray1D();
        for (int lane = 0; lane < 2; ++lane)
            Console.WriteLine(string.Join(" ", result[(lane * 6)..((lane + 1) * 6)]));
    }
}

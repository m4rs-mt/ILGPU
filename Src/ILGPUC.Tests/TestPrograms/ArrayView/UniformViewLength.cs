// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: UniformViewLength.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
// Test program: UniformViewLength
// Every lane combines the length of a view that is the same in all lanes with
// its lane index: in the kernel, in an inlined helper and in a helper that is
// not inlined, using IntLength, Length and the lengths of sub-views and the
// extents and strides of 2D views. data has 8 elements with data[i] = i + 1.

using System;
using System.Runtime.CompilerServices;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    static int SumView(ArrayView<int> view)
    {
        int sum = 0;
        for (int i = 0; i < view.IntLength; i++)
            sum += view[i];
        return sum;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int SumViewNoInlining(ArrayView<int> view, int lane)
    {
        int sum = 0;
        for (int i = 0; i < view.IntLength; i++)
            sum += view[i];
        return sum * 10 + view.IntLength * lane;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long LengthNoInlining(ArrayView<int> view, int lane) =>
        view.Length * lane + view.SubView(1, 3).IntLength;

    public static void IntLengthKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = data.BaseView.IntLength * index;
    }

    public static void LengthKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        output[index] = data.BaseView.Length * index + data.Length;
    }

    public static void SumViewKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = SumView(data.BaseView) + index;
    }

    public static void HelperKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = SumViewNoInlining(data.BaseView, index);
    }

    public static void HelperLengthKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<long, Stride1D.Dense> output)
    {
        output[index] = LengthNoInlining(data.BaseView, index);
    }

    public static void SubViewKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        var sub = data.SubView(2, 5);
        output[index] = sub.IntLength * 100 + (int)sub.Length * index;
    }

    public static void View2DKernel(
        Index1D index,
        ArrayView2D<int, Stride2D.DenseX> view,
        ArrayView1D<int, Stride1D.Dense> output)
    {
        output[index] = view.IntExtent.X * 1000 + view.IntExtent.Y * 100
            + view.Stride.YStride * 10 + (int)view.Extent.Y * index;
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

        var values = new int[8];
        for (int i = 0; i < values.Length; i++)
            values[i] = i + 1;
        using var data = stream.Allocate1D(values);
        using var output = stream.Allocate1D<int>(4);
        using var longOutput = stream.Allocate1D<long>(4);

        stream.Launch((Index1D)4, index => Kernels.IntLengthKernel(index, data.View, output.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        stream.Launch((Index1D)4, index => Kernels.LengthKernel(index, data.View, longOutput.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", longOutput.GetAsArray1D()));

        stream.Launch((Index1D)4, index => Kernels.SumViewKernel(index, data.View, output.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        stream.Launch((Index1D)4, index => Kernels.HelperKernel(index, data.View, output.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        stream.Launch((Index1D)4, index => Kernels.HelperLengthKernel(index, data.View, longOutput.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", longOutput.GetAsArray1D()));

        stream.Launch((Index1D)4, index => Kernels.SubViewKernel(index, data.View, output.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));

        var view2d = data.View.As2DDenseXView(new LongIndex2D(4, 2));
        stream.Launch((Index1D)4, index => Kernels.View2DKernel(index, view2d, output.View));
        stream.Synchronize();
        Console.WriteLine(string.Join(" ", output.GetAsArray1D()));
    }
}

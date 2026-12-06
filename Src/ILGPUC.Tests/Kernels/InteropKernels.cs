// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InteropKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// Kernel definitions for device output and inline PTX tests. The transformations
/// rewrite the output and inline PTX values with their arguments.
/// </summary>
static class InteropKernels
{
    /// <summary>
    /// Writes the lane index and an element to the device output.
    /// </summary>
    public static void WriteLineKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        Interop.WriteLine("{0} {1}", index.X, data[index]);
        data[index] = data[index] + 1;
    }

    /// <summary>
    /// Writes the address of a local variable to the device output.
    /// </summary>
    public static unsafe void WriteLineLocalAddressKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int q = data[index];
        Interop.WriteLine("{0}", (nint)(&q));
        data[index] = q + 1;
    }

    /// <summary>
    /// Writes values of every integer type, a boolean, a float and native
    /// integers.
    /// </summary>
    public static void WriteLineTypesKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = data[index];
        Interop.WriteLine(
            "{0} {1} {2} {3} {4} {5} {6} {7} {8} {9} {10} {11}",
            value != 0,
            (sbyte)value,
            (byte)value,
            (short)value,
            (ushort)value,
            value,
            (uint)value,
            (long)value * 3,
            (ulong)value * 3,
            value * 0.5f,
            (nint)value,
            (nuint)value);
        data[index] = value + 1;
    }

    /// <summary>
    /// Writes a native integer twice, which keeps it in a variable.
    /// </summary>
    public static void WriteLineNativeIntegersKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int value = data[index];
        nint native = (nint)value;
        Interop.WriteLine("{0} {1} {2}", native, (nuint)value, native);
        data[index] = value + 1;
    }

    /// <summary>
    /// A structure with a native integer field.
    /// </summary>
    public struct NativeIntegerField
    {
        public int Tag;
        public nuint Value;
    }

    /// <summary>
    /// Writes native integers that are not made from integers in the kernel: an
    /// element of a view, a parameter and the field of an element.
    /// </summary>
    public static void WriteLineNativeIntegerValuesKernel(
        Index1D index,
        ArrayView1D<nint, Stride1D.Dense> data,
        nint parameter,
        ArrayView1D<NativeIntegerField, Stride1D.Dense> fields)
    {
        Interop.WriteLine(
            "{0} {1} {2}",
            data[index],
            parameter,
            fields[index].Value);
        data[index] = parameter + fields[index].Tag;
    }

    /// <summary>
    /// Writes a double.
    /// </summary>
    public static void WriteLineDoubleKernel(
        Index1D index, ArrayView1D<double, Stride1D.Dense> data)
    {
        Interop.WriteLine("{0}", data[index]);
        data[index] = data[index] + 1.0;
    }

    /// <summary>
    /// Writes a half.
    /// </summary>
    public static void WriteLineHalfKernel(
        Index1D index, ArrayView1D<System.Half, Stride1D.Dense> data)
    {
        Interop.WriteLine("{0}", data[index]);
        data[index] = System.Half.Abs(data[index]);
    }

    /// <summary>
    /// Writes text that needs escaping in C and C# string literals and in
    /// printf formats, and refers to the arguments out of order.
    /// </summary>
    public static void WriteEscapedKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        Interop.Write("100% \"quoted\" \\ {{braces}} ??/ tab\t");
        Interop.WriteLine("{1} {0} {1}", index.X, data[index]);
        data[index] = data[index] + 1;
    }

    /// <summary>
    /// Writes to the device output in only some of the lanes.
    /// </summary>
    public static void WriteLineDivergentKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        if (index.X % 2 == 1)
            Interop.WriteLine("odd {0}", index.X);
        data[index] = index.X;
    }

    /// <summary>
    /// Passes the address of a local variable to inline PTX.
    /// </summary>
    public static unsafe void InlinePtxLocalAddressKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int q = data[index];
        CudaAsm.Emit("prefetch.L1 [%0];", (nint)(&q));
        data[index] = q + 1;
    }
}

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
using ILGPUC.Tests.Framework;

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
    [RequiresCapability(BackendCapability.InlinePTX)]
    public static unsafe void InlinePtxLocalAddressKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int q = data[index];
        CudaAsm.Emit("prefetch.L1 [%0];", (nint)(&q));
        data[index] = q + 1;
    }

    /// <summary>
    /// Passes an output and two inputs to inline PTX, and reads a special
    /// register.
    /// </summary>
    [RequiresCapability(BackendCapability.InlinePTX)]
    public static void InlinePtxOperandsKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        CudaAsm.Emit("add.s32 %0, %1, %2;", out int sum, data[index], index.X);
        CudaAsm.Emit("mov.u32 %0, %%laneid;", out int lane);
        data[index] = sum + lane;
    }

    /// <summary>
    /// Passes native integers to inline PTX.
    /// </summary>
    [RequiresCapability(BackendCapability.InlinePTX)]
    public static void InlinePtxNativeIntegersKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> data)
    {
        int value = (int)data[index];
        CudaAsm.Emit(
            "add.s64 %0, %1, %2;",
            out long sum,
            (nint)value,
            (nuint)value);
        data[index] = sum;
    }

    /// <summary>
    /// Passes operands of every register type to inline PTX.
    /// </summary>
    [RequiresCapability(BackendCapability.InlinePTX)]
    public static void InlinePtxTypesKernel(
        Index1D index, ArrayView1D<long, Stride1D.Dense> data)
    {
        long value = data[index];
        CudaAsm.Emit("add.s64 %0, %1, %1;", out long twice, value);
        CudaAsm.Emit("mul.f32 %0, %1, %2;", out float product, (float)value, 0.5f);
        CudaAsm.Emit("add.f64 %0, %1, %1;", out double sum, (double)value);
        CudaAsm.Emit("mov.b16 %0, %1;", out short word, (short)value);
        CudaAsm.Emit("cvt.u16.u8 %0, %1;", out byte octet, (byte)value);
        CudaAsm.Emit("mov.b16 %0, %1;", out System.Half half, (System.Half)(float)value);
        CudaAsm.Emit(
            "{ .reg .pred p; setp.ne.u32 p, %1, 0; selp.u32 %0, 1, 0, p; }",
            out bool nonZero,
            value != 0);
        data[index] = twice + (long)product + (long)sum + word + octet +
            (long)(float)half + (nonZero ? 1 : 0);
    }

    /// <summary>
    /// Passes an unsigned and a signed byte to inline PTX instructions that read
    /// the whole 16-bit registers they are passed in.
    /// </summary>
    [RequiresCapability(BackendCapability.InlinePTX)]
    public static void InlinePtxByteInputsKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<float, Stride1D.Dense> data)
    {
        CudaAsm.Emit("cvt.rn.f32.u16 %0, %1;", out float unsignedValue, bytes[index]);
        CudaAsm.Emit(
            "cvt.rn.f32.s16 %0, %1;",
            out float signedValue,
            (sbyte)bytes[index]);
        data[index] = unsignedValue + signedValue;
    }

    /// <summary>
    /// Uses inline PTX only on Cuda accelerators, so that every backend can
    /// compile the kernel.
    /// </summary>
    public static void InlinePtxGuardedKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        int lane;
        if (CudaAsm.IsSupported)
            CudaAsm.Emit("mov.u32 %0, %%laneid;", out lane);
        else
            lane = Warp.LaneIndex;
        data[index] = lane;
    }
}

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

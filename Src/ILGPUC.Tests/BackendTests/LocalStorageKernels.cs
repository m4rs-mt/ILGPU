// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalStorageKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using System.Reflection;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Kernels with thread-local storage, shared by the source tests of the backends
/// that start local arrays one element into a longer array.
/// </summary>
internal static class LocalStorageKernels
{
    /// <summary>
    /// Holds four integers in thread memory.
    /// </summary>
    internal unsafe struct LocalBuffer
    {
        public fixed int Data[4];
    }

    /// <summary>
    /// Stores into a local array and into a fixed buffer of a local.
    /// </summary>
    internal static unsafe void LocalStorageKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var values = new int[4];
        values[index & 3] = data[index];
        LocalBuffer buffer;
        buffer.Data[index & 3] = values[(index + 1) & 3];
        data[index] = buffer.Data[(index + 2) & 3];
    }

    /// <summary>
    /// Stores into local arrays of one-byte and two-byte elements.
    /// </summary>
    internal static void NarrowLocalStorageKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data)
    {
        var bytes = new byte[4];
        var shorts = new short[4];
        bytes[index & 3] = (byte)data[index];
        shorts[index & 3] = (short)bytes[(index + 1) & 3];
        data[index] = shorts[(index + 2) & 3];
    }

    /// <summary>
    /// Returns the kernel with the given name.
    /// </summary>
    internal static MethodInfo Get(string name) =>
        typeof(LocalStorageKernels).GetMethod(
            name,
            BindingFlags.NonPublic | BindingFlags.Static)!;
}

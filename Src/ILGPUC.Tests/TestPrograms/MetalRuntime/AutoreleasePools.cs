// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AutoreleasePools.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: AutoreleasePools
// Counts the objects that Metal launches leave in the autorelease pool of the
// calling thread. .NET threads have no pool of their own, so every object left
// there lives until the thread exits: the command buffer and the encoder of every
// launch would pile up on a long-lived thread. Each launch drains a pool of its own.
// A launch that throws while encoding (here for a view of a CPU buffer) ends its
// encoder, as Metal aborts the process for an encoder that is released unended.
// Expected output: no objects left by the first launch (which loads the kernel),
// by a later launch, by many launches and by the synchronization, the failure of
// the launch with the CPU view, and the result.

using System;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;

static class Kernels
{
    public static void IncrementKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data) =>
        data[index] += 1;
}

static class AutoreleasePool
{
    private const string ObjCLibrary = "/usr/lib/libobjc.A.dylib";

    [DllImport(ObjCLibrary, EntryPoint = "objc_autoreleasePoolPush")]
    private static extern IntPtr Push();

    [DllImport(ObjCLibrary, EntryPoint = "objc_autoreleasePoolPop")]
    private static extern void Pop(IntPtr pool);

    /// <summary>
    /// Returns the number of objects the action leaves in a pool of the calling
    /// thread. A pool token is the address of its boundary in the pool page of the
    /// thread, so the next pool follows it directly unless objects were
    /// autoreleased in between.
    /// </summary>
    public static long CountLeftObjects(Action action)
    {
        var pool = Push();
        action();
        var next = Push();
        long count = ((long)next - (long)pool) / IntPtr.Size - 1;
        Pop(next);
        Pop(pool);
        return count;
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: false)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<int>(256);
        buffer.MemSetToZero(stream);
        var view = buffer.View;

        void Launch()
        {
            stream.Launch((Index1D)256, index => Kernels.IncrementKernel(index, view));
        }

        Console.WriteLine($"first launch {AutoreleasePool.CountLeftObjects(Launch)}");
        Console.WriteLine($"launch {AutoreleasePool.CountLeftObjects(Launch)}");
        Console.WriteLine("launches " + AutoreleasePool.CountLeftObjects(() =>
        {
            for (int i = 0; i < 98; i++)
                Launch();
        }));
        Console.WriteLine(
            $"synchronize {AutoreleasePool.CountLeftObjects(stream.Synchronize)}");

        using var cpuAccelerator = CPUDevice.Default.CreateAccelerator(context);
        using var cpuBuffer = cpuAccelerator.DefaultStream.Allocate1D<int>(256);
        var cpuView = cpuBuffer.View;
        try
        {
            stream.Launch(
                (Index1D)256,
                index => Kernels.IncrementKernel(index, cpuView));
            Console.WriteLine("failing launch succeeded");
        }
        catch (InvalidCastException)
        {
            Console.WriteLine("failing launch threw");
        }
        Launch();
        stream.Synchronize();

        var data = buffer.GetAsArray1D();
        Console.WriteLine($"result {data[0]} {data[255]}");
    }
}

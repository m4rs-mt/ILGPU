// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelGroupLimit.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: KernelGroupLimit
// The registers and other resources of a loaded kernel can limit its groups to
// fewer threads than the device allows. Every accelerator reports this limit as the
// maximum group size of the loaded kernel, uses it for implicitly grouped launches,
// and rejects larger explicit groups, since a launch with larger groups fails or
// runs no threads. The program loads a kernel that keeps 128 values live in
// registers, which pushes the limit of the function below that of the device on
// Cuda devices, and checks that the limit is within the limit of the device, that
// it equals the limit the driver reports for the loaded function (queried here
// directly through the driver library, with the attribute values of the Cuda
// driver, HIP and OpenCL APIs, and clamped to the limit of the device), that the
// limit of a Cuda function is below that of the device, that the automatic group
// size fits it and is the group size of an implicitly grouped launch, that an explicit
// launch with groups of the limit runs all threads, and that groups above the limit
// are rejected. The driver is not queried on the CPU and Metal accelerators, which
// bound the limit in other ways and are covered by other programs.
// Expected output: limit ok, driver limit ok, function limit ok, auto ok,
// implicit 4096 threads 4096 group ok, grouped driver limit ok,
// explicit limit threads ok, explicit above limit rejected ok.

using System;
using System.Reflection;
using System.Runtime.InteropServices;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.OpenCL;
using ILGPU.Runtime.ROCm;

static class Kernels
{
    // Counts its threads in counts[0] and records the largest group in counts[1].
    // The 128 accumulators of Heavy stay live across its loop, which needs more than
    // 128 registers per thread and limits a Cuda function to fewer than 512 threads
    // per block (a Cuda block of 1024 threads has 64 registers per thread).
    public static void HeavyImplicitKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> counts,
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output,
        int n)
    {
        Atomic.Add(ref counts[0], 1);
        Atomic.Max(ref counts[1], Group.Dimension);
        output[(int)index % 2] = Heavy(input, n, (int)index);
    }

    public static void HeavyGroupedKernel(
        ArrayView1D<int, Stride1D.Dense> counts,
        ArrayView1D<float, Stride1D.Dense> input,
        ArrayView1D<float, Stride1D.Dense> output,
        int n)
    {
        Atomic.Add(ref counts[0], 1);
        Atomic.Max(ref counts[1], Group.Dimension);
        output[(int)Grid.GlobalThreadIndex % 2] =
            Heavy(input, n, (int)Grid.GlobalThreadIndex);
    }

    static float Heavy(ArrayView1D<float, Stride1D.Dense> input, int n, int seed)
    {
        float a0 = seed + 0, a1 = seed + 1, a2 = seed + 2, a3 = seed + 3;
        float a4 = seed + 4, a5 = seed + 5, a6 = seed + 6, a7 = seed + 7;
        float a8 = seed + 8, a9 = seed + 9, a10 = seed + 10, a11 = seed + 11;
        float a12 = seed + 12, a13 = seed + 13, a14 = seed + 14, a15 = seed + 15;
        float a16 = seed + 16, a17 = seed + 17, a18 = seed + 18, a19 = seed + 19;
        float a20 = seed + 20, a21 = seed + 21, a22 = seed + 22, a23 = seed + 23;
        float a24 = seed + 24, a25 = seed + 25, a26 = seed + 26, a27 = seed + 27;
        float a28 = seed + 28, a29 = seed + 29, a30 = seed + 30, a31 = seed + 31;
        float a32 = seed + 32, a33 = seed + 33, a34 = seed + 34, a35 = seed + 35;
        float a36 = seed + 36, a37 = seed + 37, a38 = seed + 38, a39 = seed + 39;
        float a40 = seed + 40, a41 = seed + 41, a42 = seed + 42, a43 = seed + 43;
        float a44 = seed + 44, a45 = seed + 45, a46 = seed + 46, a47 = seed + 47;
        float a48 = seed + 48, a49 = seed + 49, a50 = seed + 50, a51 = seed + 51;
        float a52 = seed + 52, a53 = seed + 53, a54 = seed + 54, a55 = seed + 55;
        float a56 = seed + 56, a57 = seed + 57, a58 = seed + 58, a59 = seed + 59;
        float a60 = seed + 60, a61 = seed + 61, a62 = seed + 62, a63 = seed + 63;
        float a64 = seed + 64, a65 = seed + 65, a66 = seed + 66, a67 = seed + 67;
        float a68 = seed + 68, a69 = seed + 69, a70 = seed + 70, a71 = seed + 71;
        float a72 = seed + 72, a73 = seed + 73, a74 = seed + 74, a75 = seed + 75;
        float a76 = seed + 76, a77 = seed + 77, a78 = seed + 78, a79 = seed + 79;
        float a80 = seed + 80, a81 = seed + 81, a82 = seed + 82, a83 = seed + 83;
        float a84 = seed + 84, a85 = seed + 85, a86 = seed + 86, a87 = seed + 87;
        float a88 = seed + 88, a89 = seed + 89, a90 = seed + 90, a91 = seed + 91;
        float a92 = seed + 92, a93 = seed + 93, a94 = seed + 94, a95 = seed + 95;
        float a96 = seed + 96, a97 = seed + 97, a98 = seed + 98, a99 = seed + 99;
        float a100 = seed + 100, a101 = seed + 101, a102 = seed + 102, a103 = seed + 103;
        float a104 = seed + 104, a105 = seed + 105, a106 = seed + 106, a107 = seed + 107;
        float a108 = seed + 108, a109 = seed + 109, a110 = seed + 110, a111 = seed + 111;
        float a112 = seed + 112, a113 = seed + 113, a114 = seed + 114, a115 = seed + 115;
        float a116 = seed + 116, a117 = seed + 117, a118 = seed + 118, a119 = seed + 119;
        float a120 = seed + 120, a121 = seed + 121, a122 = seed + 122, a123 = seed + 123;
        float a124 = seed + 124, a125 = seed + 125, a126 = seed + 126, a127 = seed + 127;
        for (int i = 0; i < n; ++i)
        {
            float v = input[i];
            a0 = a0 * v + a127; a1 = a1 * v + a0; a2 = a2 * v + a1;
            a3 = a3 * v + a2; a4 = a4 * v + a3; a5 = a5 * v + a4;
            a6 = a6 * v + a5; a7 = a7 * v + a6; a8 = a8 * v + a7;
            a9 = a9 * v + a8; a10 = a10 * v + a9; a11 = a11 * v + a10;
            a12 = a12 * v + a11; a13 = a13 * v + a12; a14 = a14 * v + a13;
            a15 = a15 * v + a14; a16 = a16 * v + a15; a17 = a17 * v + a16;
            a18 = a18 * v + a17; a19 = a19 * v + a18; a20 = a20 * v + a19;
            a21 = a21 * v + a20; a22 = a22 * v + a21; a23 = a23 * v + a22;
            a24 = a24 * v + a23; a25 = a25 * v + a24; a26 = a26 * v + a25;
            a27 = a27 * v + a26; a28 = a28 * v + a27; a29 = a29 * v + a28;
            a30 = a30 * v + a29; a31 = a31 * v + a30; a32 = a32 * v + a31;
            a33 = a33 * v + a32; a34 = a34 * v + a33; a35 = a35 * v + a34;
            a36 = a36 * v + a35; a37 = a37 * v + a36; a38 = a38 * v + a37;
            a39 = a39 * v + a38; a40 = a40 * v + a39; a41 = a41 * v + a40;
            a42 = a42 * v + a41; a43 = a43 * v + a42; a44 = a44 * v + a43;
            a45 = a45 * v + a44; a46 = a46 * v + a45; a47 = a47 * v + a46;
            a48 = a48 * v + a47; a49 = a49 * v + a48; a50 = a50 * v + a49;
            a51 = a51 * v + a50; a52 = a52 * v + a51; a53 = a53 * v + a52;
            a54 = a54 * v + a53; a55 = a55 * v + a54; a56 = a56 * v + a55;
            a57 = a57 * v + a56; a58 = a58 * v + a57; a59 = a59 * v + a58;
            a60 = a60 * v + a59; a61 = a61 * v + a60; a62 = a62 * v + a61;
            a63 = a63 * v + a62; a64 = a64 * v + a63; a65 = a65 * v + a64;
            a66 = a66 * v + a65; a67 = a67 * v + a66; a68 = a68 * v + a67;
            a69 = a69 * v + a68; a70 = a70 * v + a69; a71 = a71 * v + a70;
            a72 = a72 * v + a71; a73 = a73 * v + a72; a74 = a74 * v + a73;
            a75 = a75 * v + a74; a76 = a76 * v + a75; a77 = a77 * v + a76;
            a78 = a78 * v + a77; a79 = a79 * v + a78; a80 = a80 * v + a79;
            a81 = a81 * v + a80; a82 = a82 * v + a81; a83 = a83 * v + a82;
            a84 = a84 * v + a83; a85 = a85 * v + a84; a86 = a86 * v + a85;
            a87 = a87 * v + a86; a88 = a88 * v + a87; a89 = a89 * v + a88;
            a90 = a90 * v + a89; a91 = a91 * v + a90; a92 = a92 * v + a91;
            a93 = a93 * v + a92; a94 = a94 * v + a93; a95 = a95 * v + a94;
            a96 = a96 * v + a95; a97 = a97 * v + a96; a98 = a98 * v + a97;
            a99 = a99 * v + a98; a100 = a100 * v + a99; a101 = a101 * v + a100;
            a102 = a102 * v + a101; a103 = a103 * v + a102; a104 = a104 * v + a103;
            a105 = a105 * v + a104; a106 = a106 * v + a105; a107 = a107 * v + a106;
            a108 = a108 * v + a107; a109 = a109 * v + a108; a110 = a110 * v + a109;
            a111 = a111 * v + a110; a112 = a112 * v + a111; a113 = a113 * v + a112;
            a114 = a114 * v + a113; a115 = a115 * v + a114; a116 = a116 * v + a115;
            a117 = a117 * v + a116; a118 = a118 * v + a117; a119 = a119 * v + a118;
            a120 = a120 * v + a119; a121 = a121 * v + a120; a122 = a122 * v + a121;
            a123 = a123 * v + a122; a124 = a124 * v + a123; a125 = a125 * v + a124;
            a126 = a126 * v + a125; a127 = a127 * v + a126;
        }
        return a0 + a1 + a2 + a3 + a4 + a5 + a6 + a7 +
            a8 + a9 + a10 + a11 + a12 + a13 + a14 + a15 +
            a16 + a17 + a18 + a19 + a20 + a21 + a22 + a23 +
            a24 + a25 + a26 + a27 + a28 + a29 + a30 + a31 +
            a32 + a33 + a34 + a35 + a36 + a37 + a38 + a39 +
            a40 + a41 + a42 + a43 + a44 + a45 + a46 + a47 +
            a48 + a49 + a50 + a51 + a52 + a53 + a54 + a55 +
            a56 + a57 + a58 + a59 + a60 + a61 + a62 + a63 +
            a64 + a65 + a66 + a67 + a68 + a69 + a70 + a71 +
            a72 + a73 + a74 + a75 + a76 + a77 + a78 + a79 +
            a80 + a81 + a82 + a83 + a84 + a85 + a86 + a87 +
            a88 + a89 + a90 + a91 + a92 + a93 + a94 + a95 +
            a96 + a97 + a98 + a99 + a100 + a101 + a102 + a103 +
            a104 + a105 + a106 + a107 + a108 + a109 + a110 + a111 +
            a112 + a113 + a114 + a115 + a116 + a117 + a118 + a119 +
            a120 + a121 + a122 + a123 + a124 + a125 + a126 + a127;
    }
}

static class Program
{
    delegate int GetAttributeDelegate(out int value, int attribute, IntPtr function);

    delegate int GetWorkGroupInfoDelegate(
        IntPtr kernel,
        IntPtr device,
        int info,
        UIntPtr size,
        out UIntPtr value,
        IntPtr sizeRet);

    /// <summary>
    /// Loads the first available driver library of the given names and returns the
    /// delegate of the given exported function.
    /// </summary>
    static T GetDriverFunction<T>(string function, params string[] libraries)
        where T : Delegate
    {
        foreach (var library in libraries)
        {
            if (NativeLibrary.TryLoad(library, out var handle) &&
                NativeLibrary.TryGetExport(handle, function, out var address))
            {
                return Marshal.GetDelegateForFunctionPointer<T>(address);
            }
        }
        throw new InvalidOperationException($"Driver function {function} not found");
    }

    /// <summary>
    /// Returns the maximum number of threads per group of the loaded kernel as
    /// reported by the driver of the accelerator, which this program queries
    /// independent of the accelerator implementation, or null for accelerators
    /// without such a driver query.
    /// </summary>
    static int? GetDriverMaxNumThreadsPerGroup(Accelerator accelerator, Kernel kernel)
    {
        accelerator.Bind();
        switch (accelerator)
        {
            case CudaAccelerator:
                // cuFuncGetAttribute, CU_FUNC_ATTRIBUTE_MAX_THREADS_PER_BLOCK = 0
                var cuFuncGetAttribute = GetDriverFunction<GetAttributeDelegate>(
                    "cuFuncGetAttribute", "nvcuda", "libcuda.so.1", "libcuda.so");
                if (cuFuncGetAttribute(
                    out int cudaMax,
                    0,
                    ((CudaKernel)kernel).FunctionPtr) != 0)
                {
                    throw new InvalidOperationException("cuFuncGetAttribute failed");
                }
                return cudaMax;
            case ROCmAccelerator:
                // hipFuncGetAttribute, HIP_FUNC_ATTRIBUTE_MAX_THREADS_PER_BLOCK = 0
                var hipFuncGetAttribute = GetDriverFunction<GetAttributeDelegate>(
                    "hipFuncGetAttribute",
                    "libamdhip64.so",
                    "libamdhip64.so.6",
                    "amdhip64.dll");
                if (hipFuncGetAttribute(
                    out int hipMax,
                    0,
                    ((ROCmKernel)kernel).FunctionHandle) != 0)
                {
                    throw new InvalidOperationException("hipFuncGetAttribute failed");
                }
                return hipMax;
            case CLAccelerator clAccelerator:
                // clGetKernelWorkGroupInfo, CL_KERNEL_WORK_GROUP_SIZE = 0x11B0
                var clGetKernelWorkGroupInfo =
                    GetDriverFunction<GetWorkGroupInfoDelegate>(
                        "clGetKernelWorkGroupInfo",
                        "OpenCL",
                        "libOpenCL.so.1",
                        "libOpenCL.so",
                        "/System/Library/Frameworks/OpenCL.framework/OpenCL");
                if (clGetKernelWorkGroupInfo(
                    ((CLKernel)kernel).KernelPtr,
                    clAccelerator.DeviceId,
                    0x11B0,
                    (UIntPtr)UIntPtr.Size,
                    out var clMax,
                    IntPtr.Zero) != 0)
                {
                    throw new InvalidOperationException(
                        "clGetKernelWorkGroupInfo failed");
                }
                return (int)Math.Min(clMax.ToUInt64(), int.MaxValue);
            default:
                return null;
        }
    }

    /// <summary>
    /// Loads the generated compiled kernel of the given kernel again and returns
    /// the new loaded kernel, which replaces the one that the launch used and
    /// leaves it alive until the accelerator is disposed. The limits of both
    /// agree, because loading a kernel is deterministic.
    /// </summary>
    static Kernel GetLoadedKernel(Accelerator accelerator, string kernelName)
    {
        foreach (var type in typeof(Program).Assembly.GetTypes())
        {
            if (!type.IsSubclassOf(typeof(CompiledKernel)) ||
                !type.Name.Contains(kernelName, StringComparison.Ordinal))
            {
                continue;
            }
            var field = type.GetField(
                "Instance",
                BindingFlags.Public | BindingFlags.Static)!;
            return accelerator.LoadCompiledKernel(
                (CompiledKernel)field.GetValue(null)!);
        }
        throw new InvalidOperationException($"No compiled kernel {kernelName}");
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        using var counts = stream.Allocate1D<int>(2);
        using var output = stream.Allocate1D<float>(2);
        using var input = stream.Allocate1D(new float[] { 1.0f, 1.0f });
        var countView = counts.View;
        var inputView = input.View;
        var outputView = output.View;

        // Implicitly grouped launch
        counts.MemSetToZero();
        stream.Launch(
            (Index1D)4096,
            index => Kernels.HeavyImplicitKernel(
                index, countView, inputView, outputView, 2));
        stream.Synchronize();
        var implicitKernel = GetLoadedKernel(accelerator, "HeavyImplicitKernel");
        int limit = implicitKernel.MaxNumThreadsPerGroup
            ?? accelerator.MaxNumThreadsPerGroup;
        var values = counts.GetAsArray1D();
        Console.WriteLine(
            limit >= 1 && limit <= accelerator.MaxNumThreadsPerGroup
                ? "limit ok"
                : $"limit {limit} device {accelerator.MaxNumThreadsPerGroup}");
        int? driverLimit = GetDriverMaxNumThreadsPerGroup(accelerator, implicitKernel);
        Console.WriteLine(
            driverLimit is not int driverMax ||
            limit == Math.Min(driverMax, accelerator.MaxNumThreadsPerGroup)
                ? "driver limit ok"
                : $"driver limit {driverLimit} kernel {limit} " +
                    $"device {accelerator.MaxNumThreadsPerGroup}");
        Console.WriteLine(
            accelerator is not CudaAccelerator ||
            limit < accelerator.MaxNumThreadsPerGroup
                ? "function limit ok"
                : $"function limit {limit} device {accelerator.MaxNumThreadsPerGroup}");
        Console.WriteLine(
            implicitKernel.AutoGroupSize >= 1 && implicitKernel.AutoGroupSize <= limit
                ? "auto ok" : $"auto {implicitKernel.AutoGroupSize} limit {limit}");
        Console.WriteLine(
            $"implicit 4096 threads {values[0]} group " +
            (values[1] == implicitKernel.AutoGroupSize
                ? "ok"
                : $"{values[1]} auto {implicitKernel.AutoGroupSize} limit {limit}"));

        // Explicitly grouped launches. The kernel is a second function, which can
        // have another limit, so it is loaded by a small launch first.
        stream.Launch(
            new KernelConfig(1, 1),
            _ => Kernels.HeavyGroupedKernel(
                countView, inputView, outputView, 2));
        stream.Synchronize();
        var groupedKernel = GetLoadedKernel(accelerator, "HeavyGroupedKernel");
        int groupedLimit = groupedKernel.MaxNumThreadsPerGroup
            ?? accelerator.MaxNumThreadsPerGroup;
        int? groupedDriverLimit =
            GetDriverMaxNumThreadsPerGroup(accelerator, groupedKernel);
        Console.WriteLine(
            groupedDriverLimit is not int groupedDriverMax ||
            groupedLimit == Math.Min(groupedDriverMax, accelerator.MaxNumThreadsPerGroup)
                ? "grouped driver limit ok"
                : $"grouped driver limit {groupedDriverLimit} kernel {groupedLimit}");
        counts.MemSetToZero();
        stream.Launch(
            new KernelConfig(4, groupedLimit),
            _ => Kernels.HeavyGroupedKernel(
                countView, inputView, outputView, 2));
        stream.Synchronize();
        values = counts.GetAsArray1D();
        Console.WriteLine(
            values[0] == 4 * groupedLimit && values[1] == groupedLimit
                ? "explicit limit threads ok"
                : $"explicit limit threads {values[0]} group {values[1]} " +
                    $"limit {groupedLimit}");

        // A group above the limit of the kernel is rejected
        int aboveLimit = groupedLimit + 1;
        counts.MemSetToZero();
        bool rejected = false;
        try
        {
            stream.Launch(
                new KernelConfig(4, aboveLimit),
                _ => Kernels.HeavyGroupedKernel(
                countView, inputView, outputView, 2));
            stream.Synchronize();
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or ArgumentException)
        {
            rejected = true;
        }
        values = counts.GetAsArray1D();
        Console.WriteLine(
            rejected && values[0] == 0
                ? "explicit above limit rejected ok"
                : $"explicit above limit rejected {rejected} threads {values[0]}");
    }
}

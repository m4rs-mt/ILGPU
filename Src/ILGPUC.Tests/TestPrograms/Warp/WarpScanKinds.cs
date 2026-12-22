// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpScanKinds.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WarpScanKinds
// Inclusive and exclusive warp scans of per-lane values with every operation
// but Add: Min, Max, And, Or and Xor. The exclusive scans take the identity of
// their operation (int.MaxValue for Min, int.MinValue for Max, -1 for And,
// 0 for Or and Xor), which is not zero for Min, Max and And. A second kernel
// scans bytes with Min and Max and the identities 255 and 0. A third kernel
// stores the results of byte and sbyte scans and reductions into integers, so
// that bytes above 127 must be zero-extended (a byte of 200 stays 200) and
// negative sbytes sign-extended.
// Expected output: inclusive mismatches 0, exclusive mismatches 0,
// byte mismatches 0, widening mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public const int NumScans = 10;

    public static int Value(int lane) => (lane * 7 + 3) % 13 + 1;

    public static void WarpScanKindsKernel(ArrayView1D<int, Stride1D.Dense> output)
    {
        int value = Value(Warp.LaneIndex);
        int offset = Warp.LaneIndex * NumScans;
        output[offset] = Warp.InclusiveScan(value, XMath.Min);
        output[offset + 1] = Warp.InclusiveScan(value, XMath.Max);
        output[offset + 2] = Warp.InclusiveScan(value, (a, b) => a & b);
        output[offset + 3] = Warp.InclusiveScan(value, (a, b) => a | b);
        output[offset + 4] = Warp.InclusiveScan(value, (a, b) => a ^ b);
        output[offset + 5] = Warp.ExclusiveScan(value, int.MaxValue, XMath.Min);
        output[offset + 6] = Warp.ExclusiveScan(value, int.MinValue, XMath.Max);
        output[offset + 7] = Warp.ExclusiveScan(value, -1, (a, b) => a & b);
        output[offset + 8] = Warp.ExclusiveScan(value, 0, (a, b) => a | b);
        output[offset + 9] = Warp.ExclusiveScan(value, 0, (a, b) => a ^ b);
    }

    public static void ByteScanKernel(ArrayView1D<byte, Stride1D.Dense> output)
    {
        byte value = (byte)(Value(Warp.LaneIndex) * 17);
        int offset = Warp.LaneIndex * 4;
        output[offset] = Warp.InclusiveScan(value, XMath.Min);
        output[offset + 1] = Warp.InclusiveScan(value, XMath.Max);
        output[offset + 2] = Warp.ExclusiveScan(value, (byte)255, XMath.Min);
        output[offset + 3] = Warp.ExclusiveScan(value, (byte)0, XMath.Max);
    }

    public const int NumWidened = 6;

    public static sbyte SignedValue(int lane) => (sbyte)(Value(lane) * 17 - 110);

    public static void WidenedKernel(ArrayView1D<int, Stride1D.Dense> output)
    {
        byte value = (byte)(Value(Warp.LaneIndex) * 17);
        sbyte signedValue = SignedValue(Warp.LaneIndex);
        int offset = Warp.LaneIndex * NumWidened;
        output[offset] = Warp.InclusiveScan(value, XMath.Max);
        output[offset + 1] = Warp.ExclusiveScan(value, (byte)255, XMath.Min);
        output[offset + 2] = Warp.AllReduce(value, XMath.Max);
        output[offset + 3] = Warp.InclusiveScan(signedValue, XMath.Min);
        output[offset + 4] = Warp.ExclusiveScan(signedValue, sbyte.MaxValue, XMath.Min);
        output[offset + 5] = Warp.AllReduce(signedValue, XMath.Min);
    }
}

static class Program
{
    static int Apply(int kind, int a, int b) => kind switch
    {
        0 => Math.Min(a, b),
        1 => Math.Max(a, b),
        2 => a & b,
        3 => a | b,
        _ => a ^ b,
    };

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;
        int warpSize = accelerator.WarpSize;

        var identities = new[] { int.MaxValue, int.MinValue, -1, 0, 0 };
        using (var output = stream.Allocate1D<int>(warpSize * Kernels.NumScans))
        {
            stream.Launch(new KernelConfig(1, warpSize), index =>
                Kernels.WarpScanKindsKernel(output.View));
            stream.Synchronize();

            var values = output.GetAsArray1D();
            int inclusive = 0;
            int exclusive = 0;
            for (int kind = 0; kind < 5; ++kind)
            {
                int prefix = Kernels.Value(0);
                for (int lane = 0; lane < warpSize; ++lane)
                {
                    int offset = lane * Kernels.NumScans;
                    if (lane > 0)
                        prefix = Apply(kind, prefix, Kernels.Value(lane));
                    if (values[offset + kind] != prefix)
                        ++inclusive;

                    int expected = lane == 0
                        ? identities[kind]
                        : Apply(kind, identities[kind], PrefixBefore(kind, lane));
                    if (values[offset + 5 + kind] != expected)
                        ++exclusive;
                }
            }
            Console.WriteLine($"inclusive mismatches {inclusive}");
            Console.WriteLine($"exclusive mismatches {exclusive}");
        }

        using (var output = stream.Allocate1D<byte>(warpSize * 4))
        {
            stream.Launch(new KernelConfig(1, warpSize), index =>
                Kernels.ByteScanKernel(output.View));
            stream.Synchronize();

            var values = output.GetAsArray1D();
            int mismatches = 0;
            int min = 255;
            int max = 0;
            for (int lane = 0; lane < warpSize; ++lane)
            {
                int value = (byte)(Kernels.Value(lane) * 17);
                int minBefore = min;
                int maxBefore = max;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
                if (values[lane * 4] != min ||
                    values[lane * 4 + 1] != max ||
                    values[lane * 4 + 2] != minBefore ||
                    values[lane * 4 + 3] != maxBefore)
                {
                    ++mismatches;
                }
            }
            Console.WriteLine($"byte mismatches {mismatches}");
        }

        using (var output = stream.Allocate1D<int>(warpSize * Kernels.NumWidened))
        {
            stream.Launch(new KernelConfig(1, warpSize), index =>
                Kernels.WidenedKernel(output.View));
            stream.Synchronize();

            var values = output.GetAsArray1D();
            int mismatches = 0;
            int max = 0;
            int min = 255;
            int maxAll = 0;
            int signedMin = sbyte.MaxValue;
            int signedMinAll = sbyte.MaxValue;
            for (int lane = 0; lane < warpSize; ++lane)
            {
                maxAll = Math.Max(maxAll, (byte)(Kernels.Value(lane) * 17));
                signedMinAll = Math.Min(signedMinAll, Kernels.SignedValue(lane));
            }
            for (int lane = 0; lane < warpSize; ++lane)
            {
                int value = (byte)(Kernels.Value(lane) * 17);
                int signedValue = Kernels.SignedValue(lane);
                int minBefore = min;
                int signedMinBefore = signedMin;
                max = Math.Max(max, value);
                min = Math.Min(min, value);
                signedMin = Math.Min(signedMin, signedValue);
                int offset = lane * Kernels.NumWidened;
                if (values[offset] != max ||
                    values[offset + 1] != minBefore ||
                    values[offset + 2] != maxAll ||
                    values[offset + 3] != signedMin ||
                    values[offset + 4] != signedMinBefore ||
                    values[offset + 5] != signedMinAll)
                {
                    ++mismatches;
                }
            }
            Console.WriteLine($"widening mismatches {mismatches}");
        }
    }

    /// <summary>
    /// The scan of the values of all lanes before the given lane.
    /// </summary>
    static int PrefixBefore(int kind, int lane)
    {
        int result = Kernels.Value(0);
        for (int i = 1; i < lane; ++i)
            result = Apply(kind, result, Kernels.Value(i));
        return result;
    }
}

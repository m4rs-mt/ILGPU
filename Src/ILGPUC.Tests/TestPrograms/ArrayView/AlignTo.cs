// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlignTo.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: AlignTo
// Kernel aligns views to an alignment in bytes. Each case works on its own 64-byte
// block of a zeroed buffer (buffers start at 16-byte aligned addresses): it splits a
// view of the block with AlignTo, stores a marker 0x50 in the first prefix element and
// a marker 0x4d in the first main element. The prefix must hold the elements before
// the first element whose address is aligned (at most the whole view), and the main
// view the remaining elements.
// Expected output per case: "prefix length, main length, byte offset in the block of
// the prefix marker, byte offset of the main marker (-1: none)"
//   1 15 3 4       bytes [3, 19) to 4
//   11 21 5 16     bytes [5, 37) to 16
//   0 8 -1 8       bytes [8, 16) to 8 (already aligned)
//   2 0 1 -1       bytes [1, 3) to 16 (no aligned element in the view)
//   3 3 4 16       ints [1, 7) to 16
//   1 7 6 8        shorts [3, 11) to 8
//   0 3 -1 12      12-byte structs [1, 4) to 16 (4 bytes are less than one element)
//   1 3 8 16       longs [1, 5) to 16 (AlignTo16)
// SharedAlignToKernel: the bytes [3, 19) of a shared view of 64 bytes (8 longs, so its
// start is 8-byte aligned) split at 8 bytes. Expected output: the same four values
//   5 11 3 8       bytes [3, 19) to 8
// PerLaneAlignToKernel: thread t splits the bytes [33t, 33t + 24) of a second buffer,
// whose start differs per thread, at 8 bytes and writes the same markers. Expected
// output: the prefix lengths, the main lengths, the offsets of the prefix markers and
// the offsets of the main markers relative to 33t, one line each
//   0 7 6 5 4 3 2 1
//   24 17 18 19 20 21 22 23
//   -1 0 0 0 0 0 0 0
//   0 7 6 5 4 3 2 1

using System;
using ILGPU;
using ILGPU.Runtime;

struct Int3
{
    public int A;
    public int B;
    public int C;

    public Int3(int value)
    {
        A = value;
        B = value;
        C = value;
    }
}

static class Kernels
{
    public const int BlockSize = 64;
    public const int Cases = 8;

    static void Split<T>(
        ArrayView<T> view,
        int alignment,
        T prefixMarker,
        T mainMarker,
        ArrayView<long> lengths,
        int index)
        where T : unmanaged
    {
        var (prefix, main) = view.AlignTo(alignment);
        if (prefix.Length > 0)
            prefix[0] = prefixMarker;
        if (main.Length > 0)
            main[0] = mainMarker;
        lengths[index * 2] = prefix.Length;
        lengths[index * 2 + 1] = main.Length;
    }

    public static void AlignToKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<long, Stride1D.Dense> lengths)
    {
        if (index.X != 0)
            return;

        var all = bytes.AsContiguous();
        var output = lengths.AsContiguous();
        Split(all.SubView(0 * BlockSize + 3, 16), 4, (byte)0x50, (byte)0x4d, output, 0);
        Split(all.SubView(1 * BlockSize + 5, 32), 16, (byte)0x50, (byte)0x4d, output, 1);
        Split(all.SubView(2 * BlockSize + 8, 8), 8, (byte)0x50, (byte)0x4d, output, 2);
        Split(all.SubView(3 * BlockSize + 1, 2), 16, (byte)0x50, (byte)0x4d, output, 3);

        var ints = all.SubView(4 * BlockSize, BlockSize).Cast<int>().SubView(1, 6);
        Split(ints, 16, 0x50505050, 0x4d4d4d4d, output, 4);

        var shorts = all.SubView(5 * BlockSize, BlockSize).Cast<short>().SubView(3, 8);
        Split(shorts, 8, (short)0x5050, (short)0x4d4d, output, 5);

        var structs = all.SubView(6 * BlockSize, BlockSize).Cast<Int3>().SubView(1, 3);
        Split(structs, 16, new Int3(0x50505050), new Int3(0x4d4d4d4d), output, 6);

        var longs = all.SubView(7 * BlockSize, BlockSize).Cast<long>().SubView(1, 4);
        var (prefix, main) = longs.AlignTo16();
        prefix[0] = 0x5050505050505050L;
        main[0] = 0x4d4d4d4d4d4d4d4dL;
        output[14] = prefix.Length;
        output[15] = main.Length;
    }

    public static void SharedAlignToKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> lengths)
    {
        if (index.X != 0)
            return;

        var longs = Group.GetSharedMemory<long>(BlockSize / 8);
        for (int i = 0; i < longs.IntLength; ++i)
            longs[i] = 0;
        var bytes = longs.Cast<byte>();
        var output = lengths.AsContiguous();
        Split(bytes.SubView(3, 16), 8, (byte)0x50, (byte)0x4d, output, Cases);

        // The offsets of the markers in the shared view
        output[Cases * 2 + 2] = -1;
        output[Cases * 2 + 3] = -1;
        for (int i = 0; i < BlockSize; ++i)
        {
            if (bytes[i] == 0x50)
                output[Cases * 2 + 2] = i;
            if (bytes[i] == 0x4d)
                output[Cases * 2 + 3] = i;
        }
    }

    public const int Lanes = 8;
    public const int LaneStride = 33;

    public static void PerLaneAlignToKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> bytes,
        ArrayView1D<long, Stride1D.Dense> lengths)
    {
        var view = bytes.AsContiguous().SubView(index.X * LaneStride, 24);
        Split(view, 8, (byte)0x50, (byte)0x4d, lengths.AsContiguous(), index.X);
    }
}

static class Program
{
    static int Find(byte[] data, int start, int length, byte marker)
    {
        for (int i = 0; i < length; ++i)
        {
            if (data[start + i] == marker)
                return i;
        }
        return -1;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var bytes = stream.Allocate1D<byte>(Kernels.Cases * Kernels.BlockSize);
        using var lengths = stream.Allocate1D<long>(Kernels.Cases * 2 + 4);
        bytes.View.MemSetToZero(stream);
        lengths.View.MemSetToZero(stream);
        stream.Launch(
            (Index1D)1,
            index => Kernels.AlignToKernel(index, bytes.View, lengths.View));
        stream.Synchronize();

        var data = bytes.GetAsArray1D();
        var values = lengths.GetAsArray1D();
        for (int i = 0; i < Kernels.Cases; ++i)
        {
            Console.WriteLine(
                $"{values[i * 2]} {values[i * 2 + 1]} " +
                $"{Find(data, i * Kernels.BlockSize, Kernels.BlockSize, 0x50)} " +
                $"{Find(data, i * Kernels.BlockSize, Kernels.BlockSize, 0x4d)}");
        }

        stream.Launch(
            (Index1D)1,
            index => Kernels.SharedAlignToKernel(index, lengths.View));
        stream.Synchronize();
        values = lengths.GetAsArray1D();
        Console.WriteLine(
            $"{values[Kernels.Cases * 2]} {values[Kernels.Cases * 2 + 1]} " +
            $"{values[Kernels.Cases * 2 + 2]} {values[Kernels.Cases * 2 + 3]}");

        using var laneBytes = stream.Allocate1D<byte>(
            Kernels.Lanes * Kernels.LaneStride);
        using var laneLengths = stream.Allocate1D<long>(Kernels.Lanes * 2);
        laneBytes.View.MemSetToZero(stream);
        stream.Launch(
            (Index1D)Kernels.Lanes,
            index => Kernels.PerLaneAlignToKernel(
                index,
                laneBytes.View,
                laneLengths.View));
        stream.Synchronize();

        var laneData = laneBytes.GetAsArray1D();
        var laneValues = laneLengths.GetAsArray1D();
        var prefixes = new long[Kernels.Lanes];
        var mains = new long[Kernels.Lanes];
        var prefixMarkers = new int[Kernels.Lanes];
        var mainMarkers = new int[Kernels.Lanes];
        for (int t = 0; t < Kernels.Lanes; ++t)
        {
            prefixes[t] = laneValues[t * 2];
            mains[t] = laneValues[t * 2 + 1];
            prefixMarkers[t] = Find(laneData, t * Kernels.LaneStride, 24, 0x50);
            mainMarkers[t] = Find(laneData, t * Kernels.LaneStride, 24, 0x4d);
        }
        Console.WriteLine(string.Join(" ", prefixes));
        Console.WriteLine(string.Join(" ", mains));
        Console.WriteLine(string.Join(" ", prefixMarkers));
        Console.WriteLine(string.Join(" ", mainMarkers));
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanChecks.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Shared source of the scan test programs: runs inclusive and exclusive scans of one
// length (int sum, uint max, long min, float sum; in place; strided views; a shorter
// target; planned temporary buffers) and counts the elements that differ from a CPU
// reference. The section of the first mismatch goes to stderr.

using System;
using ILGPU;
using ILGPU.Runtime;
using ILGPU.ScanReduce;

static class ScanChecks
{
    static int _mismatches;
    static string _section = string.Empty;
    static string? _firstMismatch;

    static void Check(bool condition)
    {
        if (!condition)
        {
            ++_mismatches;
            _firstMismatch ??= _section;
        }
    }

    /// <summary>
    /// Runs all scans of the given length and returns the number of mismatches.
    /// </summary>
    public static int Run(Accelerator accelerator, AcceleratorStream stream, int n)
    {
        _mismatches = 0;
        _firstMismatch = null;

        var ints = new int[n];
        var uints = new uint[n];
        var longs = new long[n];
        var floats = new float[n];
        for (int i = 0; i < n; ++i)
        {
            ints[i] = (i * 7 + 3) % 11 - 5;
            uints[i] = unchecked((uint)i * 2654435761u) >> 7;
            longs[i] = (long)i * 1_000_003L % 999_983L - 500_000L;
            floats[i] = i % 7;
        }

        using var intSource = stream.Allocate1D<int>(n);
        using var intTarget = stream.Allocate1D<int>(n);
        intSource.View.CopyFromCPU(stream, ints);

        _section = "inclusive int sum";
        stream.InclusiveScan(intSource.View, intTarget.View, 0, (a, b) => a + b);
        stream.Synchronize();
        CheckInts(intTarget.GetAsArray1D(), Inclusive(ints, n));

        _section = "exclusive int sum";
        stream.ExclusiveScan(intSource.View, intTarget.View, 0, (a, b) => a + b);
        stream.Synchronize();
        CheckInts(intTarget.GetAsArray1D(), Exclusive(ints, n));

        _section = "inclusive uint max";
        using (var source = stream.Allocate1D<uint>(n))
        using (var target = stream.Allocate1D<uint>(n))
        {
            source.View.CopyFromCPU(stream, uints);
            stream.InclusiveScan(source.View, target.View, 0u, (a, b) => Math.Max(a, b));
            stream.Synchronize();
            var actual = target.GetAsArray1D();
            uint expected = 0u;
            for (int i = 0; i < n; ++i)
            {
                expected = Math.Max(expected, uints[i]);
                Check(actual[i] == expected);
            }
        }

        _section = "exclusive long min";
        using (var source = stream.Allocate1D<long>(n))
        using (var target = stream.Allocate1D<long>(n))
        {
            source.View.CopyFromCPU(stream, longs);
            stream.ExclusiveScan(
                source.View,
                target.View,
                long.MaxValue,
                (a, b) => Math.Min(a, b));
            stream.Synchronize();
            var actual = target.GetAsArray1D();
            long expected = long.MaxValue;
            for (int i = 0; i < n; ++i)
            {
                Check(actual[i] == expected);
                expected = Math.Min(expected, longs[i]);
            }
        }

        _section = "inclusive float sum";
        using (var source = stream.Allocate1D<float>(n))
        using (var target = stream.Allocate1D<float>(n))
        {
            source.View.CopyFromCPU(stream, floats);
            stream.InclusiveScan(source.View, target.View, 0f, (a, b) => a + b);
            stream.Synchronize();
            var actual = target.GetAsArray1D();
            double expected = 0.0;
            for (int i = 0; i < n; ++i)
            {
                expected += floats[i];
                Check(Math.Abs(actual[i] - expected) <= 1e-5 * Math.Max(1.0, expected));
            }
        }

        _section = "in place inclusive int sum";
        using (var buffer = stream.Allocate1D<int>(n))
        {
            buffer.View.CopyFromCPU(stream, ints);
            stream.InclusiveScan(buffer.View, buffer.View, 0, (a, b) => a + b);
            stream.Synchronize();
            CheckInts(buffer.GetAsArray1D(), Inclusive(ints, n));
        }

        _section = "strided exclusive int sum";
        using (var source = stream.Allocate1D<int>(2L * n))
        using (var target = stream.Allocate1D<int>(3L * n))
        {
            var strided = new int[2 * n];
            for (int i = 0; i < n; ++i)
            {
                strided[2 * i] = ints[i];
                strided[2 * i + 1] = 1000;
            }
            source.View.CopyFromCPU(stream, strided);
            target.View.MemSetToZero(stream);
            stream.ExclusiveScan(
                source.View.SubView(0, n).AsGeneral(new Stride1D.General(2)),
                target.View.SubView(0, n).AsGeneral(new Stride1D.General(3)),
                0,
                (a, b) => a + b);
            stream.Synchronize();
            var actual = target.GetAsArray1D();
            var expected = Exclusive(ints, n);
            for (int i = 0; i < 3 * n; ++i)
                Check(actual[i] == (i % 3 == 0 ? expected[i / 3] : 0));
        }

        _section = "shorter target";
        using (var target = stream.Allocate1D<int>(n))
        {
            int m = Math.Max(1, n / 2);
            var sentinel = new int[n];
            Array.Fill(sentinel, -77);
            target.View.CopyFromCPU(stream, sentinel);
            stream.InclusiveScan(
                intSource.View,
                target.View.SubView(0, m),
                0,
                (a, b) => a + b);
            stream.Synchronize();
            var actual = target.GetAsArray1D();
            var expected = Inclusive(ints, n);
            for (int i = 0; i < n; ++i)
                Check(actual[i] == (i < m ? expected[i] : -77));
        }

        _section = "planned exclusive int sum";
        using (var planned = accelerator.CreateStream())
        {
            using (var builder = planned.ConfigureTemporaryBuffers())
                builder.AddScanBuffer<int>(n);
            planned.ExclusiveScan(intSource.View, intTarget.View, 0, (a, b) => a + b);
            planned.Synchronize();
            CheckInts(intTarget.GetAsArray1D(), Exclusive(ints, n));
        }

        if (_firstMismatch is not null)
            Console.Error.WriteLine($"n {n}: first mismatch in {_firstMismatch}");
        return _mismatches;
    }

    static void CheckInts(int[] actual, int[] expected)
    {
        for (int i = 0; i < expected.Length; ++i)
            Check(actual[i] == expected[i]);
    }

    static int[] Inclusive(int[] values, int n)
    {
        var result = new int[n];
        int sum = 0;
        for (int i = 0; i < n; ++i)
        {
            sum += values[i];
            result[i] = sum;
        }
        return result;
    }

    static int[] Exclusive(int[] values, int n)
    {
        var result = new int[n];
        int sum = 0;
        for (int i = 0; i < n; ++i)
        {
            result[i] = sum;
            sum += values[i];
        }
        return result;
    }
}

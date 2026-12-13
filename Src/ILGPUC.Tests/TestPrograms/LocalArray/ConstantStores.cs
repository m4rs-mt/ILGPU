// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ConstantStores.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: LocalArray ConstantStores
// Kernel stores 132 constants into a local array of 1100 ints in a loop of two
// iterations and sums the array weighted by the index and the iteration. The
// program loads and runs the kernel on two accelerators and writes the
// messages of the trace, such as those of the Metal runtime about compiling
// the kernel again without optimizations, to stderr.
// Expected output: 28718 28719 28720 28721, twice
using System;
using System.Diagnostics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    public static void ConstantStoresKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> output)
    {
        int[] a = new int[1100];
        int acc = 0;
        for (int r = 0; r < 2; ++r)
        {
            a[4] = 52; a[5] = 65; a[6] = 78; a[7] = 2; a[8] = 15; a[9] = 28; a[10] = 41;
            a[11] = 54; a[17] = 43; a[18] = 56; a[19] = 69; a[20] = 82; a[21] = 6;
            a[22] = 19; a[23] = 32; a[24] = 45; a[25] = 58; a[26] = 71; a[27] = 84;
            a[31] = 47; a[32] = 60; a[33] = 73; a[34] = 86; a[35] = 10; a[36] = 23;
            a[37] = 36; a[38] = 49; a[39] = 62; a[40] = 75; a[41] = 88; a[42] = 12;
            a[43] = 25; a[44] = 38; a[45] = 51; a[46] = 64; a[47] = 77; a[48] = 1;
            a[49] = 14; a[50] = 27; a[51] = 40; a[52] = 53; a[53] = 66; a[54] = 79;
            a[55] = 3; a[56] = 16; a[57] = 29; a[58] = 42; a[59] = 55; a[60] = 68;
            a[61] = 81; a[62] = 5; a[63] = 18; a[64] = 31; a[65] = 44; a[142] = 66;
            a[143] = 79; a[144] = 3; a[145] = 16; a[146] = 29; a[147] = 42; a[148] = 55;
            a[150] = 81; a[151] = 5; a[152] = 18; a[154] = 44; a[155] = 57; a[156] = 70;
            a[157] = 83; a[158] = 7; a[159] = 20; a[160] = 33; a[161] = 46; a[162] = 59;
            a[163] = 72; a[164] = 85; a[165] = 9; a[166] = 22; a[167] = 35; a[168] = 48;
            a[169] = 61; a[170] = 74; a[171] = 87; a[172] = 11; a[173] = 24; a[174] = 37;
            a[175] = 50; a[176] = 63; a[177] = 76; a[178] = 0; a[179] = 13; a[180] = 26;
            a[181] = 39; a[190] = 67; a[191] = 80; a[192] = 4; a[193] = 17; a[194] = 30;
            a[195] = 43; a[198] = 82; a[199] = 6; a[202] = 45; a[203] = 58; a[206] = 8;
            a[207] = 21; a[208] = 34; a[209] = 47; a[210] = 60; a[211] = 73; a[212] = 86;
            a[213] = 10; a[214] = 23; a[215] = 36; a[216] = 49; a[217] = 62; a[218] = 75;
            a[219] = 88; a[220] = 12; a[221] = 25; a[224] = 64; a[225] = 77; a[456] = 54;
            a[457] = 67; a[460] = 17; a[461] = 30; a[464] = 69; a[465] = 82; a[468] = 32;
            a[469] = 45; a[472] = 84; a[473] = 8; a[474] = 21; a[475] = 34;
            for (int j = 0; j < a.Length; ++j)
                acc += a[j] * (j % 5 + r);
        }
        output[index] = acc + index;
    }
}

sealed class StdErrTraceListener : TraceListener
{
    public override void Write(string? message) => Console.Error.Write(message);

    public override void WriteLine(string? message) =>
        Console.Error.WriteLine("trace: " + message);
}

static class Program
{
    static void Main()
    {
        Trace.Listeners.Add(new StdErrTraceListener());
        using var context = Context.Create(b => b.Default());
        for (int i = 0; i < 2; ++i)
        {
            // The second accelerator loads the kernel again
            using var accelerator = context.GetPreferredDevice(preferCPU: true)
                .CreateAccelerator(context);
            var stream = accelerator.DefaultStream;

            using var output = stream.Allocate1D<int>(4);
            stream.Launch(
                (Index1D)4,
                index => Kernels.ConstantStoresKernel(index, output.View));
            stream.Synchronize();

            foreach (var v in output.GetAsArray1D())
                Console.WriteLine(v);
        }
    }
}

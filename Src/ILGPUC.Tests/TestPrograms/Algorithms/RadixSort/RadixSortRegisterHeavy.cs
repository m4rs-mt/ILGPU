// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RadixSortRegisterHeavy.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: RadixSortRegisterHeavy (Cuda, advisory)
// A radix sort operation whose ExtractRadixBits keeps 128 values live in registers,
// which limits a Cuda function to fewer threads per group than the device allows. A
// user kernel with the same code launched with a preferred group size of 1024 runs
// with a smaller group, which shows the limit; the radix sort launches with groups
// that fit its own kernels and gives the results of the host.
// Expected output: user group below device True, sort mismatches 0

using System;
using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;

static class Kernels
{
    public static uint Heavy(int value)
    {
        uint v = (uint)value;
        uint a0 = v + 0u, a1 = v + 1u, a2 = v + 2u, a3 = v + 3u;
        uint a4 = v + 4u, a5 = v + 5u, a6 = v + 6u, a7 = v + 7u;
        uint a8 = v + 8u, a9 = v + 9u, a10 = v + 10u, a11 = v + 11u;
        uint a12 = v + 12u, a13 = v + 13u, a14 = v + 14u, a15 = v + 15u;
        uint a16 = v + 16u, a17 = v + 17u, a18 = v + 18u, a19 = v + 19u;
        uint a20 = v + 20u, a21 = v + 21u, a22 = v + 22u, a23 = v + 23u;
        uint a24 = v + 24u, a25 = v + 25u, a26 = v + 26u, a27 = v + 27u;
        uint a28 = v + 28u, a29 = v + 29u, a30 = v + 30u, a31 = v + 31u;
        uint a32 = v + 32u, a33 = v + 33u, a34 = v + 34u, a35 = v + 35u;
        uint a36 = v + 36u, a37 = v + 37u, a38 = v + 38u, a39 = v + 39u;
        uint a40 = v + 40u, a41 = v + 41u, a42 = v + 42u, a43 = v + 43u;
        uint a44 = v + 44u, a45 = v + 45u, a46 = v + 46u, a47 = v + 47u;
        uint a48 = v + 48u, a49 = v + 49u, a50 = v + 50u, a51 = v + 51u;
        uint a52 = v + 52u, a53 = v + 53u, a54 = v + 54u, a55 = v + 55u;
        uint a56 = v + 56u, a57 = v + 57u, a58 = v + 58u, a59 = v + 59u;
        uint a60 = v + 60u, a61 = v + 61u, a62 = v + 62u, a63 = v + 63u;
        uint a64 = v + 64u, a65 = v + 65u, a66 = v + 66u, a67 = v + 67u;
        uint a68 = v + 68u, a69 = v + 69u, a70 = v + 70u, a71 = v + 71u;
        uint a72 = v + 72u, a73 = v + 73u, a74 = v + 74u, a75 = v + 75u;
        uint a76 = v + 76u, a77 = v + 77u, a78 = v + 78u, a79 = v + 79u;
        uint a80 = v + 80u, a81 = v + 81u, a82 = v + 82u, a83 = v + 83u;
        uint a84 = v + 84u, a85 = v + 85u, a86 = v + 86u, a87 = v + 87u;
        uint a88 = v + 88u, a89 = v + 89u, a90 = v + 90u, a91 = v + 91u;
        uint a92 = v + 92u, a93 = v + 93u, a94 = v + 94u, a95 = v + 95u;
        uint a96 = v + 96u, a97 = v + 97u, a98 = v + 98u, a99 = v + 99u;
        uint a100 = v + 100u, a101 = v + 101u, a102 = v + 102u, a103 = v + 103u;
        uint a104 = v + 104u, a105 = v + 105u, a106 = v + 106u, a107 = v + 107u;
        uint a108 = v + 108u, a109 = v + 109u, a110 = v + 110u, a111 = v + 111u;
        uint a112 = v + 112u, a113 = v + 113u, a114 = v + 114u, a115 = v + 115u;
        uint a116 = v + 116u, a117 = v + 117u, a118 = v + 118u, a119 = v + 119u;
        uint a120 = v + 120u, a121 = v + 121u, a122 = v + 122u, a123 = v + 123u;
        uint a124 = v + 124u, a125 = v + 125u, a126 = v + 126u, a127 = v + 127u;
        for (uint m = v | 1u; m < (v | 1u) + 16u; ++m)
        {
            a0 = a0 * m + a127; a1 = a1 * m + a0; a2 = a2 * m + a1; a3 = a3 * m + a2;
            a4 = a4 * m + a3; a5 = a5 * m + a4; a6 = a6 * m + a5; a7 = a7 * m + a6;
            a8 = a8 * m + a7; a9 = a9 * m + a8; a10 = a10 * m + a9; a11 = a11 * m + a10;
            a12 = a12 * m + a11; a13 = a13 * m + a12;
            a14 = a14 * m + a13; a15 = a15 * m + a14;
            a16 = a16 * m + a15; a17 = a17 * m + a16;
            a18 = a18 * m + a17; a19 = a19 * m + a18;
            a20 = a20 * m + a19; a21 = a21 * m + a20;
            a22 = a22 * m + a21; a23 = a23 * m + a22;
            a24 = a24 * m + a23; a25 = a25 * m + a24;
            a26 = a26 * m + a25; a27 = a27 * m + a26;
            a28 = a28 * m + a27; a29 = a29 * m + a28;
            a30 = a30 * m + a29; a31 = a31 * m + a30;
            a32 = a32 * m + a31; a33 = a33 * m + a32;
            a34 = a34 * m + a33; a35 = a35 * m + a34;
            a36 = a36 * m + a35; a37 = a37 * m + a36;
            a38 = a38 * m + a37; a39 = a39 * m + a38;
            a40 = a40 * m + a39; a41 = a41 * m + a40;
            a42 = a42 * m + a41; a43 = a43 * m + a42;
            a44 = a44 * m + a43; a45 = a45 * m + a44;
            a46 = a46 * m + a45; a47 = a47 * m + a46;
            a48 = a48 * m + a47; a49 = a49 * m + a48;
            a50 = a50 * m + a49; a51 = a51 * m + a50;
            a52 = a52 * m + a51; a53 = a53 * m + a52;
            a54 = a54 * m + a53; a55 = a55 * m + a54;
            a56 = a56 * m + a55; a57 = a57 * m + a56;
            a58 = a58 * m + a57; a59 = a59 * m + a58;
            a60 = a60 * m + a59; a61 = a61 * m + a60;
            a62 = a62 * m + a61; a63 = a63 * m + a62;
            a64 = a64 * m + a63; a65 = a65 * m + a64;
            a66 = a66 * m + a65; a67 = a67 * m + a66;
            a68 = a68 * m + a67; a69 = a69 * m + a68;
            a70 = a70 * m + a69; a71 = a71 * m + a70;
            a72 = a72 * m + a71; a73 = a73 * m + a72;
            a74 = a74 * m + a73; a75 = a75 * m + a74;
            a76 = a76 * m + a75; a77 = a77 * m + a76;
            a78 = a78 * m + a77; a79 = a79 * m + a78;
            a80 = a80 * m + a79; a81 = a81 * m + a80;
            a82 = a82 * m + a81; a83 = a83 * m + a82;
            a84 = a84 * m + a83; a85 = a85 * m + a84;
            a86 = a86 * m + a85; a87 = a87 * m + a86;
            a88 = a88 * m + a87; a89 = a89 * m + a88;
            a90 = a90 * m + a89; a91 = a91 * m + a90;
            a92 = a92 * m + a91; a93 = a93 * m + a92;
            a94 = a94 * m + a93; a95 = a95 * m + a94;
            a96 = a96 * m + a95; a97 = a97 * m + a96;
            a98 = a98 * m + a97; a99 = a99 * m + a98;
            a100 = a100 * m + a99; a101 = a101 * m + a100;
            a102 = a102 * m + a101; a103 = a103 * m + a102;
            a104 = a104 * m + a103; a105 = a105 * m + a104;
            a106 = a106 * m + a105; a107 = a107 * m + a106;
            a108 = a108 * m + a107; a109 = a109 * m + a108;
            a110 = a110 * m + a109; a111 = a111 * m + a110;
            a112 = a112 * m + a111; a113 = a113 * m + a112;
            a114 = a114 * m + a113; a115 = a115 * m + a114;
            a116 = a116 * m + a115; a117 = a117 * m + a116;
            a118 = a118 * m + a117; a119 = a119 * m + a118;
            a120 = a120 * m + a119; a121 = a121 * m + a120;
            a122 = a122 * m + a121; a123 = a123 * m + a122;
            a124 = a124 * m + a123; a125 = a125 * m + a124;
            a126 = a126 * m + a125; a127 = a127 * m + a126;
        }
        return a0 ^ a1 ^ a2 ^ a3 ^ a4 ^ a5 ^ a6 ^ a7 ^
            a8 ^ a9 ^ a10 ^ a11 ^ a12 ^ a13 ^ a14 ^ a15 ^
            a16 ^ a17 ^ a18 ^ a19 ^ a20 ^ a21 ^ a22 ^ a23 ^
            a24 ^ a25 ^ a26 ^ a27 ^ a28 ^ a29 ^ a30 ^ a31 ^
            a32 ^ a33 ^ a34 ^ a35 ^ a36 ^ a37 ^ a38 ^ a39 ^
            a40 ^ a41 ^ a42 ^ a43 ^ a44 ^ a45 ^ a46 ^ a47 ^
            a48 ^ a49 ^ a50 ^ a51 ^ a52 ^ a53 ^ a54 ^ a55 ^
            a56 ^ a57 ^ a58 ^ a59 ^ a60 ^ a61 ^ a62 ^ a63 ^
            a64 ^ a65 ^ a66 ^ a67 ^ a68 ^ a69 ^ a70 ^ a71 ^
            a72 ^ a73 ^ a74 ^ a75 ^ a76 ^ a77 ^ a78 ^ a79 ^
            a80 ^ a81 ^ a82 ^ a83 ^ a84 ^ a85 ^ a86 ^ a87 ^
            a88 ^ a89 ^ a90 ^ a91 ^ a92 ^ a93 ^ a94 ^ a95 ^
            a96 ^ a97 ^ a98 ^ a99 ^ a100 ^ a101 ^ a102 ^ a103 ^
            a104 ^ a105 ^ a106 ^ a107 ^ a108 ^ a109 ^ a110 ^ a111 ^
            a112 ^ a113 ^ a114 ^ a115 ^ a116 ^ a117 ^ a118 ^ a119 ^
            a120 ^ a121 ^ a122 ^ a123 ^ a124 ^ a125 ^ a126 ^ a127;
    }

    public static void HeavyGroupedKernel(ArrayView1D<uint, Stride1D.Dense> output)
    {
        if (Grid.GlobalThreadIndex == 0)
            output[0] = (uint)Group.Dimension;
        output[1 + Group.Index] = Heavy(Group.Index);
    }
}

/// <summary>
/// Sorts uint keys ascending; the result of the heavy computation only decides a
/// case that never occurs, so it cannot be removed and does not change the bits.
/// </summary>
readonly struct HeavyAscendingUInt32 : IRadixSortOperation<uint>
{
    public static int NumBits => 32;
    public static uint DefaultValue => 0u;
    public static int ExtractRadixBits(uint value, int shift, int bitMask)
    {
        uint heavy = Kernels.Heavy((int)value);
        int bits = (int)(value >> shift) & bitMask;
        return heavy == value + 0x9E3779B9u && value == 0xFFFFFFFFu ? 0 : bits;
    }
}

static class Program
{
    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        using var groups = stream.Allocate1D<uint>(1 + 1024);
        stream.Launch(
            KernelConfig.ForGroups(1).WithGroupSizeRequest(new GroupSizeRequest(1024)),
            _ => Kernels.HeavyGroupedKernel(groups.View));
        stream.Synchronize();
        uint group = groups.GetAsArray1D()[0];
        Console.WriteLine(
            $"user group below device {group < accelerator.MaxNumThreadsPerGroup}");

        const int n = 100_003;
        var random = new System.Random(n);
        var keys = new uint[n];
        for (int i = 0; i < n; ++i)
            keys[i] = (uint)random.Next() & 0x7FFFFFFFu;
        using var buffer = stream.Allocate1D<uint>(n);
        buffer.View.CopyFromCPU(stream, keys);
        stream.RadixSort<uint, HeavyAscendingUInt32>(buffer.View);
        stream.Synchronize();
        var actual = buffer.GetAsArray1D();
        Array.Sort(keys);
        int mismatches = 0;
        for (int i = 0; i < n; ++i)
        {
            if (keys[i] != actual[i])
                ++mismatches;
        }
        Console.WriteLine($"sort mismatches {mismatches}");
    }
}

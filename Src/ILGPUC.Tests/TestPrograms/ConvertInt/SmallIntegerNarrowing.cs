// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallIntegerNarrowing.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: SmallIntegerNarrowing
// Integers of all sizes and signs are narrowed to byte, ushort, char, sbyte and
// short (conv.u1, conv.u2, conv.i1, conv.i2 and their checked forms), and the
// narrowed values are compared, widened, used in arithmetic, divisions and
// shifts, merged by conditionals and used as indices. Narrowing to an unsigned
// type extends the value with zeros, and narrowing to a signed type extends it
// with its sign, also when an unsigned operation follows. Every operation runs on
// all pairs of edge values, on per-lane and on uniform values, and its result is
// compared with the host's.
// Expected output:
//   mismatches 0

using System;
using ILGPU;
using ILGPU.Runtime;

static class Ops
{
    public const int Count = 56;

    public const int Stride = 59;

    public static readonly string[] Names =
    [
        "U1Gt",
        "U1Lt",
        "U1Eq",
        "U1ToInt",
        "U1ToLong",
        "U1ToFloat",
        "U1Add",
        "U1Sub",
        "U1Mul",
        "U1Div",
        "U1DivVar",
        "U1Rem",
        "U1Shr",
        "U1ShrVar",
        "U1Not",
        "U1Neg",
        "U1Max",
        "U1Merge",
        "U1MergeDiv",
        "U1OvfGt",
        "U1OvfAdd",
        "U1OvfUnGt",
        "U2Gt",
        "U2Lt",
        "U2Eq",
        "U2ToInt",
        "U2ToLong",
        "U2ToFloat",
        "U2Add",
        "U2Sub",
        "U2Mul",
        "U2Div",
        "U2DivVar",
        "U2Rem",
        "U2Shr",
        "U2ShrVar",
        "U2Not",
        "U2Neg",
        "U2Max",
        "U2Merge",
        "U2MergeDiv",
        "U2OvfGt",
        "U2OvfAdd",
        "U2OvfUnGt",
        "CharGt",
        "CharToInt",
        "CharDiv",
        "I1Gt",
        "I1GtUn",
        "I1OvfGt",
        "I2Gt",
        "I2Div",
        "I2ToFloat",
        "I2ShrUn",
        "I2DivUn",
        "I2GtUn",
        "U1Index",
        "U2Index",
        "CharIndex",
    ];

    public static long Eval(int j, sbyte a, sbyte b) => j switch
    {
        0 => unchecked((byte)a) > 100 ? 1 : 0,
        1 => (byte)a < (byte)b ? 1 : 0,
        2 => (byte)a == 200 ? 1 : 0,
        3 => (int)(byte)a,
        4 => (long)(byte)a,
        5 => (long)(float)(byte)a,
        6 => (byte)a + (byte)b,
        7 => (byte)a - (byte)b,
        8 => (byte)a * 1000,
        9 => (byte)a / 3,
        10 => (byte)b == 0 ? 0 : (byte)a / (byte)b,
        11 => (byte)a % 7,
        12 => (byte)a >> 1,
        13 => (byte)a >> (int)(b & 7),
        14 => ~(byte)a,
        15 => -(byte)a,
        16 => Math.Max((byte)a, (byte)b),
        17 => ((b & 1) == 0 ? (byte)a : (byte)b) > 100 ? 1 : 0,
        18 => (byte)b == 0 ? 0 : (byte)((byte)a / (byte)b),
        19 => checked((byte)(a & 0xFF)) > 100 ? 1 : 0,
        20 => checked((byte)(a & 0xFF)) + 1,
        21 => checked((byte)(unchecked((uint)a) & 0xFFu)) > 100 ? 1 : 0,
        22 => unchecked((ushort)a) > 30000 ? 1 : 0,
        23 => (ushort)a < (ushort)b ? 1 : 0,
        24 => (ushort)a == 65336 ? 1 : 0,
        25 => (int)(ushort)a,
        26 => (long)(ushort)a,
        27 => (long)(float)(ushort)a,
        28 => (ushort)a + (ushort)b,
        29 => (ushort)a - (ushort)b,
        30 => (ushort)a * 1000,
        31 => (ushort)a / 3,
        32 => (ushort)b == 0 ? 0 : (ushort)a / (ushort)b,
        33 => (ushort)a % 7,
        34 => (ushort)a >> 1,
        35 => (ushort)a >> (int)(b & 15),
        36 => ~(ushort)a,
        37 => -(ushort)a,
        38 => Math.Max((ushort)a, (ushort)b),
        39 => ((b & 1) == 0 ? (ushort)a : (ushort)b) > 30000 ? 1 : 0,
        40 => (ushort)b == 0 ? 0 : (ushort)((ushort)a / (ushort)b),
        41 => checked((ushort)(a & 0xFFFF)) > 30000 ? 1 : 0,
        42 => checked((ushort)(a & 0xFFFF)) + 1,
        43 => checked((ushort)(unchecked((uint)a) & 0xFFFFu)) > 30000 ? 1 : 0,
        44 => (char)a > '\u7530' ? 1 : 0,
        45 => (int)(char)a,
        46 => (char)a / 3,
        47 => (sbyte)a > -100 ? 1 : 0,
        48 => (uint)(sbyte)a > 100u ? 1 : 0,
        49 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        50 => (short)a > -100 ? 1 : 0,
        51 => (short)a / 3,
        52 => (long)(float)(short)a,
        53 => (short)a >>> 1,
        54 => (uint)(short)a / 3u,
        55 => (uint)(short)a > 100u ? 1 : 0,
        _ => 0,
    };

    public static long Eval(int j, short a, short b) => j switch
    {
        0 => unchecked((byte)a) > 100 ? 1 : 0,
        1 => (byte)a < (byte)b ? 1 : 0,
        2 => (byte)a == 200 ? 1 : 0,
        3 => (int)(byte)a,
        4 => (long)(byte)a,
        5 => (long)(float)(byte)a,
        6 => (byte)a + (byte)b,
        7 => (byte)a - (byte)b,
        8 => (byte)a * 1000,
        9 => (byte)a / 3,
        10 => (byte)b == 0 ? 0 : (byte)a / (byte)b,
        11 => (byte)a % 7,
        12 => (byte)a >> 1,
        13 => (byte)a >> (int)(b & 7),
        14 => ~(byte)a,
        15 => -(byte)a,
        16 => Math.Max((byte)a, (byte)b),
        17 => ((b & 1) == 0 ? (byte)a : (byte)b) > 100 ? 1 : 0,
        18 => (byte)b == 0 ? 0 : (byte)((byte)a / (byte)b),
        19 => checked((byte)(a & 0xFF)) > 100 ? 1 : 0,
        20 => checked((byte)(a & 0xFF)) + 1,
        21 => checked((byte)(unchecked((uint)a) & 0xFFu)) > 100 ? 1 : 0,
        22 => unchecked((ushort)a) > 30000 ? 1 : 0,
        23 => (ushort)a < (ushort)b ? 1 : 0,
        24 => (ushort)a == 65336 ? 1 : 0,
        25 => (int)(ushort)a,
        26 => (long)(ushort)a,
        27 => (long)(float)(ushort)a,
        28 => (ushort)a + (ushort)b,
        29 => (ushort)a - (ushort)b,
        30 => (ushort)a * 1000,
        31 => (ushort)a / 3,
        32 => (ushort)b == 0 ? 0 : (ushort)a / (ushort)b,
        33 => (ushort)a % 7,
        34 => (ushort)a >> 1,
        35 => (ushort)a >> (int)(b & 15),
        36 => ~(ushort)a,
        37 => -(ushort)a,
        38 => Math.Max((ushort)a, (ushort)b),
        39 => ((b & 1) == 0 ? (ushort)a : (ushort)b) > 30000 ? 1 : 0,
        40 => (ushort)b == 0 ? 0 : (ushort)((ushort)a / (ushort)b),
        41 => checked((ushort)(a & 0xFFFF)) > 30000 ? 1 : 0,
        42 => checked((ushort)(a & 0xFFFF)) + 1,
        43 => checked((ushort)(unchecked((uint)a) & 0xFFFFu)) > 30000 ? 1 : 0,
        44 => (char)a > '\u7530' ? 1 : 0,
        45 => (int)(char)a,
        46 => (char)a / 3,
        47 => (sbyte)a > -100 ? 1 : 0,
        48 => (uint)(sbyte)a > 100u ? 1 : 0,
        49 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        50 => (short)a > -100 ? 1 : 0,
        51 => (short)a / 3,
        52 => (long)(float)(short)a,
        53 => (short)a >>> 1,
        54 => (uint)(short)a / 3u,
        55 => (uint)(short)a > 100u ? 1 : 0,
        _ => 0,
    };

    public static long Eval(int j, int a, int b) => j switch
    {
        0 => unchecked((byte)a) > 100 ? 1 : 0,
        1 => (byte)a < (byte)b ? 1 : 0,
        2 => (byte)a == 200 ? 1 : 0,
        3 => (int)(byte)a,
        4 => (long)(byte)a,
        5 => (long)(float)(byte)a,
        6 => (byte)a + (byte)b,
        7 => (byte)a - (byte)b,
        8 => (byte)a * 1000,
        9 => (byte)a / 3,
        10 => (byte)b == 0 ? 0 : (byte)a / (byte)b,
        11 => (byte)a % 7,
        12 => (byte)a >> 1,
        13 => (byte)a >> (int)(b & 7),
        14 => ~(byte)a,
        15 => -(byte)a,
        16 => Math.Max((byte)a, (byte)b),
        17 => ((b & 1) == 0 ? (byte)a : (byte)b) > 100 ? 1 : 0,
        18 => (byte)b == 0 ? 0 : (byte)((byte)a / (byte)b),
        19 => checked((byte)(a & 0xFF)) > 100 ? 1 : 0,
        20 => checked((byte)(a & 0xFF)) + 1,
        21 => checked((byte)(unchecked((uint)a) & 0xFFu)) > 100 ? 1 : 0,
        22 => unchecked((ushort)a) > 30000 ? 1 : 0,
        23 => (ushort)a < (ushort)b ? 1 : 0,
        24 => (ushort)a == 65336 ? 1 : 0,
        25 => (int)(ushort)a,
        26 => (long)(ushort)a,
        27 => (long)(float)(ushort)a,
        28 => (ushort)a + (ushort)b,
        29 => (ushort)a - (ushort)b,
        30 => (ushort)a * 1000,
        31 => (ushort)a / 3,
        32 => (ushort)b == 0 ? 0 : (ushort)a / (ushort)b,
        33 => (ushort)a % 7,
        34 => (ushort)a >> 1,
        35 => (ushort)a >> (int)(b & 15),
        36 => ~(ushort)a,
        37 => -(ushort)a,
        38 => Math.Max((ushort)a, (ushort)b),
        39 => ((b & 1) == 0 ? (ushort)a : (ushort)b) > 30000 ? 1 : 0,
        40 => (ushort)b == 0 ? 0 : (ushort)((ushort)a / (ushort)b),
        41 => checked((ushort)(a & 0xFFFF)) > 30000 ? 1 : 0,
        42 => checked((ushort)(a & 0xFFFF)) + 1,
        43 => checked((ushort)(unchecked((uint)a) & 0xFFFFu)) > 30000 ? 1 : 0,
        44 => (char)a > '\u7530' ? 1 : 0,
        45 => (int)(char)a,
        46 => (char)a / 3,
        47 => (sbyte)a > -100 ? 1 : 0,
        48 => (uint)(sbyte)a > 100u ? 1 : 0,
        49 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        50 => (short)a > -100 ? 1 : 0,
        51 => (short)a / 3,
        52 => (long)(float)(short)a,
        53 => (short)a >>> 1,
        54 => (uint)(short)a / 3u,
        55 => (uint)(short)a > 100u ? 1 : 0,
        _ => 0,
    };

    public static long Eval(int j, long a, long b) => j switch
    {
        0 => unchecked((byte)a) > 100 ? 1 : 0,
        1 => (byte)a < (byte)b ? 1 : 0,
        2 => (byte)a == 200 ? 1 : 0,
        3 => (int)(byte)a,
        4 => (long)(byte)a,
        5 => (long)(float)(byte)a,
        6 => (byte)a + (byte)b,
        7 => (byte)a - (byte)b,
        8 => (byte)a * 1000,
        9 => (byte)a / 3,
        10 => (byte)b == 0 ? 0 : (byte)a / (byte)b,
        11 => (byte)a % 7,
        12 => (byte)a >> 1,
        13 => (byte)a >> (int)(b & 7),
        14 => ~(byte)a,
        15 => -(byte)a,
        16 => Math.Max((byte)a, (byte)b),
        17 => ((b & 1) == 0 ? (byte)a : (byte)b) > 100 ? 1 : 0,
        18 => (byte)b == 0 ? 0 : (byte)((byte)a / (byte)b),
        19 => checked((byte)(a & 0xFF)) > 100 ? 1 : 0,
        20 => checked((byte)(a & 0xFF)) + 1,
        21 => checked((byte)(unchecked((uint)a) & 0xFFu)) > 100 ? 1 : 0,
        22 => unchecked((ushort)a) > 30000 ? 1 : 0,
        23 => (ushort)a < (ushort)b ? 1 : 0,
        24 => (ushort)a == 65336 ? 1 : 0,
        25 => (int)(ushort)a,
        26 => (long)(ushort)a,
        27 => (long)(float)(ushort)a,
        28 => (ushort)a + (ushort)b,
        29 => (ushort)a - (ushort)b,
        30 => (ushort)a * 1000,
        31 => (ushort)a / 3,
        32 => (ushort)b == 0 ? 0 : (ushort)a / (ushort)b,
        33 => (ushort)a % 7,
        34 => (ushort)a >> 1,
        35 => (ushort)a >> (int)(b & 15),
        36 => ~(ushort)a,
        37 => -(ushort)a,
        38 => Math.Max((ushort)a, (ushort)b),
        39 => ((b & 1) == 0 ? (ushort)a : (ushort)b) > 30000 ? 1 : 0,
        40 => (ushort)b == 0 ? 0 : (ushort)((ushort)a / (ushort)b),
        41 => checked((ushort)(a & 0xFFFF)) > 30000 ? 1 : 0,
        42 => checked((ushort)(a & 0xFFFF)) + 1,
        43 => checked((ushort)(unchecked((uint)a) & 0xFFFFu)) > 30000 ? 1 : 0,
        44 => (char)a > '\u7530' ? 1 : 0,
        45 => (int)(char)a,
        46 => (char)a / 3,
        47 => (sbyte)a > -100 ? 1 : 0,
        48 => (uint)(sbyte)a > 100u ? 1 : 0,
        49 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        50 => (short)a > -100 ? 1 : 0,
        51 => (short)a / 3,
        52 => (long)(float)(short)a,
        53 => (short)a >>> 1,
        54 => (uint)(short)a / 3u,
        55 => (uint)(short)a > 100u ? 1 : 0,
        _ => 0,
    };

    public static long Eval(int j, byte a, byte b) => j switch
    {
        0 => unchecked((byte)a) > 100 ? 1 : 0,
        1 => (byte)a < (byte)b ? 1 : 0,
        2 => (byte)a == 200 ? 1 : 0,
        3 => (int)(byte)a,
        4 => (long)(byte)a,
        5 => (long)(float)(byte)a,
        6 => (byte)a + (byte)b,
        7 => (byte)a - (byte)b,
        8 => (byte)a * 1000,
        9 => (byte)a / 3,
        10 => (byte)b == 0 ? 0 : (byte)a / (byte)b,
        11 => (byte)a % 7,
        12 => (byte)a >> 1,
        13 => (byte)a >> (int)(b & 7),
        14 => ~(byte)a,
        15 => -(byte)a,
        16 => Math.Max((byte)a, (byte)b),
        17 => ((b & 1) == 0 ? (byte)a : (byte)b) > 100 ? 1 : 0,
        18 => (byte)b == 0 ? 0 : (byte)((byte)a / (byte)b),
        19 => checked((byte)(a & 0xFF)) > 100 ? 1 : 0,
        20 => checked((byte)(a & 0xFF)) + 1,
        21 => checked((byte)(unchecked((uint)a) & 0xFFu)) > 100 ? 1 : 0,
        22 => unchecked((ushort)a) > 30000 ? 1 : 0,
        23 => (ushort)a < (ushort)b ? 1 : 0,
        24 => (ushort)a == 65336 ? 1 : 0,
        25 => (int)(ushort)a,
        26 => (long)(ushort)a,
        27 => (long)(float)(ushort)a,
        28 => (ushort)a + (ushort)b,
        29 => (ushort)a - (ushort)b,
        30 => (ushort)a * 1000,
        31 => (ushort)a / 3,
        32 => (ushort)b == 0 ? 0 : (ushort)a / (ushort)b,
        33 => (ushort)a % 7,
        34 => (ushort)a >> 1,
        35 => (ushort)a >> (int)(b & 15),
        36 => ~(ushort)a,
        37 => -(ushort)a,
        38 => Math.Max((ushort)a, (ushort)b),
        39 => ((b & 1) == 0 ? (ushort)a : (ushort)b) > 30000 ? 1 : 0,
        40 => (ushort)b == 0 ? 0 : (ushort)((ushort)a / (ushort)b),
        41 => checked((ushort)(a & 0xFFFF)) > 30000 ? 1 : 0,
        42 => checked((ushort)(a & 0xFFFF)) + 1,
        43 => checked((ushort)(unchecked((uint)a) & 0xFFFFu)) > 30000 ? 1 : 0,
        44 => (char)a > '\u7530' ? 1 : 0,
        45 => (int)(char)a,
        46 => (char)a / 3,
        47 => (sbyte)a > -100 ? 1 : 0,
        48 => (uint)(sbyte)a > 100u ? 1 : 0,
        49 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        50 => (short)a > -100 ? 1 : 0,
        51 => (short)a / 3,
        52 => (long)(float)(short)a,
        53 => (short)a >>> 1,
        54 => (uint)(short)a / 3u,
        55 => (uint)(short)a > 100u ? 1 : 0,
        _ => 0,
    };

    public static long Eval(int j, ushort a, ushort b) => j switch
    {
        0 => unchecked((byte)a) > 100 ? 1 : 0,
        1 => (byte)a < (byte)b ? 1 : 0,
        2 => (byte)a == 200 ? 1 : 0,
        3 => (int)(byte)a,
        4 => (long)(byte)a,
        5 => (long)(float)(byte)a,
        6 => (byte)a + (byte)b,
        7 => (byte)a - (byte)b,
        8 => (byte)a * 1000,
        9 => (byte)a / 3,
        10 => (byte)b == 0 ? 0 : (byte)a / (byte)b,
        11 => (byte)a % 7,
        12 => (byte)a >> 1,
        13 => (byte)a >> (int)(b & 7),
        14 => ~(byte)a,
        15 => -(byte)a,
        16 => Math.Max((byte)a, (byte)b),
        17 => ((b & 1) == 0 ? (byte)a : (byte)b) > 100 ? 1 : 0,
        18 => (byte)b == 0 ? 0 : (byte)((byte)a / (byte)b),
        19 => checked((byte)(a & 0xFF)) > 100 ? 1 : 0,
        20 => checked((byte)(a & 0xFF)) + 1,
        21 => checked((byte)(unchecked((uint)a) & 0xFFu)) > 100 ? 1 : 0,
        22 => unchecked((ushort)a) > 30000 ? 1 : 0,
        23 => (ushort)a < (ushort)b ? 1 : 0,
        24 => (ushort)a == 65336 ? 1 : 0,
        25 => (int)(ushort)a,
        26 => (long)(ushort)a,
        27 => (long)(float)(ushort)a,
        28 => (ushort)a + (ushort)b,
        29 => (ushort)a - (ushort)b,
        30 => (ushort)a * 1000,
        31 => (ushort)a / 3,
        32 => (ushort)b == 0 ? 0 : (ushort)a / (ushort)b,
        33 => (ushort)a % 7,
        34 => (ushort)a >> 1,
        35 => (ushort)a >> (int)(b & 15),
        36 => ~(ushort)a,
        37 => -(ushort)a,
        38 => Math.Max((ushort)a, (ushort)b),
        39 => ((b & 1) == 0 ? (ushort)a : (ushort)b) > 30000 ? 1 : 0,
        40 => (ushort)b == 0 ? 0 : (ushort)((ushort)a / (ushort)b),
        41 => checked((ushort)(a & 0xFFFF)) > 30000 ? 1 : 0,
        42 => checked((ushort)(a & 0xFFFF)) + 1,
        43 => checked((ushort)(unchecked((uint)a) & 0xFFFFu)) > 30000 ? 1 : 0,
        44 => (char)a > '\u7530' ? 1 : 0,
        45 => (int)(char)a,
        46 => (char)a / 3,
        47 => (sbyte)a > -100 ? 1 : 0,
        48 => (uint)(sbyte)a > 100u ? 1 : 0,
        49 => checked((sbyte)((a & 0xFF) - 128)) > 0 ? 1 : 0,
        50 => (short)a > -100 ? 1 : 0,
        51 => (short)a / 3,
        52 => (long)(float)(short)a,
        53 => (short)a >>> 1,
        54 => (uint)(short)a / 3u,
        55 => (uint)(short)a > 100u ? 1 : 0,
        _ => 0,
    };
}

static class Kernels
{
    public static void LaneSByteKernel(
        Index1D index,
        ArrayView1D<sbyte, Stride1D.Dense> left,
        ArrayView1D<sbyte, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        sbyte a = left[index];
        sbyte b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void UniformSByteKernel(
        Index1D index,
        sbyte a,
        sbyte b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void LaneShortKernel(
        Index1D index,
        ArrayView1D<short, Stride1D.Dense> left,
        ArrayView1D<short, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        short a = left[index];
        short b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void UniformShortKernel(
        Index1D index,
        short a,
        short b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void LaneIntKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> left,
        ArrayView1D<int, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        int a = left[index];
        int b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void UniformIntKernel(
        Index1D index,
        int a,
        int b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void LaneLongKernel(
        Index1D index,
        ArrayView1D<long, Stride1D.Dense> left,
        ArrayView1D<long, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        long a = left[index];
        long b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void UniformLongKernel(
        Index1D index,
        long a,
        long b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void LaneByteKernel(
        Index1D index,
        ArrayView1D<byte, Stride1D.Dense> left,
        ArrayView1D<byte, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        byte a = left[index];
        byte b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void UniformByteKernel(
        Index1D index,
        byte a,
        byte b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void LaneUShortKernel(
        Index1D index,
        ArrayView1D<ushort, Stride1D.Dense> left,
        ArrayView1D<ushort, Stride1D.Dense> right,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        ushort a = left[index];
        ushort b = right[index];
        int o = index * Ops.Stride;
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }

    public static void UniformUShortKernel(
        Index1D index,
        ushort a,
        ushort b,
        int o,
        ArrayView1D<int, Stride1D.Dense> table,
        ArrayView1D<long, Stride1D.Dense> results)
    {
        // All lanes compute the same uniform values and store them
        for (int j = 0; j < Ops.Count; ++j)
            results[o + j] = Ops.Eval(j, a, b);
        results[o + Ops.Count + 0] = table[(byte)a];
        results[o + Ops.Count + 1] = table[(ushort)a];
        results[o + Ops.Count + 2] = table[(char)a];
    }
}

static class Program
{
    static int total;

    static long Table(int i) => i * 7L + 3;

    static (T[] Left, T[] Right) Pairs<T>(T[] values)
    {
        int n = values.Length * values.Length;
        var left = new T[n];
        var right = new T[n];
        for (int i = 0; i < n; ++i)
        {
            left[i] = values[i / values.Length];
            right[i] = values[i % values.Length];
        }
        return (left, right);
    }

    static void Verify<T>(
        string label,
        T[] left,
        T[] right,
        long[] act,
        Func<T, T, int, long> eval)
    {
        int n = left.Length;
        var wrong = new int[Ops.Stride];
        for (int i = 0; i < n; ++i)
        {
            for (int j = 0; j < Ops.Stride; ++j)
            {
                long exp = eval(left[i], right[i], j);
                long value = act[i * Ops.Stride + j];
                if (value == exp)
                    continue;
                if (wrong[j]++ < 2)
                {
                    Console.WriteLine(
                        $"FAIL {label} {Ops.Names[j]} a={left[i]} b={right[i]} " +
                        $"exp={exp} act={value}");
                }
            }
        }
        for (int j = 0; j < Ops.Stride; ++j)
        {
            if (wrong[j] == 0)
                continue;
            Console.WriteLine($"SUMMARY {label} {Ops.Names[j]} {wrong[j]}/{n}");
            total += wrong[j];
        }
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        var tableValues = new int[65536];
        for (int i = 0; i < tableValues.Length; ++i)
            tableValues[i] = (int)Table(i);
        using var table = stream.Allocate1D(tableValues);
        {
            var (l, r) = Pairs<sbyte>(
                [sbyte.MinValue, -127, -56, -1, 0, 1, 100, sbyte.MaxValue]);
            Func<sbyte, sbyte, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((byte)a),
                    1 => Table((ushort)a),
                    2 => Table((char)a),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneSByteKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane sbyte", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                sbyte a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformSByteKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform sbyte", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<short>(
                [short.MinValue, -32767, -200, -56, -1, 0, 30000, short.MaxValue]);
            Func<short, short, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((byte)a),
                    1 => Table((ushort)a),
                    2 => Table((char)a),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneShortKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane short", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                short a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformShortKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform short", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<int>(
                [int.MinValue, -70000, -35536, -200, -1, 0, 70000, int.MaxValue]);
            Func<int, int, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((byte)a),
                    1 => Table((ushort)a),
                    2 => Table((char)a),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneIntKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane int", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                int a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformIntKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform int", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<long>(
                [long.MinValue, -(1L << 40) - 200, -35536, -56, -1, 0,
                (1L << 33) + 200, long.MaxValue]);
            Func<long, long, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((byte)a),
                    1 => Table((ushort)a),
                    2 => Table((char)a),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneLongKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane long", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                long a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformLongKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform long", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<byte>(
                [0, 1, 7, 100, 127, 128, 200, byte.MaxValue]);
            Func<byte, byte, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((byte)a),
                    1 => Table((ushort)a),
                    2 => Table((char)a),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneByteKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane byte", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                byte a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformByteKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform byte", l, r, res.GetAsArray1D(), eval);
        }
        {
            var (l, r) = Pairs<ushort>(
                [0, 1, 200, 30000, 32767, 32768, 40000, ushort.MaxValue]);
            Func<ushort, ushort, int, long> eval = (a, b, j) => j < Ops.Count
                ? Ops.Eval(j, a, b)
                : (j - Ops.Count) switch
                {
                    0 => Table((byte)a),
                    1 => Table((ushort)a),
                    2 => Table((char)a),
                    _ => 0,
                };
            using var lb = stream.Allocate1D(l);
            using var rb = stream.Allocate1D(r);
            using var res = stream.Allocate1D<long>(l.Length * Ops.Stride);
            stream.Launch(
                (Index1D)l.Length,
                i => Kernels.LaneUShortKernel(i, lb.View, rb.View, table.View, res.View));
            stream.Synchronize();
            Verify("lane ushort", l, r, res.GetAsArray1D(), eval);
            res.MemSetToZero(stream);
            for (int k = 0; k < l.Length; ++k)
            {
                ushort a = l[k], b = r[k];
                int o = k * Ops.Stride;
                stream.Launch(
                    (Index1D)8,
                    i => Kernels.UniformUShortKernel(i, a, b, o, table.View, res.View));
            }
            stream.Synchronize();
            Verify("uniform ushort", l, r, res.GetAsArray1D(), eval);
        }
        Console.WriteLine($"mismatches {total}");
    }
}

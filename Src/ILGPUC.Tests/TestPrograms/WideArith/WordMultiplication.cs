// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WordMultiplication.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

// Test program: WideArith WordMultiplication
// Exercises 256-bit multiplication via the schoolbook algorithm (4x4 word lattice,
// truncated to 256 bits).
// Self-verifies against an independent BigInteger oracle; exits non-zero on mismatch.

using System;
using System.Numerics;
using ILGPU;
using ILGPU.Runtime;

static class Kernels
{
    // 256-bit multiplication: schoolbook algorithm producing a 512-bit result,
    // truncated to the low 256 bits.
    //
    // The product A*B expands as sum_k (sum_{i+j=k} a_i * b_j) * 2^(64k). Each
    // partial product a_i * b_j
    // is a 128-bit value (high word H, low word L); column k collects the low
    // words into the units place and
    // the high words into the 2^64 place, plus the carry rippling in from column k-1.
    //
    // Column sums reach 4*(2^64-1)^2 < 2^130, so the accumulator genuinely needs
    // 130 bits: three 64-bit
    // registers (accU, accV, accW) representing S = accU*2^128 + accV*2^64 + accW.
    // After emitting P_k = accW,
    // the leftover carry r = floor(S/2^64) = accU*2^64 + accV re-enters the next
    // column at the units place,
    // which slides the registers down one slot: (accU, accV, accW) <- (0, accU, accV).
    //
    // Each 128-bit partial product x*y is itself assembled from 64-bit operations
    // via a 32-bit split:
    //   xH = x >> 32, xL = x & 0xFFFFFFFF  (similarly for y)
    //   x*y = xH*yH*2^64 + M*2^32 + xL*yL,  where M = xH*yL + xL*yH (< 2^65)
    // Splitting M into 32-bit halves, M = m1*2^32 + m0, turns that middle term
    // into m1*2^64 + m0*2^32, so
    //   L = ((m0 << 32) + xL*yL) mod 2^64,  lc = floor(((m0 << 32) + xL*yL) / 2^64)
    //   H = xH*yH + m1 + lc
    // Both halves of M are load-bearing: m0 is the low 32 bits of M (not M
    // itself), and m1 = M >> 32 is a
    // 33-bit value (not the single bit that a carry-detector on M reports).
    public static void Mul256Kernel(
        Index1D index,
        ArrayView1D<ulong, Stride1D.Dense> a,
        ArrayView1D<ulong, Stride1D.Dense> b,
        ArrayView1D<ulong, Stride1D.Dense> prod)
    {
        int i = (int)index;
        int idx = i * 4;

        // Load limbs (little-endian: word 0 = least significant)
        ulong a0 = a[idx + 0];
        ulong a1 = a[idx + 1];
        ulong a2 = a[idx + 2];
        ulong a3 = a[idx + 3];

        ulong b0 = b[idx + 0];
        ulong b1 = b[idx + 1];
        ulong b2 = b[idx + 2];
        ulong b3 = b[idx + 3];

        const ulong MASK32 = 0xFFFFFFFFUL;

        // Precompute 32-bit halves for all limbs
        ulong a0H = a0 >> 32, a0L = a0 & MASK32;
        ulong a1H = a1 >> 32, a1L = a1 & MASK32;
        ulong a2H = a2 >> 32, a2L = a2 & MASK32;
        ulong a3H = a3 >> 32, a3L = a3 & MASK32;

        ulong b0H = b0 >> 32, b0L = b0 & MASK32;
        ulong b1H = b1 >> 32, b1L = b1 & MASK32;
        ulong b2H = b2 >> 32, b2L = b2 & MASK32;
        ulong b3H = b3 >> 32, b3L = b3 & MASK32;

        // Three-register accumulator, weighted (2^128, 2^64, 2^0). Column 0
        // has no carry-in.
        ulong accU = 0, accV = 0, accW = 0;

        // ===== Column 0: single term (a0 * b0), no carry-in =====
        // Term 1: a0 * b0
        ulong pHH = a0H * b0H;
        ulong pHL = a0H * b0L;
        ulong pLH = a0L * b0H;
        ulong pLL = a0L * b0L;

        ulong pSl = (pHL & MASK32) + (pLH & MASK32);
        ulong pSc = pSl >> 32;
        ulong pM0 = pSl & MASK32;
        ulong pM1 = (pHL >> 32) + (pLH >> 32) + pSc;

        ulong pSh = pM0 << 32;
        ulong pL = pSh + pLL;
        ulong plc = (pL < pSh) ? 1UL : 0UL;
        ulong pH = pHH + pM1 + plc;

        // Fold (pH:pL) into the accumulator: the units place absorbs the low
        // word, the medium place the high word.
        ulong pw = accW + pL;
        ulong pwc = (pw < accW) ? 1UL : 0UL;
        ulong pv = accV + pH;
        ulong pvc = (pv < accV) ? 1UL : 0UL;
        ulong pf = pv + pwc;
        ulong pfc = (pf < pv) ? 1UL : 0UL;
        accW = pw;
        accV = pf;
        accU = accU + (pvc | pfc);

        // Column 0 result
        ulong P0 = accW;

        // Slide the accumulator down one slot: the leftover carry re-enters at
        // the units place.
        ulong rotU = accU;
        ulong rotV = accV;
        accU = 0;
        accV = rotU;
        accW = rotV;

        // ===== Column 1: terms (a0*b1) + (a1*b0), carry-in from column 0 =====
        // Term 1: a0 * b1
        ulong qHH = a0H * b1H;
        ulong qHL = a0H * b1L;
        ulong qLH = a0L * b1H;
        ulong qLL = a0L * b1L;

        ulong qSl = (qHL & MASK32) + (qLH & MASK32);
        ulong qSc = qSl >> 32;
        ulong qM0 = qSl & MASK32;
        ulong qM1 = (qHL >> 32) + (qLH >> 32) + qSc;

        ulong qSh = qM0 << 32;
        ulong qL = qSh + qLL;
        ulong qlc = (qL < qSh) ? 1UL : 0UL;
        ulong qH = qHH + qM1 + qlc;

        // Term 2: a1 * b0
        ulong rHH = a1H * b0H;
        ulong rHL = a1H * b0L;
        ulong rLH = a1L * b0H;
        ulong rLL = a1L * b0L;

        ulong rSl = (rHL & MASK32) + (rLH & MASK32);
        ulong rSc = rSl >> 32;
        ulong rM0 = rSl & MASK32;
        ulong rM1 = (rHL >> 32) + (rLH >> 32) + rSc;

        ulong rSh = rM0 << 32;
        ulong rL = rSh + rLL;
        ulong rlc = (rL < rSh) ? 1UL : 0UL;
        ulong rH = rHH + rM1 + rlc;

        // Fold term 1 (qH:qL) into the accumulator
        ulong qw = accW + qL;
        ulong qwc = (qw < accW) ? 1UL : 0UL;
        ulong qv = accV + qH;
        ulong qvc = (qv < accV) ? 1UL : 0UL;
        ulong qf = qv + qwc;
        ulong qfc = (qf < qv) ? 1UL : 0UL;
        accW = qw;
        accV = qf;
        accU = accU + (qvc | qfc);

        // Fold term 2 (rH:rL) into the accumulator
        ulong rw = accW + rL;
        ulong rwc = (rw < accW) ? 1UL : 0UL;
        ulong rv = accV + rH;
        ulong rvc = (rv < accV) ? 1UL : 0UL;
        ulong rf = rv + rwc;
        ulong rfc = (rf < rv) ? 1UL : 0UL;
        accW = rw;
        accV = rf;
        accU = accU + (rvc | rfc);

        // Column 1 result
        ulong P1 = accW;

        // Slide the accumulator down one slot
        rotU = accU;
        rotV = accV;
        accU = 0;
        accV = rotU;
        accW = rotV;

        // ===== Column 2: terms (a0*b2) + (a1*b1) + (a2*b0), carry-in from column 1 =====
        // Term 1: a0 * b2
        ulong sHH = a0H * b2H;
        ulong sHL = a0H * b2L;
        ulong sLH = a0L * b2H;
        ulong sLL = a0L * b2L;

        ulong sSl = (sHL & MASK32) + (sLH & MASK32);
        ulong sSc = sSl >> 32;
        ulong sM0 = sSl & MASK32;
        ulong sM1 = (sHL >> 32) + (sLH >> 32) + sSc;

        ulong sSh = sM0 << 32;
        ulong sL = sSh + sLL;
        ulong slc = (sL < sSh) ? 1UL : 0UL;
        ulong sH = sHH + sM1 + slc;

        // Term 2: a1 * b1
        ulong tHH = a1H * b1H;
        ulong tHL = a1H * b1L;
        ulong tLH = a1L * b1H;
        ulong tLL = a1L * b1L;

        ulong tSl = (tHL & MASK32) + (tLH & MASK32);
        ulong tSc = tSl >> 32;
        ulong tM0 = tSl & MASK32;
        ulong tM1 = (tHL >> 32) + (tLH >> 32) + tSc;

        ulong tSh = tM0 << 32;
        ulong tL = tSh + tLL;
        ulong tlc = (tL < tSh) ? 1UL : 0UL;
        ulong tH = tHH + tM1 + tlc;

        // Term 3: a2 * b0
        ulong uHH = a2H * b0H;
        ulong uHL = a2H * b0L;
        ulong uLH = a2L * b0H;
        ulong uLL = a2L * b0L;

        ulong uSl = (uHL & MASK32) + (uLH & MASK32);
        ulong uSc = uSl >> 32;
        ulong uM0 = uSl & MASK32;
        ulong uM1 = (uHL >> 32) + (uLH >> 32) + uSc;

        ulong uSh = uM0 << 32;
        ulong uL = uSh + uLL;
        ulong ulc = (uL < uSh) ? 1UL : 0UL;
        ulong uH = uHH + uM1 + ulc;

        // Fold term 1 (sH:sL) into the accumulator
        ulong sw = accW + sL;
        ulong swc = (sw < accW) ? 1UL : 0UL;
        ulong sv = accV + sH;
        ulong svc = (sv < accV) ? 1UL : 0UL;
        ulong sf = sv + swc;
        ulong sfc = (sf < sv) ? 1UL : 0UL;
        accW = sw;
        accV = sf;
        accU = accU + (svc | sfc);

        // Fold term 2 (tH:tL) into the accumulator
        ulong tw = accW + tL;
        ulong twc = (tw < accW) ? 1UL : 0UL;
        ulong tv = accV + tH;
        ulong tvc = (tv < accV) ? 1UL : 0UL;
        ulong tf = tv + twc;
        ulong tfc = (tf < tv) ? 1UL : 0UL;
        accW = tw;
        accV = tf;
        accU = accU + (tvc | tfc);

        // Fold term 3 (uH:uL) into the accumulator
        ulong uw = accW + uL;
        ulong uwc = (uw < accW) ? 1UL : 0UL;
        ulong uv = accV + uH;
        ulong uvc = (uv < accV) ? 1UL : 0UL;
        ulong uf = uv + uwc;
        ulong ufc = (uf < uv) ? 1UL : 0UL;
        accW = uw;
        accV = uf;
        accU = accU + (uvc | ufc);

        // Column 2 result
        ulong P2 = accW;

        // Slide the accumulator down one slot
        rotU = accU;
        rotV = accV;
        accU = 0;
        accV = rotU;
        accW = rotV;

        // ===== Column 3: terms (a0*b3) + (a1*b2) + (a2*b1) + (a3*b0),
        // carry-in from column 2 =====
        // Term 1: a0 * b3
        ulong vHH = a0H * b3H;
        ulong vHL = a0H * b3L;
        ulong vLH = a0L * b3H;
        ulong vLL = a0L * b3L;

        ulong vSl = (vHL & MASK32) + (vLH & MASK32);
        ulong vSc = vSl >> 32;
        ulong vM0 = vSl & MASK32;
        ulong vM1 = (vHL >> 32) + (vLH >> 32) + vSc;

        ulong vSh = vM0 << 32;
        ulong vL = vSh + vLL;
        ulong vlc = (vL < vSh) ? 1UL : 0UL;
        ulong vH = vHH + vM1 + vlc;

        // Term 2: a1 * b2
        ulong wHH = a1H * b2H;
        ulong wHL = a1H * b2L;
        ulong wLH = a1L * b2H;
        ulong wLL = a1L * b2L;

        ulong wSl = (wHL & MASK32) + (wLH & MASK32);
        ulong wSc = wSl >> 32;
        ulong wM0 = wSl & MASK32;
        ulong wM1 = (wHL >> 32) + (wLH >> 32) + wSc;

        ulong wSh = wM0 << 32;
        ulong wL = wSh + wLL;
        ulong wlc = (wL < wSh) ? 1UL : 0UL;
        ulong wH = wHH + wM1 + wlc;

        // Term 3: a2 * b1
        ulong xHH = a2H * b1H;
        ulong xHL = a2H * b1L;
        ulong xLH = a2L * b1H;
        ulong xLL = a2L * b1L;

        ulong xSl = (xHL & MASK32) + (xLH & MASK32);
        ulong xSc = xSl >> 32;
        ulong xM0 = xSl & MASK32;
        ulong xM1 = (xHL >> 32) + (xLH >> 32) + xSc;

        ulong xSh = xM0 << 32;
        ulong xL = xSh + xLL;
        ulong xlc = (xL < xSh) ? 1UL : 0UL;
        ulong xH = xHH + xM1 + xlc;

        // Term 4: a3 * b0
        ulong yHH = a3H * b0H;
        ulong yHL = a3H * b0L;
        ulong yLH = a3L * b0H;
        ulong yLL = a3L * b0L;

        ulong ySl = (yHL & MASK32) + (yLH & MASK32);
        ulong ySc = ySl >> 32;
        ulong yM0 = ySl & MASK32;
        ulong yM1 = (yHL >> 32) + (yLH >> 32) + ySc;

        ulong ySh = yM0 << 32;
        ulong yL = ySh + yLL;
        ulong ylc = (yL < ySh) ? 1UL : 0UL;
        ulong yH = yHH + yM1 + ylc;

        // Fold term 1 (vH:vL) into the accumulator
        ulong vw = accW + vL;
        ulong vwc = (vw < accW) ? 1UL : 0UL;
        ulong vv = accV + vH;
        ulong vvc = (vv < accV) ? 1UL : 0UL;
        ulong vf = vv + vwc;
        ulong vfc = (vf < vv) ? 1UL : 0UL;
        accW = vw;
        accV = vf;
        accU = accU + (vvc | vfc);

        // Fold term 2 (wH:wL) into the accumulator
        ulong ww = accW + wL;
        ulong wwc = (ww < accW) ? 1UL : 0UL;
        ulong wv = accV + wH;
        ulong wvc = (wv < accV) ? 1UL : 0UL;
        ulong wf = wv + wwc;
        ulong wfc = (wf < wv) ? 1UL : 0UL;
        accW = ww;
        accV = wf;
        accU = accU + (wvc | wfc);

        // Fold term 3 (xH:xL) into the accumulator
        ulong xw = accW + xL;
        ulong xwc = (xw < accW) ? 1UL : 0UL;
        ulong xv = accV + xH;
        ulong xvc = (xv < accV) ? 1UL : 0UL;
        ulong xf = xv + xwc;
        ulong xfc = (xf < xv) ? 1UL : 0UL;
        accW = xw;
        accV = xf;
        accU = accU + (xvc | xfc);

        // Fold term 4 (yH:yL) into the accumulator
        ulong yw = accW + yL;
        ulong ywc = (yw < accW) ? 1UL : 0UL;
        ulong yv = accV + yH;
        ulong yvc = (yv < accV) ? 1UL : 0UL;
        ulong yf = yv + ywc;
        ulong yfc = (yf < yv) ? 1UL : 0UL;
        accW = yw;
        accV = yf;
        accU = accU + (yvc | yfc);

        // Column 3 result (final word of the truncated 256-bit product)
        ulong P3 = accW;

        // Store the 256-bit product (truncated from 512 bits)
        prod[idx + 0] = P0;
        prod[idx + 1] = P1;
        prod[idx + 2] = P2;
        prod[idx + 3] = P3;
    }
}

static class Program
{
    // Reconstruct a 256-bit value from 4 little-endian words (word 0 = least significant)
    static BigInteger WordsToBigInt(ulong w0, ulong w1, ulong w2, ulong w3)
    {
        BigInteger result = 0;
        result = (result << 64) | w3;
        result = (result << 64) | w2;
        result = (result << 64) | w1;
        result = (result << 64) | w0;
        return result;
    }

    // Split a BigInteger back into 4 little-endian words (assumes non-negative value)
    static void BigIntToWords(BigInteger value, out ulong w0, out ulong w1, out ulong w2,
                             out ulong w3)
    {
        w0 = (ulong)(value & 0xFFFFFFFFFFFFFFFF);
        value >>= 64;
        w1 = (ulong)(value & 0xFFFFFFFFFFFFFFFF);
        value >>= 64;
        w2 = (ulong)(value & 0xFFFFFFFFFFFFFFFF);
        value >>= 64;
        w3 = (ulong)value;
    }

    static void Main()
    {
        using var context = Context.Create(b => b.Default());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var stream = accelerator.DefaultStream;

        // Test data: 8 lanes x 4 words, chosen to exercise multiplication edge cases.
        // Lane 0: 0 * 0               (identity)
        // Lane 1: MAX * MAX          (largest possible product)
        // Lane 2: 1 * MAX          (boundary case)
        // Lane 3: MAX * 1          (commutative counterpart)
        // Lane 4: 2^32 * 2^32     (power-of-two alignment)
        // Lane 5: 2^33 * 2^32     (off-by-one power)
        // Lane 6: (MAX-1) * 2     (near-boundary)
        // Lane 7: mixed magnitudes (DEADBEEF * 1234...)
        ulong[,] aWords = new ulong[8, 4];
        ulong[,] bWords = new ulong[8, 4];

        // Lane 0: both zero
        aWords[0, 0] = 0x0000000000000000; aWords[0, 1] = 0x0000000000000000;
        aWords[0, 2] = 0x0000000000000000; aWords[0, 3] = 0x0000000000000000;
        bWords[0, 0] = 0x0000000000000000; bWords[0, 1] = 0x0000000000000000;
        bWords[0, 2] = 0x0000000000000000; bWords[0, 3] = 0x0000000000000000;

        // Lane 1: MAX * MAX
        aWords[1, 0] = ulong.MaxValue; aWords[1, 1] = ulong.MaxValue;
        aWords[1, 2] = ulong.MaxValue; aWords[1, 3] = ulong.MaxValue;
        bWords[1, 0] = ulong.MaxValue; bWords[1, 1] = ulong.MaxValue;
        bWords[1, 2] = ulong.MaxValue; bWords[1, 3] = ulong.MaxValue;

        // Lane 2: 1 * MAX
        aWords[2, 0] = 0x0000000000000001; aWords[2, 1] = 0x0000000000000000;
        aWords[2, 2] = 0x0000000000000000; aWords[2, 3] = 0x0000000000000000;
        bWords[2, 0] = ulong.MaxValue; bWords[2, 1] = ulong.MaxValue;
        bWords[2, 2] = ulong.MaxValue; bWords[2, 3] = ulong.MaxValue;

        // Lane 3: MAX * 1
        aWords[3, 0] = ulong.MaxValue; aWords[3, 1] = ulong.MaxValue;
        aWords[3, 2] = ulong.MaxValue; aWords[3, 3] = ulong.MaxValue;
        bWords[3, 0] = 0x0000000000000001; bWords[3, 1] = 0x0000000000000000;
        bWords[3, 2] = 0x0000000000000000; bWords[3, 3] = 0x0000000000000000;

        // Lane 4: 2^32 * 2^32
        aWords[4, 0] = 0x0000000100000000; aWords[4, 1] = 0x0000000000000000;
        aWords[4, 2] = 0x0000000000000000; aWords[4, 3] = 0x0000000000000000;
        bWords[4, 0] = 0x0000000100000000; bWords[4, 1] = 0x0000000000000000;
        bWords[4, 2] = 0x0000000000000000; bWords[4, 3] = 0x0000000000000000;

        // Lane 5: 2^33 * 2^32
        aWords[5, 0] = 0x0000000200000000; aWords[5, 1] = 0x0000000000000000;
        aWords[5, 2] = 0x0000000000000000; aWords[5, 3] = 0x0000000000000000;
        bWords[5, 0] = 0x0000000100000000; bWords[5, 1] = 0x0000000000000000;
        bWords[5, 2] = 0x0000000000000000; bWords[5, 3] = 0x0000000000000000;

        // Lane 6: (MAX-1) * 2
        aWords[6, 0] = 0xFFFFFFFE; aWords[6, 1] = 0x0000000000000000;
        aWords[6, 2] = 0x0000000000000000; aWords[6, 3] = 0x0000000000000000;
        bWords[6, 0] = 0x0000000000000002; bWords[6, 1] = 0x0000000000000000;
        bWords[6, 2] = 0x0000000000000000; bWords[6, 3] = 0x0000000000000000;

        // Lane 7: mixed magnities
        aWords[7, 0] = 0xDEADBEEFCAFEBABEL; aWords[7, 1] = 0x0000000000000000;
        aWords[7, 2] = 0xFFFFFFFFFFFFFFFF; aWords[7, 3] = 0x0000000000000000;
        bWords[7, 0] = 0x1234567890ABCDEFL; bWords[7, 1] = 0xFFFFFFFFFFFFFFFF;
        bWords[7, 2] = 0x0000000000000000; bWords[7, 3] = 0x0000000000000000;

        // Flatten to 1D arrays for ILGPU (lane-major: lane i occupies words [4i, 4i+4))
        ulong[] aFlat = new ulong[32];
        ulong[] bFlat = new ulong[32];
        for (int lane = 0; lane < 8; lane++)
        {
            aFlat[lane * 4 + 0] = aWords[lane, 0];
            aFlat[lane * 4 + 1] = aWords[lane, 1];
            aFlat[lane * 4 + 2] = aWords[lane, 2];
            aFlat[lane * 4 + 3] = aWords[lane, 3];
            bFlat[lane * 4 + 0] = bWords[lane, 0];
            bFlat[lane * 4 + 1] = bWords[lane, 1];
            bFlat[lane * 4 + 2] = bWords[lane, 2];
            bFlat[lane * 4 + 3] = bWords[lane, 3];
        }

        // Upload to device
        using var aBuf = stream.Allocate1D(aFlat);
        using var bBuf = stream.Allocate1D(bFlat);
        using var prodBuf = stream.Allocate1D<ulong>(32);

        // Launch kernel: 8 lanes, each processing one 256-bit value (4 words)
        stream.Launch((Index1D)8, index =>
            Kernels.Mul256Kernel(index, aBuf.View, bBuf.View, prodBuf.View));
        stream.Synchronize();

        // Download results
        var prodData = prodBuf.GetAsArray1D();

        // Degeneracy gate: reject sweeps whose results are entirely zero. An all-zero
        // result would match an all-zero oracle expectation and certify nothing.
        bool anyNonZero = false;
        foreach (var w in prodData) { if (w != 0) { anyNonZero = true; break; } }
        if (!anyNonZero)
        {
            Console.WriteLine(
                "VERIFICATION: DEGENERATE (all result words zero;" +
                " sweep rejected)");
            Environment.Exit(2);
        }

        // Oracle verification: recompute independently with BigInteger and
        // compare word-for-word
        int mismatches = 0;
        for (int lane = 0; lane < 8; lane++)
        {
            BigInteger aVal = WordsToBigInt(
                aWords[lane, 0], aWords[lane, 1], aWords[lane, 2], aWords[lane, 3]);
            BigInteger bVal = WordsToBigInt(
                bWords[lane, 0], bWords[lane, 1], bWords[lane, 2], bWords[lane, 3]);
            BigInteger expectedProd = aVal * bVal;

            // Truncate to 256 bits (mask off bits 256-511)
            expectedProd &= (BigInteger.One << 256) - 1;

            BigIntToWords(expectedProd, out ulong ew0, out ulong ew1, out ulong ew2,
                          out ulong ew3);

            int idx = lane * 4;
            if (prodData[idx + 0] != ew0) mismatches++;
            if (prodData[idx + 1] != ew1) mismatches++;
            if (prodData[idx + 2] != ew2) mismatches++;
            if (prodData[idx + 3] != ew3) mismatches++;
        }

        // Print results
        Console.WriteLine("// MultiplicationResults");
        for (int lane = 0; lane < 8; lane++)
        {
            int idx = lane * 4;
            Console.WriteLine($"LANE{lane}: " +
                              $"{aFlat[idx]:X16}{aFlat[idx + 1]:X16}" +
                              $"{aFlat[idx + 2]:X16}{aFlat[idx + 3]:X16}" +
                              $" * " +
                              $"{bFlat[idx]:X16}{bFlat[idx + 1]:X16}" +
                              $"{bFlat[idx + 2]:X16}{bFlat[idx + 3]:X16}" +
                              $" = " +
                              $"{prodData[idx]:X16}{prodData[idx + 1]:X16}" +
                              $"{prodData[idx + 2]:X16}{prodData[idx + 3]:X16}");
        }

        // Verification summary
        if (mismatches == 0)
        {
            Console.WriteLine("VERIFICATION: PASS");
            Environment.Exit(0);
        }
        else
        {
            Console.WriteLine($"VERIFICATION: FAIL ({mismatches} word mismatches)");
            Environment.Exit(1);
        }
    }
}

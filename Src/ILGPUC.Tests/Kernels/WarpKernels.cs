// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpKernels.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;

namespace ILGPUC.Tests.Kernels;

/// <summary>
/// A structure of an int and a short, shuffled field by field.
/// </summary>
public struct ShufflePair
{
    public int A;
    public short B;
}

/// <summary>
/// Kernel definitions for warp intrinsic tests.
/// </summary>
static class WarpKernels
{
    /// <summary>
    /// Store Warp.Dimension (warp size) into data[index].
    /// </summary>
    public static void WarpSizeKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Warp.Dimension;
    }

    /// <summary>
    /// Store Warp.LaneIndex into data[index].
    /// </summary>
    public static void WarpLaneIdxKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = Warp.LaneIndex;
    }

    /// <summary>
    /// Warp.Barrier() between operations.
    /// </summary>
    public static void WarpBarrierKernel(
        Index1D index, ArrayView1D<int, Stride1D.Dense> data)
    {
        data[index] = index.X;
        Warp.Barrier();
        data[index] = data[index] + 1;
    }

    /// <summary>
    /// Warp shuffles and a broadcast of System.Half values.
    /// </summary>
    public static void WarpShuffleHalfKernel(
        Index1D index,
        ArrayView1D<System.Half, Stride1D.Dense> input,
        ArrayView1D<System.Half, Stride1D.Dense> output)
    {
        System.Half value = input[index];
        output[index * 5] = Warp.Shuffle(value, (Warp.LaneIndex + 1) % Warp.Dimension);
        output[index * 5 + 1] = Warp.ShuffleXor(value, 1);
        output[index * 5 + 2] = Warp.ShuffleDown(value, 1);
        output[index * 5 + 3] = Warp.ShuffleUp(value, 1);
        output[index * 5 + 4] = Warp.Broadcast(value);
    }

    /// <summary>
    /// Warp.ShuffleDown and Warp.ShuffleUp of data[index] by delta.
    /// </summary>
    public static void WarpShuffleDownUpKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> down,
        ArrayView1D<int, Stride1D.Dense> up,
        int delta)
    {
        int value = data[index];
        down[index] = Warp.ShuffleDown(value, delta);
        up[index] = Warp.ShuffleUp(value, delta);
    }

    /// <summary>
    /// Warp.ShuffleDown and Warp.ShuffleUp of the structure data[index] by delta.
    /// </summary>
    public static void WarpShuffleDownUpPairKernel(
        Index1D index,
        ArrayView1D<ShufflePair, Stride1D.Dense> data,
        ArrayView1D<ShufflePair, Stride1D.Dense> down,
        ArrayView1D<ShufflePair, Stride1D.Dense> up,
        int delta)
    {
        var value = data[index];
        down[index] = Warp.ShuffleDown(value, delta);
        up[index] = Warp.ShuffleUp(value, delta);
    }

    /// <summary>
    /// Warp.ShuffleXor of data[index] by mask and Warp.Shuffle of data[index]
    /// from the source lane sourceLane.
    /// </summary>
    public static void WarpShuffleXorLaneKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> xor,
        ArrayView1D<int, Stride1D.Dense> lane,
        int mask,
        int sourceLane)
    {
        int value = data[index];
        xor[index] = Warp.ShuffleXor(value, mask);
        lane[index] = Warp.Shuffle(value, sourceLane);
    }

    /// <summary>
    /// Warp.ShuffleXor and Warp.Shuffle of the structure data[index] by mask and
    /// from the source lane sourceLane.
    /// </summary>
    public static void WarpShuffleXorLanePairKernel(
        Index1D index,
        ArrayView1D<ShufflePair, Stride1D.Dense> data,
        ArrayView1D<ShufflePair, Stride1D.Dense> xor,
        ArrayView1D<ShufflePair, Stride1D.Dense> lane,
        int mask,
        int sourceLane)
    {
        var value = data[index];
        xor[index] = Warp.ShuffleXor(value, mask);
        lane[index] = Warp.Shuffle(value, sourceLane);
    }

    /// <summary>
    /// Warp.ShuffleXor and Warp.Shuffle of data[index] by constant masks and from
    /// constant source lanes inside and outside every warp.
    /// </summary>
    public static void WarpShuffleXorLaneConstantKernel(
        Index1D index,
        ArrayView1D<int, Stride1D.Dense> data,
        ArrayView1D<int, Stride1D.Dense> xorInside,
        ArrayView1D<int, Stride1D.Dense> xorOutside,
        ArrayView1D<int, Stride1D.Dense> laneInside,
        ArrayView1D<int, Stride1D.Dense> laneOutside)
    {
        int value = data[index];
        xorInside[index] = Warp.ShuffleXor(value, 1);
        xorOutside[index] = Warp.ShuffleXor(value, 128);
        laneInside[index] = Warp.Shuffle(value, 2);
        laneOutside[index] = Warp.Shuffle(value, -1);
    }
}

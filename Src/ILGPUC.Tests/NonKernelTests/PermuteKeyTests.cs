// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PermuteKeyTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration.Algorithms;
using ILGPU.Random;
using System;
using System.Numerics;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// The random sort keys of Permute (<see cref="PermutationKernels.GetKey{T}"/>, which
/// runs on the host as well) have 64 random bits for every random provider,
/// including providers whose own state has fewer bits, such as XorShift32.
/// </summary>
public sealed class PermuteKeyTests
{
    /// <summary>
    /// The number of keys of a check: 2^20, so that keys of only 32 random bits
    /// would collide about 128 times and keys of 31 bits about 256 times, while 64
    /// random bits collide with a probability of about 3e-8.
    /// </summary>
    private const int NumKeys = 1 << 20;

    /// <summary>
    /// Returns the keys of the elements 0 to <see cref="NumKeys"/> - 1 of a
    /// permutation with the given seed.
    /// </summary>
    private static ulong[] GetKeys<TRandomProvider>(ulong seed)
        where TRandomProvider : unmanaged, IRandomProvider<TRandomProvider>
    {
        var keys = new ulong[NumKeys];
        for (int i = 0; i < keys.Length; ++i)
            keys[i] = PermutationKernels.GetKey<TRandomProvider>(seed, i);
        return keys;
    }

    /// <summary>
    /// Returns the number of distinct values (sorting, which, unlike a hash set,
    /// stays fast for keys whose halves are related).
    /// </summary>
    private static int CountDistinct<T>(T[] values)
        where T : IEquatable<T>
    {
        Array.Sort(values);
        int count = values.Length > 0 ? 1 : 0;
        for (int i = 1; i < values.Length; ++i)
        {
            if (!values[i].Equals(values[i - 1]))
                ++count;
        }
        return count;
    }

    /// <summary>
    /// Asserts that the keys are distinct, that every bit is set in about half of
    /// them, and that the low and high 32 bits each take as many values as random
    /// 32-bit values would, and differ from each other.
    /// </summary>
    private static void AssertFullWidth(ulong[] keys)
    {
        var setBits = new int[64];
        var low = new uint[keys.Length];
        var high = new uint[keys.Length];
        var halves = new uint[keys.Length];
        for (int i = 0; i < keys.Length; ++i)
        {
            ulong key = keys[i];
            for (ulong bits = key; bits != 0; bits &= bits - 1)
                ++setBits[BitOperations.TrailingZeroCount(bits)];
            low[i] = (uint)key;
            high[i] = (uint)(key >> 32);
            halves[i] = low[i] ^ high[i];
        }

        Assert.Equal(keys.Length, CountDistinct(keys));

        // The standard deviation of a bit count is 512; allow 10 of them
        for (int bit = 0; bit < 64; ++bit)
            Assert.InRange(setBits[bit], NumKeys / 2 - 5120, NumKeys / 2 + 5120);

        // About 128 collisions are expected among random 32-bit values
        Assert.InRange(CountDistinct(low), NumKeys - 512, NumKeys);
        Assert.InRange(CountDistinct(high), NumKeys - 512, NumKeys);
        Assert.InRange(CountDistinct(halves), NumKeys - 512, NumKeys);
    }

    [Theory]
    [InlineData(0UL)]
    [InlineData(1UL)]
    [InlineData(0x0123_4567_89AB_CDEFUL)]
    public void GetKey_XorShift32_HasFullWidth(ulong seed) =>
        AssertFullWidth(GetKeys<XorShift32>(seed));

    [Theory]
    [InlineData(0UL)]
    [InlineData(0x0123_4567_89AB_CDEFUL)]
    public void GetKey_XorShift64Star_HasFullWidth(ulong seed) =>
        AssertFullWidth(GetKeys<XorShift64Star>(seed));

    [Theory]
    [InlineData(0UL)]
    [InlineData(0x0123_4567_89AB_CDEFUL)]
    public void GetKey_XorShift128_HasFullWidth(ulong seed) =>
        AssertFullWidth(GetKeys<XorShift128>(seed));

    [Theory]
    [InlineData(0UL)]
    [InlineData(0x0123_4567_89AB_CDEFUL)]
    public void GetKey_XorShift128Plus_HasFullWidth(ulong seed) =>
        AssertFullWidth(GetKeys<XorShift128Plus>(seed));

    /// <summary>
    /// Two seeds give different keys for the same elements.
    /// </summary>
    [Fact]
    public void GetKey_DependsOnTheSeed()
    {
        int equal = 0;
        for (int i = 0; i < 1000; ++i)
        {
            if (PermutationKernels.GetKey<XorShift32>(1UL, i) ==
                PermutationKernels.GetKey<XorShift32>(2UL, i))
            {
                ++equal;
            }
        }
        Assert.Equal(0, equal);
    }
}

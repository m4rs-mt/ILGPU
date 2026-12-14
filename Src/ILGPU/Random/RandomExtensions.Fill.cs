// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2021-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: RandomExtensions.Fill.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration;
using ILGPU.CodeGeneration.Algorithms;
using ILGPU.Runtime;
using System.Runtime.CompilerServices;

namespace ILGPU.Random;

/// <summary>
/// Represents useful helpers for random generators.
/// </summary>
public static partial class RandomExtensions
{
    /// <summary>
    /// Fills the given array view with uniformly sampled random values. Every element
    /// samples from its own random provider, which the kernel derives from a random
    /// seed of the call and the element index.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <typeparam name="TRandomProvider">The RNG provider type.</typeparam>
    /// <param name="stream">The accelerator stream.</param>
    /// <param name="arrayView">The array view to fill.</param>
    /// <param name="provider">The random range sampler to use.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    [NotInsideKernel, CompiledAtCallSite]
    public static void FillUniform<T, TRandomProvider>(
        this AcceleratorStream stream,
        ArrayView<T> arrayView,
        global::ILGPU.Random.RandomExtensions.RandomRangeProvider<T, TRandomProvider>
            provider)
        where T : unmanaged
        where TRandomProvider : unmanaged, IRandomProvider<TRandomProvider>
    {
        AlgorithmSupport.ThrowNotCompiled("RandomExtensions.FillUniform");
        ulong seed = InitializationKernels.CreateSeed();
        stream.Launch(arrayView.Extent, index =>
        {
            var random = InitializationKernels.CreateThreadProvider<TRandomProvider>(
                seed,
                index);
            arrayView[index] = provider(ref random);
        });
    }
}

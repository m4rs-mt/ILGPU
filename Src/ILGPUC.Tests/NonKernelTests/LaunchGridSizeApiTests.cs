// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchGridSizeApiTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime.Cuda;
using ILGPU.Runtime.ROCm;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Verifies that the 1D launch methods of the CUDA and ROCm driver APIs reject grids
/// of more than <see cref="int.MaxValue"/> groups in every build configuration
/// instead of launching a truncated grid. The grid size is checked before the stream
/// or the kernel is used, so these tests need no device: they pass no stream and no
/// kernel.
/// </summary>
public sealed class LaunchGridSizeApiTests
{
    /// <summary>
    /// Grid sizes beyond <see cref="int.MaxValue"/> groups.
    /// </summary>
    public static TheoryData<long> OversizedGridSizes() =>
        new() { int.MaxValue + 1L, 1L << 32, (1L << 32) + 5 };

    private static KernelConfig CreateConfig(long gridSize) =>
        new(new LongIndex1D(gridSize), 32);

    [Theory]
    [MemberData(nameof(OversizedGridSizes))]
    public void CudaLaunchKernelWithStreamBinding_RejectsOversizedGrid(long gridSize)
    {
        var config = CreateConfig(gridSize);
        AssertGridSizeOutOfRange(gridSize, () =>
            CudaAPI.CurrentAPI.LaunchKernelWithStreamBinding(
                null!,
                null!,
                config,
                IntPtr.Zero,
                IntPtr.Zero));
    }

    [Theory]
    [MemberData(nameof(OversizedGridSizes))]
    public void CudaLaunchKernelWithStruct_RejectsOversizedGrid(long gridSize)
    {
        var config = CreateConfig(gridSize);
        AssertGridSizeOutOfRange(gridSize, () =>
        {
            long args = 0;
            CudaAPI.CurrentAPI.LaunchKernelWithStruct(
                null!,
                null!,
                config,
                ref args,
                sizeof(long));
        });
    }

    [Theory]
    [MemberData(nameof(OversizedGridSizes))]
    public void ROCmLaunchKernelWithStruct_RejectsOversizedGrid(long gridSize)
    {
        var config = CreateConfig(gridSize);
        AssertGridSizeOutOfRange(gridSize, () =>
        {
            long args = 0;
            ROCmAPI.CurrentAPI.LaunchKernelWithStruct(
                null!,
                null!,
                config,
                ref args,
                sizeof(long));
        });
    }

    /// <summary>
    /// A grid of exactly <see cref="int.MaxValue"/> groups passes the check (CUDA
    /// allows grid X dimensions up to <see cref="int.MaxValue"/>); the launch then
    /// fails only because these tests pass no stream.
    /// </summary>
    [Fact]
    public void CudaLaunchKernelWithStreamBinding_AcceptsMaximumGrid()
    {
        var config = CreateConfig(int.MaxValue);
        var exception = Record.Exception(() =>
            CudaAPI.CurrentAPI.LaunchKernelWithStreamBinding(
                null!,
                null!,
                config,
                IntPtr.Zero,
                IntPtr.Zero));
        Assert.IsType<NullReferenceException>(exception);
    }

    /// <summary>
    /// See <see cref="CudaLaunchKernelWithStreamBinding_AcceptsMaximumGrid"/>.
    /// </summary>
    [Fact]
    public void ROCmLaunchKernelWithStruct_AcceptsMaximumGrid()
    {
        var config = CreateConfig(int.MaxValue);
        var exception = Record.Exception(() =>
        {
            long args = 0;
            ROCmAPI.CurrentAPI.LaunchKernelWithStruct(
                null!,
                null!,
                config,
                ref args,
                sizeof(long));
        });
        Assert.IsType<NullReferenceException>(exception);
    }

    private static void AssertGridSizeOutOfRange(long gridSize, Action launch)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(launch);
        Assert.Equal("gridSize", exception.ParamName);
        Assert.Equal(gridSize, exception.ActualValue);
        Assert.Contains(
            gridSize.ToString(System.Globalization.CultureInfo.CurrentCulture),
            exception.Message,
            StringComparison.Ordinal);
    }
}

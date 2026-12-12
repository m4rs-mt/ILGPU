// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: TemporaryAllocationTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Temporary allocations of streams: without configured temporary buffers every
/// allocation owns its memory, which its scope frees after synchronizing the
/// stream; configured buffers serve exactly what they were planned for and throw
/// when they are exhausted.
/// </summary>
public sealed class TemporaryAllocationTests : IDisposable
{
    private readonly Context _context;
    private readonly Accelerator _accelerator;

    public TemporaryAllocationTests()
    {
        _context = Context.Create(builder => builder.CPU());
        _accelerator = _context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(_context);
    }

    public void Dispose()
    {
        _accelerator.Dispose();
        _context.Dispose();
    }

    [Fact]
    public void Unconfigured_ScopeOwnsItsMemory()
    {
        using var stream = _accelerator.CreateStream();
        var scope = stream.AllocateTemporary<int>(100);
        Assert.True(scope.OwnsMemory);
        Assert.Equal(100, scope.View.Length);
        Assert.False(scope.AllocationManager.IsDisposed);

        // Disposing the scope synchronizes the stream and frees the memory
        scope.Dispose();
        Assert.True(scope.AllocationManager.IsDisposed);
    }

    [Fact]
    public void Unconfigured_TryAllocateNeverFails()
    {
        using var stream = _accelerator.CreateStream();
        var scope = stream.TryAllocateTemporary<long>(1L << 10);
        Assert.NotNull(scope);
        Assert.True(scope.Value.OwnsMemory);
        Assert.Equal(1L << 10, scope.Value.View.Length);
        scope.Value.Dispose();

        using var empty = stream.AllocateTemporary<int>(0);
        Assert.True(empty.OwnsMemory);
        Assert.Equal(0, empty.View.Length);
    }

    [Fact]
    public void Configured_ExactPlanServesWithoutOwnedMemory()
    {
        using var stream = _accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
        {
            builder.AddBuffer<int>(100);
            builder.AddBuffer<double>(7);
        }
        using var first = stream.AllocateTemporary<int>(100);
        using var second = stream.AllocateTemporary<double>(7);
        Assert.False(first.OwnsMemory);
        Assert.False(second.OwnsMemory);
        Assert.Equal(100, first.View.Length);
        Assert.Equal(7, second.View.Length);
    }

    [Fact]
    public void Configured_ExhaustedArenaThrows()
    {
        using var stream = _accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
            builder.AddBuffer<int>(10);
        Assert.Null(stream.TryAllocateTemporary<int>(100));
        var exception = Assert.Throws<OutOfMemoryException>(
            () => stream.AllocateTemporary<int>(100));
        Assert.Equal(
            "The configured temporary buffers cannot provide 404 bytes (configured: " +
            "44 bytes). Plan each algorithm with its AllocationBuilder method " +
            "(AddReduceBuffer, AddScanBuffer, AddRadixSortBuffer, " +
            "AddRadixSortPairsBuffer or AddPermutationBuffer), or do not configure " +
            "temporary buffers so that each call allocates its own memory (and " +
            "completes synchronously).",
            exception.Message);
    }
}

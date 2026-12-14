// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReducePlanningTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPU.Runtime.CPU;
using ILGPU.ScanReduce;
using System;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// The planner of Reduce: <see cref="Reduction.AddReduceBuffer{T}"/> plans exactly the
/// temporary buffer that a value-returning reduction takes from configured temporary
/// buffers, for every element type, without loading or launching a kernel.
/// </summary>
public sealed class ReducePlanningTests
{
    /// <summary>
    /// A user struct of an odd size.
    /// </summary>
    private struct Triple(byte a, byte b, byte c)
    {
        /// <summary>The first byte.</summary>
        public byte A = a;

        /// <summary>The second byte.</summary>
        public byte B = b;

        /// <summary>The third byte.</summary>
        public byte C = c;
    }

    /// <summary>
    /// Configures the temporary buffers of a CPU stream with the given plan and
    /// asserts that one temporary of a single element of the given type fits and a
    /// second one at the same time does not.
    /// </summary>
    private static void AssertPlanSuffices<T>(Action<AllocationBuilder> plan)
        where T : unmanaged
    {
        using var context = Context.Create(b => b.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var stream = accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
            plan(builder);

        // The reduction allocates its temporary again for every call
        for (int i = 0; i < 2; ++i)
        {
            using var temporary = stream.AllocateTemporary<T>(1);
            Assert.Equal(1, temporary.View.Length);
            Assert.Null(stream.TryAllocateTemporary<T>(1));
        }
    }

    [Fact]
    public void AddReduceBuffer_SufficesForEveryType()
    {
        AssertPlanSuffices<byte>(b => b.AddReduceBuffer<byte>());
        AssertPlanSuffices<int>(b => b.AddReduceBuffer<int>());
        AssertPlanSuffices<float>(b => b.AddReduceBuffer<float>());
        AssertPlanSuffices<long>(b => b.AddReduceBuffer<long>());
        AssertPlanSuffices<double>(b => b.AddReduceBuffer<double>());
        AssertPlanSuffices<Triple>(b => b.AddReduceBuffer<Triple>());
    }

    [Fact]
    public void AddReduceBuffer_PlansTwoElements()
    {
        using var context = Context.Create(b => b.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        var builder = accelerator.DefaultStream.CreateAllocationBuilder();
        builder.AddReduceBuffer<long>();
        Assert.Equal(2 * sizeof(long), builder.LengthInBytes);
        builder.AddReduceBuffer<byte>();
        Assert.Equal(2 * sizeof(long) + 2, builder.LengthInBytes);
    }

    [Fact]
    public void AddReduceBuffer_IsNotEnoughForALargerType()
    {
        using var context = Context.Create(b => b.CPU());
        using var accelerator = context.GetPreferredDevice(preferCPU: true)
            .CreateAccelerator(context);
        using var stream = accelerator.CreateStream();
        using (var builder = stream.ConfigureTemporaryBuffers())
            builder.AddReduceBuffer<int>();
        Assert.Throws<OutOfMemoryException>(() => stream.AllocateTemporary<double>(1));
    }
}

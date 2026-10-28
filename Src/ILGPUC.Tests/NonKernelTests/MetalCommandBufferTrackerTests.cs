// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalCommandBufferTrackerTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Runtime.Metal;
using System;
using System.Collections.Generic;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the tracking of the committed command buffers of a Metal stream against
/// fake command buffers, since a failing command buffer cannot be provoked
/// deterministically on a device.
/// </summary>
public sealed class MetalCommandBufferTrackerTests
{
    private sealed class FakeCommandBuffers : IMetalCommandBufferApi
    {
        public Dictionary<IntPtr, ulong> Status { get; } = [];
        public Dictionary<IntPtr, long> ErrorCodes { get; } = [];
        public Dictionary<IntPtr, string?> ErrorDescriptions { get; } = [];
        public List<IntPtr> Waited { get; } = [];
        public Dictionary<IntPtr, int> RetainCounts { get; } = [];

        public int StatusQueries { get; private set; }

        public ulong GetStatus(IntPtr commandBuffer)
        {
            ++StatusQueries;
            return Status[commandBuffer];
        }

        public long GetErrorCode(IntPtr commandBuffer) =>
            ErrorCodes.GetValueOrDefault(commandBuffer);

        public string? GetErrorDescription(IntPtr commandBuffer) =>
            ErrorDescriptions.GetValueOrDefault(commandBuffer);

        public void WaitUntilCompleted(IntPtr commandBuffer)
        {
            Waited.Add(commandBuffer);
            // Every waited command buffer is done; keep errors, complete the rest
            if (Status[commandBuffer] != MetalCommandBufferTracker.StatusError)
                Status[commandBuffer] = MetalCommandBufferTracker.StatusCompleted;
        }

        public void Retain(IntPtr commandBuffer) =>
            RetainCounts[commandBuffer] =
                RetainCounts.GetValueOrDefault(commandBuffer) + 1;

        public void Release(IntPtr commandBuffer) =>
            RetainCounts[commandBuffer] = RetainCounts[commandBuffer] - 1;
    }

    private const ulong Committed = 2;

    private static IntPtr Buffer(int id) => new(id);

    [Fact]
    public void FailedCommandBuffer_IsReportedWithCodeAndDescription()
    {
        var api = new FakeCommandBuffers();
        var tracker = new MetalCommandBufferTracker(api);
        var failed = Buffer(1);
        api.Status[failed] = MetalCommandBufferTracker.StatusError;
        api.ErrorCodes[failed] = 2;
        api.ErrorDescriptions[failed] = "Caused GPU Timeout Error";

        tracker.Track(failed);
        var error = tracker.WaitForAll();

        Assert.Equal(
            "Metal command buffer failed (error 2): Caused GPU Timeout Error",
            error);
        Assert.Equal(0, tracker.Count);
        Assert.Equal(0, api.RetainCounts[failed]);
    }

    [Fact]
    public void FailedCommandBuffer_WithoutDescription_IsReported()
    {
        var api = new FakeCommandBuffers();
        var tracker = new MetalCommandBufferTracker(api);
        var failed = Buffer(1);
        api.Status[failed] = MetalCommandBufferTracker.StatusError;

        Assert.Equal(
            "Metal command buffer failed (error 0): unknown error",
            tracker.GetError(failed));
    }

    [Fact]
    public void SucceededCommandBuffers_AreNotReported()
    {
        var api = new FakeCommandBuffers();
        var tracker = new MetalCommandBufferTracker(api);
        for (int i = 1; i <= 3; ++i)
        {
            api.Status[Buffer(i)] = Committed;
            tracker.Track(Buffer(i));
        }

        Assert.Null(tracker.WaitForAll());
        Assert.Equal(0, tracker.Count);
        Assert.All(api.RetainCounts.Values, count => Assert.Equal(0, count));
        Assert.Equal(3, api.Waited.Count);
        Assert.Null(tracker.GetError(Buffer(1)));
    }

    [Fact]
    public void FirstFailure_IsReported_AndAllCommandBuffersAreReleased()
    {
        var api = new FakeCommandBuffers();
        var tracker = new MetalCommandBufferTracker(api);
        for (int i = 1; i <= 4; ++i)
            api.Status[Buffer(i)] = Committed;
        api.Status[Buffer(2)] = MetalCommandBufferTracker.StatusError;
        api.ErrorCodes[Buffer(2)] = 1;
        api.ErrorDescriptions[Buffer(2)] = "first";
        api.Status[Buffer(3)] = MetalCommandBufferTracker.StatusError;
        api.ErrorCodes[Buffer(3)] = 3;
        api.ErrorDescriptions[Buffer(3)] = "second";
        for (int i = 1; i <= 4; ++i)
            tracker.Track(Buffer(i));

        var error = tracker.WaitForAll();

        Assert.Equal("Metal command buffer failed (error 1): first", error);
        Assert.Equal(0, tracker.Count);
        Assert.All(api.RetainCounts.Values, count => Assert.Equal(0, count));
        // The next synchronization has nothing left to report
        Assert.Null(tracker.WaitForAll());
    }

    [Fact]
    public void CompletedCommandBuffers_AreReleasedBehindAFailedOne()
    {
        var api = new FakeCommandBuffers();
        var tracker = new MetalCommandBufferTracker(api);
        var failed = Buffer(1);
        api.Status[failed] = MetalCommandBufferTracker.StatusError;
        api.ErrorDescriptions[failed] = "failed";
        tracker.Track(failed);

        for (int i = 2; i < 100; ++i)
        {
            api.Status[Buffer(i)] = MetalCommandBufferTracker.StatusCompleted;
            tracker.Track(Buffer(i));
        }
        // Everything but the failed one and the newest was released
        Assert.Equal(2, tracker.Count);
        Assert.Equal(1, api.RetainCounts[failed]);
        Assert.Equal(1, api.RetainCounts[Buffer(99)]);
        for (int i = 2; i < 99; ++i)
            Assert.Equal(0, api.RetainCounts[Buffer(i)]);

        // The failure behind the many completed buffers is still reported
        var error = tracker.WaitForAll();
        Assert.StartsWith("Metal command buffer failed", error, StringComparison.Ordinal);
        Assert.EndsWith("failed", error, StringComparison.Ordinal);
        Assert.All(api.RetainCounts.Values, count => Assert.Equal(0, count));
    }

    [Fact]
    public void CompletedCommandBuffers_AreReleasedBetweenFailedOnes()
    {
        var api = new FakeCommandBuffers();
        var tracker = new MetalCommandBufferTracker(api);
        api.Status[Buffer(1)] = MetalCommandBufferTracker.StatusError;
        api.Status[Buffer(2)] = MetalCommandBufferTracker.StatusCompleted;
        api.Status[Buffer(3)] = MetalCommandBufferTracker.StatusError;
        api.Status[Buffer(4)] = MetalCommandBufferTracker.StatusCompleted;
        api.Status[Buffer(5)] = Committed;
        api.Status[Buffer(6)] = Committed;
        for (int i = 1; i <= 6; ++i)
            tracker.Track(Buffer(i));

        api.Status[Buffer(7)] = Committed;
        tracker.Track(Buffer(7));

        // 2 and 4 completed and were released, the failed ones and the pending
        // ones stay in commit order
        Assert.Equal(5, tracker.Count);
        Assert.Equal(0, api.RetainCounts[Buffer(2)]);
        Assert.Equal(0, api.RetainCounts[Buffer(4)]);
        foreach (var id in new[] { 1, 3, 5, 6, 7 })
            Assert.Equal(1, api.RetainCounts[Buffer(id)]);
        tracker.WaitForAll();
        Assert.Equal([5, 6, 7], api.Waited.GetRange(api.Waited.Count - 3, 3)
            .ConvertAll(b => (int)b));
    }

    [Fact]
    public void PendingCommandBuffer_StopsTheScan_AndKeepsTheLaterOnes()
    {
        var api = new FakeCommandBuffers();
        var tracker = new MetalCommandBufferTracker(api);
        const int Count = 1000;
        for (int i = 1; i <= Count; ++i)
        {
            api.Status[Buffer(i)] = Committed;
            tracker.Track(Buffer(i));
        }

        // No synchronization and nothing completed: each commit asks only the
        // oldest command buffer, instead of every tracked one (quadratic)
        Assert.Equal(Count, tracker.Count);
        Assert.Equal(Count - 1, api.StatusQueries);

        // Once the queue completed them, the next commit releases all of them
        for (int i = 1; i <= Count; ++i)
            api.Status[Buffer(i)] = MetalCommandBufferTracker.StatusCompleted;
        api.Status[Buffer(Count + 1)] = Committed;
        tracker.Track(Buffer(Count + 1));
        Assert.Equal(1, tracker.Count);
        for (int i = 1; i <= Count; ++i)
            Assert.Equal(0, api.RetainCounts[Buffer(i)]);
    }
}

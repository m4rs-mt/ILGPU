// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallStackRunner.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using Xunit;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Runs actions on threads with a given stack size, and with a given stack budget
/// left, which makes tests of stack depth guards independent of the real stack size.
/// </summary>
static class SmallStackRunner
{
    /// <summary>
    /// The time that a thread gets to finish, which is far more than the compilations
    /// of the tests need.
    /// </summary>
    public static readonly TimeSpan JoinTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The bytes of stack the runtime keeps in reserve on 64-bit platforms:
    /// <c>TryEnsureSufficientExecutionStack</c> fails when less is left.
    /// </summary>
    private const int RuntimeReserve = 128 << 10;

    /// <summary>
    /// The bytes of stack each frame of <see cref="CountFrames"/> and
    /// <see cref="Burn(int, Action)"/> takes at least.
    /// </summary>
    private const int BurnFrameSize = 4096;

    /// <summary>
    /// Returns the stack budget of a fresh stack of the given size, which is what
    /// remains of it above the reserve of the runtime.
    /// </summary>
    public static int FreshBudget(int stackSize) =>
        Math.Max(stackSize - RuntimeReserve, 1);

    /// <summary>
    /// Runs the given action on a new thread with a stack of the given size and
    /// returns the exception it fails with, if any. With a positive stack budget, the
    /// action runs with only that many bytes of the stack left, see
    /// <see cref="RunWithStackBudget(int, Action)"/>. Fails the test, if the thread
    /// does not finish in time.
    /// </summary>
    public static Exception? Run(int stackSize, int stackBudget, Action action)
    {
        Exception? error = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    if (stackBudget > 0)
                        RunWithStackBudget(stackBudget, action);
                    else
                        action();
                }
#pragma warning disable CA1031 // Do not catch general exception types
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    error = exception;
                }
            },
            stackSize)
        {
            // A thread that does not finish must not keep the test host alive
            IsBackground = true,
        };
        thread.Start();
        if (!thread.Join(JoinTimeout))
            Assert.Fail($"The thread did not finish within {JoinTimeout}.");
        return error;
    }

    /// <summary>
    /// Runs the given action on the current thread with only about the given number
    /// of bytes left until <c>TryEnsureSufficientExecutionStack</c> fails, whatever
    /// the real size of the stack is. The C library recycles the stacks of exited
    /// threads, and may hand a thread a recycled stack of up to four times the
    /// requested size, so the size passed to the constructor of a thread is only a
    /// lower bound of its stack. The budget is what remains above the reserve of the
    /// runtime, see <see cref="FreshBudget(int)"/>.
    /// </summary>
    public static void RunWithStackBudget(int budget, Action action) =>
        Burn(Math.Max(CountFrames() - budget / BurnFrameSize, 0), action);

    /// <summary>
    /// Counts the frames of <see cref="BurnFrameSize"/> bytes the stack of the current
    /// thread holds until <c>TryEnsureSufficientExecutionStack</c> fails. The frames
    /// read their stack, so that the JIT cannot remove it.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CountFrames()
    {
        Span<byte> frame = stackalloc byte[BurnFrameSize];
        frame[0] = 1;
        return RuntimeHelpers.TryEnsureSufficientExecutionStack()
            ? 1 + CountFrames() + frame[0] - 1
            : 0;
    }

    /// <summary>
    /// Runs the given action below the given number of frames of
    /// <see cref="BurnFrameSize"/> bytes.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Burn(int frames, Action action)
    {
        Span<byte> frame = stackalloc byte[BurnFrameSize];
        frame[0] = 1;
        if (frames > 0)
            Burn(frames - 1 + frame[0] - 1, action);
        else
            action();
    }
}

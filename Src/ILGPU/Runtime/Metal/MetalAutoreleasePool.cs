// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalAutoreleasePool.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Runtime.CompilerServices;

namespace ILGPU.Runtime.Metal;

/// <summary>
/// An Objective-C autorelease pool of the calling thread, drained when it is
/// disposed.
/// </summary>
/// <remarks>
/// Metal returns many objects autoreleased, such as command buffers, command
/// encoders, errors and objects of the driver: the innermost autorelease pool of the
/// thread releases them when it is drained. .NET threads have no pool of their own,
/// so without one these objects live until the thread exits. Kernel launches, kernel
/// loads and the creation of devices, accelerators, streams and buffers drain a pool
/// of their own. Push a pool with a <c>using</c> statement and dispose it on the
/// same thread, after the pools pushed after it. Do not copy the value: only the
/// instance that is disposed knows that it has drained the pool, so a copy that is
/// disposed as well pops the pool a second time. The type is public because the
/// launchers that ILGPUC generates are compiled into the assembly of the user.
/// </remarks>
public ref struct MetalAutoreleasePool
{
    /// <summary>
    /// The token of the pool, or zero once it has been drained.
    /// </summary>
    private IntPtr _token;

    /// <summary>
    /// Creates a pool wrapper for the given pool token.
    /// </summary>
    private MetalAutoreleasePool(IntPtr token)
    {
        _token = token;
    }

    /// <summary>
    /// Pushes a new autorelease pool on the calling thread.
    /// </summary>
    /// <returns>The pool, which drains when it is disposed.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static MetalAutoreleasePool Push() =>
        new(MetalAPI.AutoreleasePoolPush());

    /// <summary>
    /// Drains the pool, which releases the objects autoreleased since it was pushed.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        if (_token == IntPtr.Zero)
            return;
        MetalAPI.AutoreleasePoolPop(_token);
        _token = IntPtr.Zero;
    }
}

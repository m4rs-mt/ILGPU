// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2024-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Debug.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using System.Reflection;

namespace ILGPUC.Frontend.Intrinsic;

partial class Intrinsics
{
    /// <summary>
    /// The name of the ILGPU library assembly.
    /// </summary>
    private static readonly string? LibraryAssemblyName =
        typeof(ILGPU.Index1D).Assembly.GetName().Name;

    /// <summary>
    /// Handles debug assert operations.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Debug_Assert(ref InvocationContext context)
    {
        var builder = context.Builder;
        var location = context.Location;

        var condition = context.Pull();

        var message = context.NumArguments == 1
            ? builder.CreatePrimitiveValue(location, "Assert failed")
            : context.Pull();

        return builder.CreateDebugAssert(
            location,
            condition,
            message,
            IsLibraryCheck(context.CallerMethod));
    }

    /// <summary>
    /// Handles debug fail operations.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <returns>The resulting value.</returns>
    private static Value? Debug_Fail(ref InvocationContext context)
    {
        var builder = context.Builder;
        var location = context.Location;

        return builder.CreateDebugAssert(
            location,
            builder.CreatePrimitiveValue(location, false),
            context.Pull(),
            IsLibraryCheck(context.CallerMethod));
    }

    /// <summary>
    /// Returns true if an assertion in the given method is a check of the ILGPU
    /// library, such as an index range check, instead of one in the code of the
    /// kernel.
    /// </summary>
    /// <param name="method">The method containing the assertion.</param>
    private static bool IsLibraryCheck(MethodBase method) =>
        method.Module.Assembly.GetName().Name == LibraryAssemblyName;
}


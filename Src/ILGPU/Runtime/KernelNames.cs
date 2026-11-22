// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelNames.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Globalization;
using System.IO;

namespace ILGPU.Runtime;

/// <summary>
/// Creates the names under which messages and load statuses report kernels. The
/// runtime launchers and ILGPUC (for the kernels it compiles) both use this scheme,
/// so that every error names a kernel in the same way:
/// <c>Namespace.Type.Method</c> for a kernel method, <c>Namespace.Type.Method.Local</c>
/// for a local function, and <c>Namespace.Type.Method (File.cs:12)</c> for an inline
/// lambda of the method <c>Method</c>, followed by the file and the line of the
/// statement that launches it.
/// </summary>
static class KernelNames
{
    /// <summary>
    /// Creates the name of a kernel method.
    /// </summary>
    /// <param name="typeName">
    /// The name of the declaring type, qualified with its namespace and without
    /// generic arity suffixes.
    /// </param>
    /// <param name="methodName">
    /// The name of the method, or <c>Method.Local</c> for a local function.
    /// </param>
    public static string Create(string typeName, string methodName) =>
        $"{typeName}.{methodName}";

    /// <summary>
    /// Creates the name of an inline lambda kernel.
    /// </summary>
    /// <param name="typeName">The name of the type that declares the lambda.</param>
    /// <param name="methodName">The name of the method that declares the lambda.</param>
    /// <param name="filePath">The file of the statement that launches the lambda.</param>
    /// <param name="line">
    /// The line of the statement that launches the lambda (1-based), or zero if it is
    /// not known.
    /// </param>
    public static string CreateInline(
        string typeName,
        string methodName,
        string? filePath,
        int line)
    {
        var name = Create(typeName, methodName);
        string fileName = string.IsNullOrEmpty(filePath)
            ? string.Empty
            : Path.GetFileName(filePath);
        return fileName.Length < 1 || line < 1
            ? name
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{name} ({fileName}:{line})");
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelDiagnosticIdTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Roslyn.Analysis;
using System;
using System.Linq;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the identifiers of the diagnostics of kernel analysis.
/// </summary>
public sealed class KernelDiagnosticIdTests
{
    /// <summary>
    /// Every diagnostic has an identifier of its own: a shared identifier would
    /// make it impossible to suppress or document one diagnostic without the other.
    /// </summary>
    [Fact]
    public void DiagnosticIds_AreDistinct()
    {
        var ids = typeof(KernelDiagnostic)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string) &&
                field.Name.EndsWith("Id", StringComparison.Ordinal))
            .Select(field => (field.Name, Id: (string)field.GetRawConstantValue()!))
            .ToList();
        Assert.NotEmpty(ids);

        var duplicates = ids
            .GroupBy(entry => entry.Id)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key}: " +
                string.Join(", ", group.Select(entry => entry.Name)))
            .ToList();
        Assert.True(duplicates.Count == 0, string.Join("; ", duplicates));
    }
}

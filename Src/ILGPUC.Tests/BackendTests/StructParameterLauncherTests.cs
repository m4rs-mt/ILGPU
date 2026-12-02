// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StructParameterLauncherTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the launchers of every backend that marshal struct parameters
/// field by field pair every field of the kernel structure with the user field
/// it holds. The runtime orders the fields of tuples by size, such as the long of
/// the tuple (int, long), which comes first, while the user fields are listed in
/// declaration order, and the padding fields of tuples have no user field.
/// </summary>
public sealed class StructParameterLauncherTests
{
    /// <summary>
    /// The accessors of the user fields of the kernel parameters in declaration
    /// order, as the Roslyn frontend extracts them.
    /// </summary>
    private static readonly string[]?[] FieldAccessors =
    [
        ["Item1", "Item2"],
        [
            "A", "P.Item1", "P.Item2", "V",
            "T.Item1", "T.Item2", "T.Item3", "T.Item4", "B",
        ],
    ];

    /// <summary>
    /// The user fields of the structure parameter in the order of the fields of
    /// its kernel structure.
    /// </summary>
    private static readonly string[] HolderFieldOrder =
    [
        "A", "P.Item1", "P.Item2", "V",
        "T.Item3", "T.Item2", "T.Item1", "T.Item4", "B",
    ];

    /// <summary>
    /// The pattern of the expressions that marshal the long of the tuple of the
    /// structure parameter into a long field or argument (if the backend names
    /// the type).
    /// </summary>
    private static readonly Dictionary<BackendType, string?> LongFieldPatterns = new()
    {
        [BackendType.CPU] =
            @"\.Field4 = unchecked\(\(long\)param_holder\.T\.Item3\)",
        [BackendType.Cuda] =
            @"Unsafe\.As<long, byte>\(ref args\.param_holder\.Field4\), " +
            @"param_holder\.T\.Item3\)",
        [BackendType.ROCm] =
            @"Unsafe\.As<long, byte>\(ref args\.param_holder\.Field4\), " +
            @"param_holder\.T\.Item3\)",
        [BackendType.Metal] =
            @"SetBytes\(encoder, param_holder\.T\.Item3, sizeof\(long\)",
        [BackendType.OpenCL] = null,
    };

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.Metal)]
    public void ReorderedAndPaddedFields_PairWithTheirUserFields(BackendType backend)
    {
        var kernel = typeof(ValueTupleKernels)
            .GetMethod(nameof(ValueTupleKernels.TupleParameterKernel))!;
        using var helper = new CompilationHelper();
        var (_, wrapper) = helper.GenerateLauncher(
            kernel,
            backend,
            launchParamFieldAccessors: FieldAccessors);

        // Padding fields have no user field, and their kernel fields or
        // arguments keep or get default values
        Assert.DoesNotMatch(@"(?<![\w.])param_holder\.Field\d", wrapper);

        var order = new List<string>();
        foreach (Match match in Regex.Matches(
            wrapper,
            @"(?<![\w.])param_holder\.([\w.]+)"))
        {
            var accessor = match.Groups[1].Value;
            if (accessor.StartsWith("V.", StringComparison.Ordinal))
                accessor = "V";
            if (!order.Contains(accessor))
                order.Add(accessor);
        }
        Assert.Equal(HolderFieldOrder, order);
        if (LongFieldPatterns[backend] is string pattern)
            Assert.Matches(pattern, wrapper);

        // The CPU launcher marshals the tuple parameter field by field, too,
        // while the other launchers pass its bytes
        if (backend == BackendType.CPU)
        {
            Assert.Matches(
                @"\.Field0 = unchecked\(\(long\)param_pair\.Item2\)",
                wrapper);
        }
    }
}

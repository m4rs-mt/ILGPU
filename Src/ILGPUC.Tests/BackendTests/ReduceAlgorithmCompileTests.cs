// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ReduceAlgorithmCompileTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Collections.Generic;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// The kernels of Reduce compile on every backend without warnings, and an operation
/// that the group collective of the reduction cannot compute is error ILGPU1223 at
/// the user's argument, at its original line and column.
/// </summary>
public sealed class ReduceAlgorithmCompileTests : AlgorithmCompileTestBase
{
    /// <summary>
    /// The programs with 32-bit reductions, which every backend compiles.
    /// </summary>
    private static readonly string[] Programs =
    [
        "TestPrograms/Algorithms/Reduce/ReduceAlgorithms.cs",
    ];

    /// <summary>
    /// The programs with long and double reductions, for the backends with doubles
    /// and 64-bit atomics.
    /// </summary>
    private static readonly string[] Programs64Bit =
    [
        "TestPrograms/Algorithms/Reduce/Reduce64Bit.cs",
        "TestPrograms/Algorithms/Reduce/ReduceEmulatedCpu.cs",
    ];

    /// <summary>
    /// The public name of the reductions of int.
    /// </summary>
    private const string ReduceInt = "ILGPU.ScanReduce.Reduction.Reduce<int>";

    /// <summary>
    /// The public name of the reductions of the user struct.
    /// </summary>
    private const string ReducePair = "ILGPU.ScanReduce.Reduction.Reduce<Pair>";

    /// <summary>
    /// The head of every program with an unsupported operation (lines 1-17).
    /// </summary>
    private const string Head = """
        using System;
        using ILGPU;
        using ILGPU.Runtime;
        using ILGPU.ScanReduce;
        public struct Pair
        {
            public int A;
            public int B;
            public static Pair operator +(Pair x, Pair y) =>
                new Pair { A = x.A + y.A, B = x.B + y.B };
        }
        static class Ops
        {
            public static int Sub(int a, int b) => a - b;
            public static void AtomicAdd(ref int t, int v) => Atomic.Add(ref t, v);
        }
        static class Program
        """;

    /// <summary>
    /// A program with an unsupported operation.
    /// </summary>
    /// <param name="Source">The source of the program.</param>
    /// <param name="Algorithm">The public name of the call.</param>
    /// <param name="Marker">The text of the user's argument.</param>
    /// <param name="Parameter">
    /// The parameter that the user's argument binds to: <c>apply</c> of Reduce, or
    /// the parameter of the user's wrapper that forwards it.
    /// </param>
    /// <param name="Line">The pinned one-based line of the user's argument.</param>
    /// <param name="Column">The pinned one-based column of the user's argument.</param>
    private sealed record OperationCase(
        string Source,
        string Algorithm,
        string Marker,
        string Parameter,
        int Line,
        int Column);

    /// <summary>
    /// The programs with an unsupported operation by name. ILGPU1223 must name the
    /// pinned line and column of the user's argument, which the marker locates too.
    /// </summary>
    private static readonly Dictionary<string, OperationCase> Cases = new()
    {
        // The lambda shares the first line of the call with the redirected prefix
        ["subtraction lambda"] = new(
            Head + """

                {
                    static void Main() { }
                    static void Run(AcceleratorStream stream, ArrayView<int> view)
                    {
                        stream.Reduce(view, 0, (a, b) => a - b, Ops.AtomicAdd);
                    }
                }
                """,
            ReduceInt,
            "(a, b) => a - b",
            "apply",
            22,
            32),
        ["struct operator"] = new(
            Head + """

                {
                    static void Main() { }
                    static void Run(AcceleratorStream stream, ArrayView<Pair> view)
                    {
                        stream.Reduce(
                            view,
                            default(Pair),
                            (a, b) => a + b,
                            (ref Pair t, Pair v) =>
                            {
                                Atomic.Add(ref t.A, v.A);
                                Atomic.Add(ref t.B, v.B);
                            });
                    }
                }
                """,
            ReducePair,
            "(a, b) => a + b",
            "apply",
            25,
            13),
        ["method group"] = new(
            Head + """

                {
                    static void Main() { }
                    static void Run(AcceleratorStream stream, ArrayView<int> view)
                    {
                        using var output = stream.Allocate1D<int>(1);
                        stream.Reduce(view, output.View, 0, Ops.Sub, Ops.AtomicAdd);
                    }
                }
                """,
            ReduceInt,
            "Ops.Sub",
            "apply",
            23,
            45),
        ["lambda through a wrapper"] = new(
            Head + """

                {
                    static void Main() { }
                    static int Wrap(
                        AcceleratorStream stream,
                        ArrayView<int> view,
                        Func<int, int, int> op) =>
                        stream.Reduce(view, 0, op, Ops.AtomicAdd);
                    static void Run(AcceleratorStream stream, ArrayView<int> view) =>
                        Wrap(stream, view, (a, b) => a - b);
                }
                """,
            ReduceInt,
            "(a, b) => a - b",
            "op",
            26,
            28),
    };

    /// <summary>
    /// The names of the programs with an unsupported operation.
    /// </summary>
    public static TheoryData<string> Operations => new(Cases.Keys);

    /// <summary>
    /// Asserts that the program with the given name fails with ILGPU1223 at its
    /// pinned location.
    /// </summary>
    private static Task AssertOperationErrorAsync(BackendType backend, string name)
    {
        var (source, algorithm, marker, parameter, line, column) = Cases[name];
        Assert.Equal((line, column), DiagnosticLocationAssert.Find(source, marker));
        return AlgorithmTestSupport.AssertAlgorithmOperationError(
            backend,
            source,
            line,
            column,
            algorithm,
            parameter,
            "Group.Reduce");
    }

    /// <summary>
    /// Builds every program that compiles on the given backend on its own and
    /// asserts that its calls compiled without warnings.
    /// </summary>
    private static async Task AssertProgramsCompileAsync(
        BackendType backend,
        bool with64Bit)
    {
        string[] programs = with64Bit ? [.. Programs, .. Programs64Bit] : Programs;
        foreach (var program in programs)
            await AssertCompilesWithoutWarningsAsync(backend, program);
    }

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_ReduceAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.Cuda, true);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_ReduceAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.ROCm, true);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_ReduceAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.OpenCL, true);

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_ReduceAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.Metal, false);

    [SkippableFact]
    public Task CPU_ReduceAlgorithms_Compile() =>
        AssertProgramsCompileAsync(BackendType.CPU, true);

    [SkippableTheory]
    [Trait("Backend", "Cuda")]
    [MemberData(nameof(Operations))]
    public Task Cuda_UnsupportedOperation_IsILGPU1223(string name) =>
        AssertOperationErrorAsync(BackendType.Cuda, name);

    [SkippableTheory]
    [Trait("Backend", "ROCm")]
    [MemberData(nameof(Operations))]
    public Task ROCm_UnsupportedOperation_IsILGPU1223(string name) =>
        AssertOperationErrorAsync(BackendType.ROCm, name);

    [SkippableTheory]
    [Trait("Backend", "OpenCL")]
    [MemberData(nameof(Operations))]
    public Task OpenCL_UnsupportedOperation_IsILGPU1223(string name) =>
        AssertOperationErrorAsync(BackendType.OpenCL, name);

    [SkippableTheory]
    [Trait("Backend", "Metal")]
    [MemberData(nameof(Operations))]
    public Task Metal_UnsupportedOperation_IsILGPU1223(string name) =>
        AssertOperationErrorAsync(BackendType.Metal, name);

    [SkippableTheory]
    [MemberData(nameof(Operations))]
    public Task CPU_UnsupportedOperation_IsILGPU1223(string name) =>
        AssertOperationErrorAsync(BackendType.CPU, name);
}

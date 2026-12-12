// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ScanAlgorithmCompileTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// The kernels of the scans compile on every backend without warnings, both the
/// multi-pass kernels and the single-pass kernel (which only Cuda runs); operations
/// that the collectives of the scans cannot compute are error ILGPU1223 at the user's
/// argument.
/// </summary>
public sealed class ScanAlgorithmCompileTests : AlgorithmCompileTestBase
{
    /// <summary>
    /// The programs whose algorithm calls are compiled.
    /// </summary>
    private static readonly string[] Programs =
    [
        "TestPrograms/Algorithms/Scan/ScanAlgorithms.cs",
        "TestPrograms/Algorithms/Scan/ScanChecks.cs",
    ];

    /// <summary>
    /// A program with one call of each scan (long minimum and int sum).
    /// </summary>
    private const string ScanCalls = """
        using System;
        using ILGPU;
        using ILGPU.Runtime;
        using ILGPU.ScanReduce;

        static class Program
        {
            static void Run(
                AcceleratorStream stream,
                ArrayView<long> view,
                ArrayView<int> ints)
            {
                stream.ExclusiveScan(view, view, long.MaxValue, (a, b) => Math.Min(a, b));
                stream.InclusiveScan(ints, ints, 0, (a, b) => a + b);
            }

            static void Main() { }
        }
        """;

    /// <summary>
    /// A subtraction, on the first line of the call (line 10, column 45).
    /// </summary>
    private const string Subtraction = """
        using System;
        using ILGPU;
        using ILGPU.Runtime;
        using ILGPU.ScanReduce;

        static class Program
        {
            static void Run(AcceleratorStream stream, ArrayView<int> view)
            {
                stream.InclusiveScan(view, view, 0, (a, b) => a - b);
            }

            static void Main() { }
        }
        """;

    /// <summary>
    /// The addition of a user structure (line 19, column 13).
    /// </summary>
    private const string StructOperation = """
        using System;
        using ILGPU;
        using ILGPU.Runtime;
        using ILGPU.ScanReduce;

        public struct Pair
        {
            public int A;
            public int B;
            public static Pair operator +(Pair x, Pair y) =>
                new() { A = x.A + y.A, B = x.B + y.B };
        }

        static class Program
        {
            static void Run(AcceleratorStream stream, ArrayView<Pair> view)
            {
                stream.ExclusiveScan(view, view, default,
                    (a, b) => a + b);
            }

            static void Main() { }
        }
        """;

    /// <summary>
    /// Builds the scan calls for the given backend and asserts that they compiled
    /// without diagnostics and that the kernels of the given scan kernel methods were
    /// launched from the calls.
    /// </summary>
    private static async Task AssertKernelsCompileAsync(
        BackendType backend,
        params string[] kernelMethods)
    {
        var (build, diagnostics) = await AlgorithmTestSupport.BuildAlgorithmProgramAsync(
            backend,
            ScanCalls);
        Assert.Empty(diagnostics.Select(d => d.ToString()));
        var launches = build.Analysis!.AllKernels
            .Where(k => build.Instantiation.AlgorithmTrees.Contains(
                k.LaunchInfo.Invocation.SyntaxTree))
            .Select(k => k.LaunchInfo.Invocation.ToString())
            .ToList();
        foreach (var method in kernelMethods)
        {
            // Two calls, one kernel of each method per call
            Assert.Equal(
                2,
                launches.Count(l => l.Contains(
                    $"ScanKernels.{method}",
                    StringComparison.Ordinal)));
        }
    }

    /// <summary>
    /// Asserts that a subtraction gives ILGPU1223 at the user's lambda.
    /// </summary>
    private static Task AssertSubtractionRejectedAsync(BackendType backend) =>
        AlgorithmTestSupport.AssertAlgorithmOperationError(
            backend,
            Subtraction,
            line: 10,
            column: 45,
            "ILGPU.ScanReduce.Scanner.InclusiveScan<int>",
            "operation",
            "Group.Reduce");

    /// <summary>
    /// Asserts that the addition of a user structure gives ILGPU1223 at the user's
    /// lambda.
    /// </summary>
    private static Task AssertStructOperationRejectedAsync(BackendType backend) =>
        AlgorithmTestSupport.AssertAlgorithmOperationError(
            backend,
            StructOperation,
            line: 19,
            column: 13,
            "ILGPU.ScanReduce.Scanner.ExclusiveScan<Pair>",
            "operation",
            "Group.Reduce");

    #region Programs

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_ScanAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.Cuda, Programs);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_ScanAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.ROCm, Programs);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_ScanAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.OpenCL, Programs);

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_ScanAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.Metal, Programs);

    [SkippableFact]
    public Task CPU_ScanAlgorithms_Compile() =>
        AssertCompilesWithoutWarningsAsync(BackendType.CPU, Programs);

    #endregion

    #region Multi-Pass

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_MultiPassScan_Compiles() =>
        AssertKernelsCompileAsync(
            BackendType.Cuda,
            "ReduceTiles",
            "ScanTileSums",
            "ScanTiles");

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_MultiPassScan_Compiles() =>
        AssertKernelsCompileAsync(
            BackendType.ROCm,
            "ReduceTiles",
            "ScanTileSums",
            "ScanTiles");

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_MultiPassScan_Compiles() =>
        AssertKernelsCompileAsync(
            BackendType.OpenCL,
            "ReduceTiles",
            "ScanTileSums",
            "ScanTiles");

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_MultiPassScan_Compiles() =>
        AssertKernelsCompileAsync(
            BackendType.Metal,
            "ReduceTiles",
            "ScanTileSums",
            "ScanTiles");

    [SkippableFact]
    public Task CPU_MultiPassScan_Compiles() =>
        AssertKernelsCompileAsync(
            BackendType.CPU,
            "ReduceTiles",
            "ScanTileSums",
            "ScanTiles");

    #endregion

    #region Single Pass

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_SinglePassScan_Compiles() =>
        AssertKernelsCompileAsync(BackendType.Cuda, "SinglePassScan");

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_SinglePassScan_Compiles() =>
        AssertKernelsCompileAsync(BackendType.ROCm, "SinglePassScan");

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_SinglePassScan_Compiles() =>
        AssertKernelsCompileAsync(BackendType.OpenCL, "SinglePassScan");

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_SinglePassScan_Compiles() =>
        AssertKernelsCompileAsync(BackendType.Metal, "SinglePassScan");

    [SkippableFact]
    public Task CPU_SinglePassScan_Compiles() =>
        AssertKernelsCompileAsync(BackendType.CPU, "SinglePassScan");

    #endregion

    #region Operations

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_Subtraction_IsRejected() =>
        AssertSubtractionRejectedAsync(BackendType.Cuda);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_Subtraction_IsRejected() =>
        AssertSubtractionRejectedAsync(BackendType.ROCm);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_Subtraction_IsRejected() =>
        AssertSubtractionRejectedAsync(BackendType.OpenCL);

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_Subtraction_IsRejected() =>
        AssertSubtractionRejectedAsync(BackendType.Metal);

    [SkippableFact]
    public Task CPU_Subtraction_IsRejected() =>
        AssertSubtractionRejectedAsync(BackendType.CPU);

    [SkippableFact]
    [Trait("Backend", "Cuda")]
    public Task Cuda_StructOperation_IsRejected() =>
        AssertStructOperationRejectedAsync(BackendType.Cuda);

    [SkippableFact]
    [Trait("Backend", "ROCm")]
    public Task ROCm_StructOperation_IsRejected() =>
        AssertStructOperationRejectedAsync(BackendType.ROCm);

    [SkippableFact]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_StructOperation_IsRejected() =>
        AssertStructOperationRejectedAsync(BackendType.OpenCL);

    [SkippableFact]
    [Trait("Backend", "Metal")]
    public Task Metal_StructOperation_IsRejected() =>
        AssertStructOperationRejectedAsync(BackendType.Metal);

    [SkippableFact]
    public Task CPU_StructOperation_IsRejected() =>
        AssertStructOperationRejectedAsync(BackendType.CPU);

    #endregion
}

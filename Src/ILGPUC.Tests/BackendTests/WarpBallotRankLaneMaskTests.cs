// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpBallotRankLaneMaskTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Compilers;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that the CUDA warp ballot ranks, which count the lanes of a ballot below
/// the current lane, take the lanes below from the <c>%lanemask_lt</c> register.
/// The warps of a block consist of consecutive linear thread indices (X fastest),
/// so the X thread index is not the lane in the blocks of implicitly grouped 2D and
/// 3D launches, which have several rows (a 10x7 extent runs one 10x7 block).
/// </summary>
public sealed class WarpBallotRankLaneMaskTests
{
    /// <summary>
    /// Kernels whose warp sums and prefix sums of values that are 0 or 1 count the
    /// lanes of ballots.
    /// </summary>
    private static class BallotRankKernels
    {
        public static void Ranks1D(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            int bit = data[index] > 0 ? 1 : 0;
            data[index] =
                Warp.ExclusiveScan(bit, 0, (a, b) => a + b) +
                Warp.InclusiveScan(bit, (a, b) => a + b) * 64;
        }

        public static void Ranks2D(
            Index2D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int width)
        {
            int linear = index.Y * width + index.X;
            int bit = data[linear] > 0 ? 1 : 0;
            data[linear] =
                Warp.ExclusiveScan(bit, 0, (a, b) => a + b) +
                Warp.InclusiveScan(bit, (a, b) => a + b) * 64;
        }

        public static void Ranks3D(
            Index3D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int width,
            int height)
        {
            int linear = (index.Z * height + index.Y) * width + index.X;
            int bit = data[linear] > 0 ? 1 : 0;
            data[linear] =
                Warp.ExclusiveScan(bit, 0, (a, b) => a + b) +
                Warp.InclusiveScan(bit, (a, b) => a + b) * 64;
        }

        public static void CountsOnly(
            Index2D index,
            ArrayView1D<int, Stride1D.Dense> data,
            int width)
        {
            int linear = index.Y * width + index.X;
            int bit = data[linear] > 0 ? 1 : 0;
            data[linear] = Warp.AllReduce(bit, (a, b) => a + b);
        }
    }

    private const string Ballot = "__popc(__ballot_sync(__activemask(), ";
    private const string LaneMask = " & ilgpu_lanemask_lt())";

    /// <summary>
    /// The definition of the lane mask, as the CUDA source declares it.
    /// </summary>
    private const string LaneMaskDefinition =
        "static __device__ __forceinline__ unsigned int ilgpu_lanemask_lt()\n" +
        "{\n" +
        "    unsigned int mask;\n" +
        "    asm(\"mov.u32 %0, %%lanemask_lt;\" : \"=r\"(mask));\n" +
        "    return mask;\n" +
        "}\n";

    /// <summary>
    /// The exclusive and the inclusive prefix sum of every kernel rank the lanes
    /// with the lane mask of the register, which the source defines once, instead
    /// of a mask of the lanes below the X thread index.
    /// </summary>
    [Theory]
    [InlineData(nameof(BallotRankKernels.Ranks1D))]
    [InlineData(nameof(BallotRankKernels.Ranks2D))]
    [InlineData(nameof(BallotRankKernels.Ranks3D))]
    public void Cuda_RanksWithLaneMaskRegister(string kernel)
    {
        var source = GenerateSource(BackendType.Cuda, GetKernel(kernel));

        Assert.Equal(
            2,
            Regex.Matches(
                source,
                Regex.Escape(Ballot) + @"[^;]*" + Regex.Escape(LaneMask)).Count);
        Assert.Equal(1, Count(source, LaneMaskDefinition));
        Assert.Equal(1, Count(source, "%%lanemask_lt"));
        Assert.DoesNotContain("warpSize - 1", source);
        Assert.DoesNotContain("1u << ", source);
    }

    /// <summary>
    /// The group radix sort ranks its 2-bit digits with warp scans, not ballot
    /// ranks, so its source defines no lane mask.
    /// </summary>
    [Fact]
    public void Cuda_GroupRadixSort_DefinesNoLaneMask()
    {
        var source = GenerateSource(BackendType.Cuda, GroupRadixSortKernel);
        Assert.Equal(0, Count(source, LaneMask));
        Assert.DoesNotContain("ilgpu_lanemask_lt", source);
        Assert.DoesNotContain("%%lanemask_lt", source);
    }

    /// <summary>
    /// Sources without ranks define no lane mask, and neither do ROCm sources,
    /// whose ranks use the <c>__lanemask_lt</c> of HIP.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, nameof(BallotRankKernels.CountsOnly), 0)]
    [InlineData(BackendType.ROCm, nameof(BallotRankKernels.CountsOnly), 0)]
    [InlineData(BackendType.ROCm, nameof(BallotRankKernels.Ranks2D), 2)]
    [InlineData(BackendType.ROCm, nameof(BallotRankKernels.Ranks3D), 2)]
    public void OtherSources_DefineNoLaneMask(
        BackendType backend,
        string kernel,
        int hipRanks)
    {
        var source = GenerateSource(backend, GetKernel(kernel));
        Assert.DoesNotContain("ilgpu_lanemask_lt", source);
        Assert.DoesNotContain("asm(", source);
        Assert.Equal(hipRanks, Count(source, " & __lanemask_lt()))"));
    }

    /// <summary>
    /// nvcc compiles the kernels to PTX that reads the lane mask register.
    /// </summary>
    [SkippableTheory]
    [InlineData(nameof(BallotRankKernels.Ranks1D))]
    [InlineData(nameof(BallotRankKernels.Ranks2D))]
    [InlineData(nameof(BallotRankKernels.Ranks3D))]
    [Trait("Backend", "Cuda")]
    public async Task Cuda_Ptx_ReadsLaneMaskRegister(string kernel)
    {
        var ptx = await CompileToPtxAsync(GetKernel(kernel));
        Assert.Matches(@"mov\.u32\s+%r\d+, %lanemask_lt;", ptx);
    }

    /// <summary>
    /// The kernels and the group radix sort compile with nvcc to the binary that
    /// the runtime loads.
    /// </summary>
    [SkippableTheory]
    [InlineData(nameof(BallotRankKernels.Ranks1D))]
    [InlineData(nameof(BallotRankKernels.Ranks2D))]
    [InlineData(nameof(BallotRankKernels.Ranks3D))]
    [InlineData(nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel))]
    [Trait("Backend", "Cuda")]
    public async Task Cuda_CompilesNatively(string kernel)
    {
        await SkipWithoutCompilerAsync();

        var method = kernel == nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel)
            ? GroupRadixSortKernel
            : GetKernel(kernel);
        using var helper = new CompilationHelper(BackendType.Cuda);
        var result = await helper.CompileToNativeAsync(method, BackendType.Cuda);

        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
    }

    private static MethodInfo GroupRadixSortKernel =>
        typeof(RadixSortKernels).GetMethod(
            nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel))!;

    private static MethodInfo GetKernel(string name) =>
        typeof(BallotRankKernels).GetMethod(name)!;

    private static int Count(string text, string pattern) =>
        Regex.Matches(text, Regex.Escape(pattern)).Count;

    private static string GenerateSource(BackendType backend, MethodInfo kernel)
    {
        using var helper = new CompilationHelper(backend);
        return AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend)).SourceCode
            .ReplaceLineEndings("\n");
    }

    private static async Task SkipWithoutCompilerAsync() =>
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(BackendType.Cuda),
            "Native compiler for Cuda is not available");

    /// <summary>
    /// Compiles the CUDA source of the kernel with the flags of the backend to PTX.
    /// </summary>
    private static async Task<string> CompileToPtxAsync(MethodInfo kernel)
    {
        await SkipWithoutCompilerAsync();

        var properties = new CompilationProperties();
        using var helper = new CompilationHelper(BackendType.Cuda);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, BackendType.Cuda, properties));
        var target = Availability.MapToTarget(BackendType.Cuda)!.Value;
        var manager = new PtxCompilerManager(
            await CompilerManagerFactory.ResolveAsync(target));
        var backend = CompilationHelper.CreateBackend(BackendType.Cuda);
        var result = await backend.CompileSourceAsync(source, manager, properties);

        Assert.NotNull(result);
        Assert.True(result!.Success, $"PTX compilation failed: {result.StdErr}");
        return result.Output!;
    }

    /// <summary>
    /// Forwards the CUDA compile requests of the backend to the native compiler,
    /// asking for PTX instead of a fatbin.
    /// </summary>
    private sealed class PtxCompilerManager(ICompilerManager manager) :
        ICompilerManager
    {
        public Task<CompilationResult> CompileAsync(
            CompileRequest request,
            CancellationToken ct) =>
            manager.CompileAsync(
                new CompileRequest
                {
                    // A comment keys the caches of compiler services by the
                    // output type in any case
                    SourceCode = request.SourceCode + "\n// ptx\n",
                    Target = request.Target,
                    OutputType = OutputType.Ptx,
                    OptimizationLevel = request.OptimizationLevel,
                    IncludePaths = request.IncludePaths,
                    CompilerDirectives = request.CompilerDirectives,
                    ExtraFlags = request.ExtraFlags,
                },
                ct);

        public Task<CompilationCapabilities> GetCapabilitiesAsync(
            CancellationToken ct) =>
            manager.GetCapabilitiesAsync(ct);
    }
}

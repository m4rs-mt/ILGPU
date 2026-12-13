// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: WarpCollectiveNativeSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.RadixSort;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPUC.Backends;
using ILGPUC.Backends.Cuda;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that CUDA and ROCm reduce and scan warps natively where the target can:
/// <c>__reduce_*_sync</c> for 32-bit integers on sm_80 and newer, the wavefront
/// reductions and scans <c>__ockl_wfred_*</c> and <c>__ockl_wfscan_*</c> of the
/// ROCm device library, and ballot counts for sums of values that are 0 or 1 and
/// for the ranks of warp radix sorts (also on Metal, as SIMD-group sums and prefix
/// sums), and that every other case
/// keeps the shuffles.
/// </summary>
public sealed class WarpCollectiveNativeSourceTests
{
    /// <summary>
    /// Warp collectives with the operations and types that select a form.
    /// </summary>
    private static class NativeWarpKernels
    {
        public static void AllReduceAddInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => a + b);

        public static void AllReduceMinUInt(
            Index1D index, ArrayView1D<uint, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => Math.Min(a, b));

        public static void ReduceXorInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.Reduce(data[index], (a, b) => a ^ b);

        public static void AllReduceAddLong(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => a + b);

        public static void AllReduceMaxFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => Math.Max(a, b));

        public static void AllReduceMulInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => a * b);

        public static void InclusiveScanMaxInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.InclusiveScan(data[index], (a, b) => Math.Max(a, b));

        public static void ExclusiveScanMinInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(
                data[index],
                int.MaxValue,
                (a, b) => Math.Min(a, b));

        public static void ExclusiveScanAddNonNeutralInt(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 5, (a, b) => a + b);

        public static void ExclusiveScanAddNegativeZeroFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], -0.0f, (a, b) => a + b);

        public static void AllReduceMinFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => MathF.Min(a, b));

        public static void AllReduceAddFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => a + b);

        public static void InclusiveScanAddFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.InclusiveScan(data[index], (a, b) => a + b);

        public static void ExclusiveScanAddFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(data[index], 0.0f, (a, b) => a + b);

        public static void InclusiveScanMaxFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = Warp.InclusiveScan(data[index], (a, b) => Math.Max(a, b));

        public static void AllReduceMinDouble(
            Index1D index, ArrayView1D<double, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => Math.Min(a, b));

        public static void InclusiveScanAddDouble(
            Index1D index, ArrayView1D<double, Stride1D.Dense> data) =>
            data[index] = Warp.InclusiveScan(data[index], (a, b) => a + b);

        public static void AllReduceMinHalf(
            Index1D index, ArrayView1D<Half, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => XMath.Min(a, b));

        public static void GroupAllReduceMaxFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = ILGPU.Group.AllReduce(
                data[index],
                float.NegativeInfinity,
                (a, b) => Math.Max(a, b));

        public static void GroupInclusiveScanAddFloat(
            Index1D index, ArrayView1D<float, Stride1D.Dense> data) =>
            data[index] = ILGPU.Group.InclusiveScan(data[index], 0.0f, (a, b) => a + b);

        public static void BitCounts(
            Index1D index, ArrayView1D<int, Stride1D.Dense> data)
        {
            int bit = data[index] > 0 ? 1 : 0;
            data[index] =
                Warp.AllReduce(bit, (a, b) => a + b) +
                Warp.ExclusiveScan(bit, 0, (a, b) => a + b) * 64 +
                Warp.InclusiveScan(bit, (a, b) => a + b) * 4096;
        }

        public static void WarpRadixSortInt16(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<short, AscendingInt16>(data[index]);

        public static void WarpRadixSortDescendingUInt8(
            Index1D index, ArrayView1D<byte, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<byte, DescendingUInt8>(data[index]);

        public static void WarpRadixSortInt64(
            Index1D index, ArrayView1D<long, Stride1D.Dense> data) =>
            data[index] = Warp.RadixSort<long, AscendingInt64>(data[index]);
    }

    private const string CudaReduce = "__reduce_";
    private const string CudaShuffle = "__shfl_";
    private const string CudaBallotCount =
        "__popc(__ballot_sync(__activemask(), ";
    private const string CudaBallotRank = " & ilgpu_lanemask_lt())";
    private const string RocmShuffle = "__shfl";
    private const string RocmBallotCount = "(int)__popcll(__ballot(";
    private const string RocmBallotRank = " & __lanemask_lt()))";
    private const string MetalBallotCount = "(int)simd_sum((";
    private const string MetalBallotRank = "(int)simd_prefix_exclusive_sum((";

    /// <summary>
    /// The 32-bit integer reductions on sm_80 are a single <c>__reduce_*_sync</c>
    /// over the lanes of the warp (the block warp mask, as for the shuffles), with
    /// unsigned operands for an unsigned minimum or
    /// maximum and for the bitwise operations.
    /// </summary>
    [Theory]
    [InlineData(
        nameof(NativeWarpKernels.AllReduceAddInt),
        "__reduce_add_sync(ilgpu_warp_mask(), ")]
    [InlineData(
        nameof(NativeWarpKernels.AllReduceMinUInt),
        "((int)__reduce_min_sync(ilgpu_warp_mask(), (unsigned int)(")]
    [InlineData(
        nameof(NativeWarpKernels.ReduceXorInt),
        "((int)__reduce_xor_sync(ilgpu_warp_mask(), (unsigned int)(")]
    public void Cuda_Sm80_ReducesInt32Natively(string kernel, string call)
    {
        var source = GenerateSource(BackendType.Cuda, kernel);
        Assert.Contains(call, source);
        Assert.DoesNotContain(CudaShuffle, source);
        Assert.DoesNotMatch(@"__reduce_\w+_sync\(__activemask", source);
    }

    /// <summary>
    /// The other reductions and all scans keep the shuffles on CUDA.
    /// </summary>
    [Theory]
    [InlineData(nameof(NativeWarpKernels.AllReduceAddLong))]
    [InlineData(nameof(NativeWarpKernels.AllReduceMaxFloat))]
    [InlineData(nameof(NativeWarpKernels.AllReduceMulInt))]
    [InlineData(nameof(NativeWarpKernels.InclusiveScanMaxInt))]
    [InlineData(nameof(NativeWarpKernels.ExclusiveScanMinInt))]
    public void Cuda_Sm80_KeepsShufflesForOtherCollectives(string kernel)
    {
        var source = GenerateSource(BackendType.Cuda, kernel);
        Assert.Contains(CudaShuffle, source);
        Assert.DoesNotContain(CudaReduce, source);
    }

    /// <summary>
    /// Architectures before sm_80 have no <c>__reduce_*_sync</c>.
    /// </summary>
    [Fact]
    public void Cuda_Sm75_KeepsShufflesForInt32Reductions()
    {
        var source = GenerateSource(
            new CudaBackend(CudaArchitecture.SM_75, CudaInstructionSet.ISA_75),
            nameof(NativeWarpKernels.AllReduceAddInt));
        Assert.Contains("__shfl_xor_sync(ilgpu_warp_mask(), ", source);
        Assert.DoesNotContain(CudaReduce, source);
    }

    /// <summary>
    /// The ROCm reductions and scans call the device library, which the source
    /// declares, as the HIP headers declare only some of the reductions.
    /// </summary>
    [Theory]
    [InlineData(
        nameof(NativeWarpKernels.AllReduceAddInt),
        "__ockl_wfred_add_i32(",
        "int __ockl_wfred_add_i32(int)")]
    [InlineData(
        nameof(NativeWarpKernels.AllReduceMinUInt),
        "((int)__ockl_wfred_min_u32((unsigned int)(",
        "unsigned int __ockl_wfred_min_u32(unsigned int)")]
    [InlineData(
        nameof(NativeWarpKernels.ReduceXorInt),
        "__ockl_wfred_xor_i32(",
        "int __ockl_wfred_xor_i32(int)")]
    [InlineData(
        nameof(NativeWarpKernels.AllReduceAddLong),
        "__ockl_wfred_add_i64(",
        "long long __ockl_wfred_add_i64(long long)")]
    [InlineData(
        nameof(NativeWarpKernels.InclusiveScanMaxInt),
        "__ockl_wfscan_max_i32(",
        "int __ockl_wfscan_max_i32(int, bool)")]
    [InlineData(
        nameof(NativeWarpKernels.ExclusiveScanMinInt),
        "__ockl_wfscan_min_i32(",
        "int __ockl_wfscan_min_i32(int, bool)")]
    public void Rocm_ReducesAndScansNatively(
        string kernel,
        string call,
        string declaration)
    {
        var source = GenerateSource(BackendType.ROCm, kernel);
        Assert.Contains(call, source);
        Assert.Contains($"extern \"C\" __device__ {declaration};", source);
        Assert.DoesNotContain(RocmShuffle, source);
    }

    /// <summary>
    /// The float, double and half reductions and scans keep the shuffles on CUDA
    /// and ROCm, with the NaN guard of every minimum and maximum: the device
    /// library's float functions ignore NaN operands (<c>llvm.minnum</c>) and
    /// fill the lanes that a DPP step shifts out with +0.0, which turns a sum or
    /// prefix of -0.0 into +0.0.
    /// </summary>
    [Theory]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceMaxFloat), true)]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceMinFloat), true)]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceAddFloat), false)]
    [InlineData(
        BackendType.ROCm,
        nameof(NativeWarpKernels.InclusiveScanAddFloat),
        false)]
    [InlineData(
        BackendType.ROCm,
        nameof(NativeWarpKernels.ExclusiveScanAddFloat),
        false)]
    [InlineData(
        BackendType.ROCm,
        nameof(NativeWarpKernels.InclusiveScanMaxFloat),
        true)]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceMinDouble), true)]
    [InlineData(
        BackendType.ROCm,
        nameof(NativeWarpKernels.InclusiveScanAddDouble),
        false)]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceMinHalf), true)]
    [InlineData(
        BackendType.ROCm,
        nameof(NativeWarpKernels.GroupAllReduceMaxFloat),
        true)]
    [InlineData(
        BackendType.ROCm,
        nameof(NativeWarpKernels.GroupInclusiveScanAddFloat),
        false)]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.AllReduceMinFloat), true)]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.AllReduceMinDouble), true)]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.AllReduceMinHalf), true)]
    [InlineData(
        BackendType.Cuda,
        nameof(NativeWarpKernels.GroupAllReduceMaxFloat),
        true)]
    public void FloatCollectives_KeepShufflesWithNaNGuards(
        BackendType backend,
        string kernel,
        bool minMax)
    {
        var source = GenerateSource(backend, kernel);
        Assert.Contains(backend == BackendType.Cuda ? CudaShuffle : RocmShuffle, source);
        Assert.DoesNotContain("__ockl_", source);
        Assert.DoesNotContain(CudaReduce, source);
        if (minMax)
            Assert.Contains("isnan(", source);
    }

    /// <summary>
    /// Inclusive scans pass true and exclusive scans false to the device library.
    /// </summary>
    [Theory]
    [InlineData(nameof(NativeWarpKernels.InclusiveScanMaxInt), ", true)")]
    [InlineData(nameof(NativeWarpKernels.ExclusiveScanMinInt), ", false)")]
    public void Rocm_PassesTheScanKind(string kernel, string argument)
    {
        var source = GenerateSource(BackendType.ROCm, kernel);
        Assert.Matches(
            @"__ockl_wfscan_\w+\([^;]*" + Regex.Escape(argument) + ";",
            source);
    }

    /// <summary>
    /// Operations the device library has no reduction for keep the shuffles.
    /// </summary>
    [Fact]
    public void Rocm_KeepsShufflesForMultiplications()
    {
        var source = GenerateSource(
            BackendType.ROCm,
            nameof(NativeWarpKernels.AllReduceMulInt));
        Assert.Contains("__shfl_xor(", source);
        Assert.DoesNotContain("__ockl_", source);
    }

    /// <summary>
    /// The native exclusive scans give the first lane the neutral element, so an
    /// exclusive scan with another identity keeps the shuffles where the backend
    /// has no native scan of the type (ROCm combines a non-neutral integer
    /// identity with its wavefront scan, see WarpExclusiveScanIdentitySourceTests).
    /// </summary>
    [Theory]
    [InlineData(
        BackendType.Cuda,
        nameof(NativeWarpKernels.ExclusiveScanAddNonNeutralInt))]
    [InlineData(
        BackendType.ROCm,
        nameof(NativeWarpKernels.ExclusiveScanAddNegativeZeroFloat))]
    public void ExclusiveScan_WithOtherIdentity_KeepsShuffles(
        BackendType backend,
        string kernel)
    {
        var source = GenerateSource(backend, kernel);
        Assert.Contains("__shfl_up", source);
        Assert.DoesNotContain("__ockl_", source);
        Assert.DoesNotContain("__ballot", source);
        Assert.DoesNotContain(CudaReduce, source);
    }

    /// <summary>
    /// Sums and prefix sums of values that are 0 or 1 count the lanes of a warp
    /// ballot, on every CUDA architecture, on ROCm and on Metal.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.Metal)]
    public void BitCounts_UseBallots(BackendType backend)
    {
        var source = GenerateSource(backend, nameof(NativeWarpKernels.BitCounts));
        AssertBallots(backend, source, counts: 1, ranks: 2);
    }

    /// <summary>
    /// The ballot counts do not need sm_80.
    /// </summary>
    [Fact]
    public void BitCounts_Sm75_UseBallots()
    {
        var source = GenerateSource(
            new CudaBackend(CudaArchitecture.SM_75, CudaInstructionSet.ISA_75),
            nameof(NativeWarpKernels.BitCounts));
        AssertBallots(BackendType.Cuda, source, counts: 1, ranks: 2);
    }

    /// <summary>
    /// The group radix sort ranks the keys of every 2-bit digit with one warp scan
    /// of a flag with a byte per digit value, which is no sum of values that are 0
    /// or 1, so it counts no lanes of ballots.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    [InlineData(BackendType.Metal)]
    public void GroupRadixSort_RanksDigitsWithoutBallots(BackendType backend)
    {
        var source = GenerateSource(
            typeof(RadixSortKernels).GetMethod(
                nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel))!,
            backend);
        AssertBallots(backend, source, counts: 0, ranks: 0);
    }

    /// <summary>
    /// The warp radix sort ranks the lanes of every 2-bit digit of its keys with
    /// counts of the lanes below and counts of all lanes of ballots of three of
    /// the four digit values, and moves the values of a warp through shared memory
    /// instead of shuffles, for keys of every width. Every digit pass has two warp
    /// barriers: one between the stores and the loads of the slots, and one after
    /// the loads that keeps the next pass or sort from overwriting a slot that a
    /// lane has not loaded yet.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda, 32)]
    [InlineData(BackendType.ROCm, 32)]
    [InlineData(BackendType.Metal, 32)]
    [InlineData(BackendType.Cuda, 16)]
    [InlineData(BackendType.ROCm, 16)]
    [InlineData(BackendType.Metal, 16)]
    [InlineData(BackendType.Cuda, 8)]
    [InlineData(BackendType.ROCm, 8)]
    [InlineData(BackendType.Metal, 8)]
    [InlineData(BackendType.Cuda, 64)]
    [InlineData(BackendType.ROCm, 64)]
    [InlineData(BackendType.Metal, 64)]
    public void WarpRadixSort_RanksDigitsWithBallotsAndScattersThroughSharedMemory(
        BackendType backend,
        int bits)
    {
        var source = GenerateSource(GetWarpRadixSortKernel(bits), backend);
        AssertBallots(backend, source, counts: bits / 2 * 3, ranks: bits / 2 * 3);
        Assert.DoesNotContain(
            backend switch
            {
                BackendType.Cuda => CudaShuffle,
                BackendType.ROCm => RocmShuffle,
                _ => "simd_shuffle",
            },
            source);
        // Every digit pass stores to the slots, then waits for the lanes of the
        // warp before loading and again before the next pass or sort may store.
        // The barriers of the ballots are part of expressions, these are
        // statements of their own.
        string barrier = backend switch
        {
            BackendType.Cuda => "__syncwarp()",
            BackendType.ROCm =>
                "__builtin_amdgcn_fence(__ATOMIC_RELEASE, \"wavefront\"); " +
                "__builtin_amdgcn_wave_barrier(); " +
                "__builtin_amdgcn_fence(__ATOMIC_ACQUIRE, \"wavefront\")",
            _ => "simdgroup_barrier(mem_flags::mem_device | " +
                "mem_flags::mem_threadgroup)",
        };
        Assert.Equal(
            bits / 2 * 2,
            Regex.Matches(
                source,
                @"^\s*" + Regex.Escape(barrier) + @";\s*$",
                RegexOptions.Multiline).Count);
        // The slots have the type of the values
        var slotType = bits switch
        {
            8 => backend == BackendType.Metal ? "char" : "signed char",
            16 => "short",
            64 => backend == BackendType.Metal ? "long" : "long long",
            _ => "int",
        };
        Assert.Matches(
            (backend == BackendType.Metal ? "threadgroup " : "__shared__ ") +
            slotType + @" \w+\[1024\]",
            source);
    }

    /// <summary>
    /// The IR of the warp radix sort counts the lanes below every lane for three
    /// values of every 2-bit digit on the targets with ballot ranks only; the group
    /// radix sort ranks its 2-bit digits with warp scans instead.
    /// </summary>
    [Theory]
    [InlineData(nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel),
        BackendType.Cuda, 0)]
    [InlineData(nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel),
        BackendType.ROCm, 0)]
    [InlineData(nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel),
        BackendType.Metal, 0)]
    [InlineData(nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel),
        BackendType.OpenCL, 0)]
    [InlineData(nameof(RadixSortKernels.GroupRadixSortAscendingInt32Kernel),
        BackendType.CPU, 0)]
    [InlineData(nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel),
        BackendType.Cuda, 48)]
    [InlineData(nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel),
        BackendType.ROCm, 48)]
    [InlineData(nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel),
        BackendType.Metal, 48)]
    [InlineData(nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel),
        BackendType.OpenCL, 48)]
    [InlineData(nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel),
        BackendType.CPU, 0)]
    public void RadixSorts_IR_RankWithBallotsOnTargetsWithBallots(
        string kernelName,
        BackendType backend,
        int ranks)
    {
        var kernel = typeof(RadixSortKernels).GetMethod(kernelName)!;
        using var helper = new CompilationHelper(backend);
        var ir = AssertionRecorder.Run(() => helper.GetNormalizedIR(
            kernel,
            IRDumpPoint.AfterBackendTransforms));
        Assert.Equal(
            ranks,
            Regex.Matches(ir, @"@ilgpu\.predicate_barrier\.exclusive_popcount\(")
                .Count);
    }

    /// <summary>
    /// The native forms compile with nvcc (sm_80), hipcc (gfx1100), which links
    /// the device library functions, and the Metal compiler, and so do the
    /// shuffles that the float and half collectives keep on ROCm.
    /// </summary>
    private async Task NativeForms_CompileNatively(BackendType backend, string kernel)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");

        using var helper = new CompilationHelper(backend);
        var result = await helper.CompileToNativeAsync(GetKernel(kernel), backend);

        Assert.NotNull(result);
        Assert.True(result!.Success, $"Native compilation failed: {result.StdErr}");
    }

    [SkippableTheory]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.AllReduceAddInt))]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.AllReduceMinUInt))]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.ReduceXorInt))]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.BitCounts))]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.WarpRadixSortInt16))]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.WarpRadixSortDescendingUInt8))]
    [InlineData(BackendType.Cuda, nameof(NativeWarpKernels.WarpRadixSortInt64))]
    [Trait("Backend", "Cuda")]
    public Task Cuda_NativeForms_CompileNatively(BackendType backend, string kernel) =>
        NativeForms_CompileNatively(backend, kernel);

    [SkippableTheory]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceAddInt))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceMinUInt))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.ReduceXorInt))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceAddLong))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceMaxFloat))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.InclusiveScanAddFloat))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.AllReduceMinHalf))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.InclusiveScanMaxInt))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.ExclusiveScanMinInt))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.BitCounts))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.WarpRadixSortInt16))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.WarpRadixSortDescendingUInt8))]
    [InlineData(BackendType.ROCm, nameof(NativeWarpKernels.WarpRadixSortInt64))]
    [Trait("Backend", "ROCm")]
    public Task ROCm_NativeForms_CompileNatively(BackendType backend, string kernel) =>
        NativeForms_CompileNatively(backend, kernel);

    [SkippableTheory]
    [InlineData(BackendType.Metal, nameof(NativeWarpKernels.BitCounts))]
    [InlineData(BackendType.Metal, nameof(NativeWarpKernels.WarpRadixSortInt16))]
    [InlineData(
        BackendType.Metal,
        nameof(NativeWarpKernels.WarpRadixSortDescendingUInt8))]
    [InlineData(BackendType.Metal, nameof(NativeWarpKernels.WarpRadixSortInt64))]
    [Trait("Backend", "Metal")]
    public Task Metal_NativeForms_CompileNatively(BackendType backend, string kernel) =>
        NativeForms_CompileNatively(backend, kernel);

    /// <summary>
    /// Asserts the number of ballot counts and ranks in the source.
    /// </summary>
    private static void AssertBallots(
        BackendType backend,
        string source,
        int counts,
        int ranks)
    {
        if (backend == BackendType.Metal)
        {
            Assert.DoesNotContain("simd_ballot(", source);
            Assert.Equal(
                counts,
                Regex.Matches(source, Regex.Escape(MetalBallotCount)).Count);
            Assert.Equal(
                ranks,
                Regex.Matches(source, Regex.Escape(MetalBallotRank)).Count);
            return;
        }
        var (count, rank) = backend == BackendType.Cuda
            ? (CudaBallotCount, CudaBallotRank)
            : (RocmBallotCount, RocmBallotRank);
        int all = Regex.Matches(source, Regex.Escape(count)).Count;
        int ranked = Regex.Matches(source, Regex.Escape(rank)).Count;
        Assert.Equal(ranks, ranked);
        Assert.Equal(counts + ranks, all);
    }

    /// <summary>
    /// Returns the warp radix sort of keys with the given number of bits.
    /// </summary>
    private static MethodInfo GetWarpRadixSortKernel(int bits) =>
        bits switch
        {
            8 => GetKernel(nameof(NativeWarpKernels.WarpRadixSortDescendingUInt8)),
            16 => GetKernel(nameof(NativeWarpKernels.WarpRadixSortInt16)),
            64 => GetKernel(nameof(NativeWarpKernels.WarpRadixSortInt64)),
            _ => typeof(RadixSortKernels).GetMethod(
                nameof(RadixSortKernels.WarpRadixSortAscendingInt32Kernel))!,
        };

    /// <summary>
    /// Returns a kernel of <see cref="NativeWarpKernels"/>.
    /// </summary>
    private static MethodInfo GetKernel(string name) =>
        typeof(NativeWarpKernels).GetMethod(name)!;

    /// <summary>
    /// Generates the source of a kernel of <see cref="NativeWarpKernels"/>.
    /// </summary>
    private static string GenerateSource(BackendType backend, string kernel) =>
        GenerateSource(GetKernel(kernel), backend);

    /// <summary>
    /// Generates the source of the given kernel.
    /// </summary>
    private static string GenerateSource(MethodInfo kernel, BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        return AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, backend)).SourceCode;
    }

    /// <summary>
    /// Generates the source of a kernel of <see cref="NativeWarpKernels"/> with
    /// the given backend.
    /// </summary>
    private static string GenerateSource(Backend backendInstance, string kernel)
    {
        using var helper = new CompilationHelper(backendInstance.BackendType);
        return AssertionRecorder.Run(
            () => helper.GenerateBackendCode(GetKernel(kernel), backendInstance))
            .SourceCode;
    }
}

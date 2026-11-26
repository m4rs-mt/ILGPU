// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System.Text.RegularExpressions;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks of generated CUDA C++ source for constructs nvcc only warns about,
/// which the tests would otherwise never see.
/// </summary>
public sealed class CudaSourceTests
{
    /// <summary>
    /// There is no abs overload for signed char and short: <c>abs(x)</c>
    /// promotes them to int, so the Abs of a minimum value is 128 or 32768
    /// when it is widened or compared. The result is cast to the small type,
    /// so that the Abs of a minimum value wraps around to the minimum value.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void SmallIntAbs_IsCastToTheSmallType(BackendType backend)
    {
        var kernel = typeof(UnaryIntOpKernels)
            .GetMethod(nameof(UnaryIntOpKernels.SmallIntAbsWidenedKernel))!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;

        Assert.Matches(@"= \(long long\)\(signed char\)abs\(\w+\);", source);
        Assert.Matches(@"= \(long long\)\(short\)abs\(\w+\);", source);
        Assert.Matches(@"\(int\)\(signed char\)abs\(\w+\) < 0", source);
        Assert.Matches(@"\(int\)\(short\)abs\(\w+\) < 0", source);
        Assert.Matches(@"= \(int\)\(signed char\)abs\(\w+\);", source);
        Assert.Matches(@"= \(int\)\(short\)abs\(\w+\);", source);
        Assert.DoesNotMatch(@"(?<!\((signed char|short)\))\babs\(", source);
    }

    /// <summary>
    /// CUDA C++ pointer types carry no address space: <c>__shared__</c> in a
    /// cast type is an attribute that does not apply there (nvcc warning
    /// 1835-D), so casts into shared memory use plain pointer types.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void SharedPointerCasts_HaveNoStorageKeywords(BackendType backend)
    {
        var kernel = typeof(SharedMemoryKernels)
            .GetMethod(nameof(SharedMemoryKernels.SharedFieldCastKernel))!;
        using var helper = new CompilationHelper(backend);
        var source = helper.GenerateBackendCode(kernel, backend).SourceCode;

        Assert.Contains("__shared__", source);
        Assert.DoesNotContain("(__shared__", source);
        Assert.DoesNotContain("__shared__ float*", source);
        Assert.DoesNotContain("__shared__ int*", source);
    }

    /// <summary>
    /// Warp-level shuffles pass a participation mask derived from the block
    /// size, never <c>__activemask()</c>: it reports the lanes that happen to be
    /// converged, which independent thread scheduling does not guarantee to be
    /// the lanes of the warp.
    /// </summary>
    [Theory]
    [InlineData(
        typeof(WarpReduceKernels),
        nameof(WarpReduceKernels.WarpExclusiveScanAddKernel))]
    [InlineData(
        typeof(WarpReduceKernels),
        nameof(WarpReduceKernels.WarpInclusiveScanAddKernel))]
    public void WarpShuffles_UseTheBlockWarpMask(System.Type type, string name)
    {
        var source = GenerateSource(type, name);

        var shuffles = Regex.Matches(source, @"__shfl\w*_sync\(([^,]*),");
        Assert.NotEmpty(shuffles);
        foreach (Match shuffle in shuffles)
            Assert.Equal("ilgpu_warp_mask()", shuffle.Groups[1].Value);
        Assert.DoesNotContain("__activemask", source);
    }

    /// <summary>
    /// Warp-level predicate barriers (ballot, all, any) use the same mask.
    /// </summary>
    [Fact]
    public void WarpPredicateBarriers_UseTheBlockWarpMask()
    {
        var source = GenerateSource(
            typeof(GroupKernels),
            nameof(GroupKernels.PredicateBarrierKernel));

        Assert.Contains("__ballot_sync(ilgpu_warp_mask(),", source);
        Assert.Contains("__all_sync(ilgpu_warp_mask(),", source);
        Assert.Contains("__any_sync(ilgpu_warp_mask(),", source);
        Assert.DoesNotContain("__activemask", source);
    }

    /// <summary>
    /// The warp mask follows from the launched block size: all lanes of full
    /// warps and the leading lanes of a partial last warp.
    /// </summary>
    [Fact]
    public void WarpMask_IsDerivedFromTheBlockSize()
    {
        var source = GenerateSource(
            typeof(WarpReduceKernels),
            nameof(WarpReduceKernels.WarpAllReduceAddKernel));

        var function = Regex.Match(
            source,
            @"static __device__ __forceinline__ unsigned int ilgpu_warp_mask\(\)\s*" +
            @"\{(?<body>[^}]*)\}");
        Assert.True(function.Success, "Warp mask function not found in:\n" + source);
        var body = function.Groups["body"].Value;
        Assert.Contains("blockDim.x * blockDim.y * blockDim.z", body);
        Assert.Contains("0xffffffffu", body);
        Assert.Contains("0xffffffffu >> (32u - lanes)", body);
    }

    private static string GenerateSource(System.Type type, string name)
    {
        var kernel = type.GetMethod(name)!;
        using var helper = new CompilationHelper(BackendType.Cuda);
        return helper.GenerateBackendCode(kernel, BackendType.Cuda).SourceCode;
    }

    /// <summary>
    /// Byte and ushort values are stored in signed variables, and CUDA has no
    /// min/max overloads for them: <c>min(a, b)</c> promotes both to int with
    /// their sign extended, so a byte 200 (stored as -56) compares as less than
    /// 10. Both operands of min and max are cast to the unsigned type, whose
    /// promotion to int is zero-extending.
    /// </summary>
    [Fact]
    public void SmallUnsignedMinMax_CastsOperandsToUnsigned()
    {
        var kernel = typeof(BinaryIntOpKernels)
            .GetMethod(nameof(BinaryIntOpKernels.SmallUnsignedMinMaxKernel))!;
        using var helper = new CompilationHelper(BackendType.Cuda);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, BackendType.Cuda)).SourceCode;

        Assert.Matches(
            @"\bmin\(\(unsigned char\)\(tmp_\d+\), \(unsigned char\)\(tmp_\d+\)\)",
            source);
        Assert.Matches(
            @"\bmax\(\(unsigned short\)\(tmp_\d+\), \(unsigned short\)\(tmp_\d+\)\)",
            source);
        Assert.Contains("(unsigned char)(-56)", source);
        Assert.Contains("(unsigned short)(-25536)", source);
        Assert.DoesNotMatch(@"\b(min|max)\((?!\(unsigned (char|short)\)\()", source);
        Assert.DoesNotMatch(
            @"\b(min|max)\(\(unsigned (char|short)\)\([^()]*\), (-?\d+|tmp_\d+)\)",
            source);
    }

    /// <summary>
    /// The min and max of byte and ushort values are int values from 0 to 255 or
    /// 65535, while the backend stores these types in signed variables. The
    /// results are cast back to these types, so that a conversion to sbyte or
    /// short extends their sign: (sbyte)Math.Max(10, 200) is -56, not 200.
    /// </summary>
    [Fact]
    public void SmallUnsignedMinMax_IsCastToTheStorageType()
    {
        var kernel = typeof(BinaryIntOpKernels)
            .GetMethod(nameof(BinaryIntOpKernels.SmallUnsignedMinMaxSignedKernel))!;
        using var helper = new CompilationHelper(BackendType.Cuda);
        var source = AssertionRecorder.Run(
            () => helper.GenerateBackendCode(kernel, BackendType.Cuda)).SourceCode;

        Assert.Equal(
            2,
            Regex.Matches(
                source,
                @"\(signed char\)(min|max)\(\(unsigned char\)\(tmp_\d+\), " +
                @"\(unsigned char\)\(tmp_\d+\)\)").Count);
        Assert.Equal(
            2,
            Regex.Matches(
                source,
                @"\(short\)(min|max)\(\(unsigned short\)\(tmp_\d+\), " +
                @"\(unsigned short\)\(tmp_\d+\)\)").Count);
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: HalfNativeIntConversionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests the conversions of System.Half to and from the native integers nint and
/// nuint, and from 64-bit integers, on the source of all backends.
/// </summary>
public sealed class HalfNativeIntConversionTests
{
    // Defined here, outside Kernels/, so that the kernel registry and the IR
    // snapshot tests do not pick them up.
    private static class ConversionKernels
    {
        public static void HalfToNInt(
            Index1D index,
            ArrayView1D<Half, Stride1D.Dense> data,
            ArrayView1D<long, Stride1D.Dense> output) =>
            output[index] = (long)(nint)data[index];

        public static void HalfToNUInt(
            Index1D index,
            ArrayView1D<Half, Stride1D.Dense> data,
            ArrayView1D<long, Stride1D.Dense> output) =>
            output[index] = (long)(nuint)data[index];

        public static void NIntToHalf(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            ArrayView1D<Half, Stride1D.Dense> output) =>
            output[index] = (Half)(nint)data[index];

        public static void NUIntToHalf(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            ArrayView1D<Half, Stride1D.Dense> output) =>
            output[index] = (Half)(nuint)data[index];

        public static void FloatToNInt(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data,
            ArrayView1D<long, Stride1D.Dense> output) =>
            output[index] = (long)(nint)data[index];

        public static void FloatToNUInt(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data,
            ArrayView1D<long, Stride1D.Dense> output) =>
            output[index] = (long)(nuint)data[index];

        public static void DoubleToNInt(
            Index1D index,
            ArrayView1D<double, Stride1D.Dense> data,
            ArrayView1D<long, Stride1D.Dense> output) =>
            output[index] = (long)(nint)data[index];

        public static void DoubleToNUInt(
            Index1D index,
            ArrayView1D<double, Stride1D.Dense> data,
            ArrayView1D<long, Stride1D.Dense> output) =>
            output[index] = (long)(nuint)data[index];

        public static void GenericNative(
            Index1D index,
            ArrayView1D<Half, Stride1D.Dense> data,
            ArrayView1D<long, Stride1D.Dense> output) =>
            output[index] = Half.ConvertToInteger<nint>(data[index]) +
                (long)nuint.CreateSaturating(data[index]) +
                (long)Half.CreateChecked((nint)index);

        public static void LongToHalf(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            ArrayView1D<Half, Stride1D.Dense> output) =>
            output[index] = (Half)data[index];

        public static void ULongToHalf(
            Index1D index,
            ArrayView1D<ulong, Stride1D.Dense> data,
            ArrayView1D<Half, Stride1D.Dense> output) =>
            output[index] = (Half)data[index];
    }

    private static MethodInfo GetKernel(string name) =>
        typeof(ConversionKernels).GetMethod(
            name,
            BindingFlags.Public | BindingFlags.Static)!;

    /// <summary>
    /// The native integers are pointers in the IR: the conversions between Half
    /// and nint or nuint compile on all backends.
    /// </summary>
    [Theory]
    [InlineData(nameof(ConversionKernels.HalfToNInt))]
    [InlineData(nameof(ConversionKernels.HalfToNUInt))]
    [InlineData(nameof(ConversionKernels.NIntToHalf))]
    [InlineData(nameof(ConversionKernels.NUIntToHalf))]
    [InlineData(nameof(ConversionKernels.GenericNative))]
    [InlineData(nameof(ConversionKernels.FloatToNInt))]
    [InlineData(nameof(ConversionKernels.FloatToNUInt))]
    [InlineData(nameof(ConversionKernels.DoubleToNInt))]
    [InlineData(nameof(ConversionKernels.DoubleToNUInt))]
    public void NativeIntConversions_CompileOnAllBackends(string kernelName)
    {
        foreach (var backend in Enum.GetValues<BackendType>())
        {
            // Metal has no double precision
            if (backend == BackendType.Metal && kernelName.StartsWith(
                "Double",
                StringComparison.Ordinal))
            {
                continue;
            }
            using var helper = new CompilationHelper(backend);
            var result = helper.GenerateBackendCode(GetKernel(kernelName), backend);
            Assert.False(string.IsNullOrEmpty(result.SourceCode), backend.ToString());
        }
    }

    /// <summary>
    /// 64-bit integers convert to half precision through single precision on the
    /// GPU backends, as the Metal compiler rounds them to half precision wrongly:
    /// 65519 became infinity instead of 65504.
    /// </summary>
    [Theory]
    [InlineData(nameof(ConversionKernels.LongToHalf))]
    [InlineData(nameof(ConversionKernels.ULongToHalf))]
    [InlineData(nameof(ConversionKernels.NIntToHalf))]
    public void LongToHalf_ConvertsThroughSingle(string kernelName)
    {
        foreach (var backend in new[]
        {
            BackendType.Metal,
            BackendType.Cuda,
            BackendType.ROCm,
            BackendType.OpenCL,
        })
        {
            using var helper = new CompilationHelper(backend);
            var source = helper.GenerateBackendCode(
                GetKernel(kernelName),
                backend).SourceCode;
            Assert.Matches(@"\((half|__half)\)\(?\(float\)", source);
        }
    }
}

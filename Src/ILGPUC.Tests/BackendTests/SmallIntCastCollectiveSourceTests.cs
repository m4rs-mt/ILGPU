// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: SmallIntCastCollectiveSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Backends.OpenCL;
using ILGPUC.Compilers;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that warp and group reductions and scans over byte, sbyte, short and
/// ushort values whose operation is written as C# narrows it, such as
/// <c>(a, b) => (byte)(a * b)</c>, generate code that the native compiler of every
/// backend accepts, including the generic OpenCL target, which lowers products and
/// bitwise operations to loops.
/// </summary>
public sealed class SmallIntCastCollectiveSourceTests
{
    /// <summary>
    /// Kernels compiled directly via <see cref="CompilationHelper"/>. This class
    /// is intentionally outside the <c>ILGPUC.Tests.Kernels</c> namespace so
    /// <see cref="KernelRegistry"/> does not enroll it in the backend test
    /// matrix.
    /// </summary>
    private static class SmallIntKernels
    {
        public static void WarpReduceMulByte(
            Index1D index, ArrayView1D<byte, Stride1D.Dense> data) =>
            data[index] = Warp.Reduce(data[index], (a, b) => (byte)(a * b));

        public static void WarpAllReduceAddSByte(
            Index1D index, ArrayView1D<sbyte, Stride1D.Dense> data) =>
            data[index] = Warp.AllReduce(data[index], (a, b) => (sbyte)(a + b));

        public static void WarpInclusiveScanXorShort(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = Warp.InclusiveScan(data[index], (a, b) => (short)(a ^ b));

        public static void WarpExclusiveScanMulUShort(
            Index1D index, ArrayView1D<ushort, Stride1D.Dense> data) =>
            data[index] = Warp.ExclusiveScan(
                data[index],
                (ushort)1,
                (a, b) => (ushort)(a * b));

        public static void GroupReduceOrByte(
            Index1D index, ArrayView1D<byte, Stride1D.Dense> data) =>
            data[index] = Group.Reduce(data[index], (byte)0, (a, b) => (byte)(a | b));

        public static void GroupAllReduceMulShort(
            Index1D index, ArrayView1D<short, Stride1D.Dense> data) =>
            data[index] = Group.AllReduce(
                data[index],
                (short)1,
                (a, b) => (short)(a * b));

        public static void GroupInclusiveScanAddUShort(
            Index1D index, ArrayView1D<ushort, Stride1D.Dense> data) =>
            data[index] = Group.InclusiveScan(
                data[index],
                (ushort)0,
                (a, b) => (ushort)(a + b));

        public static void GroupExclusiveScanAndSByte(
            Index1D index, ArrayView1D<sbyte, Stride1D.Dense> data) =>
            data[index] = Group.ExclusiveScan(
                data[index],
                (sbyte)-1,
                (a, b) => (sbyte)(a & b));
    }

    /// <summary>
    /// The targets: every backend with a native compiler, and the generic OpenCL
    /// target, whose sub-group size is unknown at compile time.
    /// </summary>
    private static readonly string[] Targets =
        ["Cuda", "ROCm", "Metal", "OpenCL", "OpenCLGeneric"];

    public static TheoryData<string, string> Kernels()
    {
        var data = new TheoryData<string, string>();
        foreach (var method in typeof(SmallIntKernels)
            .GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            foreach (var target in Targets)
                data.Add(method.Name, target);
        }
        return data;
    }

    private static BackendType GetBackendType(string target) =>
        target == "OpenCLGeneric"
            ? BackendType.OpenCL
            : System.Enum.Parse<BackendType>(target);

    /// <summary>
    /// Generates the code of the given kernel for the given target.
    /// </summary>
    private static CodeGenerationResult Generate(string kernelName, string target)
    {
        var backendType = GetBackendType(target);
        using var helper = new CompilationHelper(backendType);
        var properties = new CompilationProperties();
        var kernel = typeof(SmallIntKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)!;
        Backend backend = target == "OpenCLGeneric"
            ? new OpenCLBackend(2, 0)
            : CompilationHelper.CreateBackend(backendType);
        return AssertionRecorder.Run(() =>
        {
            var module = helper.CompileToModule(kernel, properties);
            module = properties.OptimizationLevel.CreateTransformer().Apply(
                properties,
                helper.TypeManager,
                module);
            return backend.GenerateCode(properties, helper.TypeManager, module);
        });
    }

    /// <summary>
    /// Every backend generates the collective with the operation of its lambda.
    /// </summary>
    [Theory]
    [MemberData(nameof(Kernels))]
    public void SmallIntCastOperation_IsGenerated(string kernelName, string target) =>
        Assert.NotEmpty(Generate(kernelName, target).SourceCode);

    /// <summary>
    /// The native compiler of the target accepts the generated code, which is
    /// ocloc for both OpenCL targets. Skipped where the compiler is not available.
    /// </summary>
    private async Task SmallIntCastOperation_CompilesNatively(
        string kernelName,
        string target)
    {
        var backendType = GetBackendType(target);
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backendType),
            $"The {backendType} compiler is not available yet");
        var result = Generate(kernelName, target);
        var manager = await CompilerManagerFactory.ResolveAsync(
            Availability.MapToTarget(backendType)!.Value);
        var compiled = await CompilationHelper.CreateBackend(backendType)
            .CompileSourceAsync(result, manager, new CompilationProperties());
        Assert.NotNull(compiled);
        Assert.True(compiled.Success, compiled.StdErr);
    }

    [SkippableTheory]
    [MemberData(nameof(KernelsOf), BackendType.Cuda)]
    [Trait("Backend", "Cuda")]
    public Task Cuda_SmallIntCastOperation_CompilesNatively(
        string kernelName,
        string target) =>
        SmallIntCastOperation_CompilesNatively(kernelName, target);

    [SkippableTheory]
    [MemberData(nameof(KernelsOf), BackendType.ROCm)]
    [Trait("Backend", "ROCm")]
    public Task ROCm_SmallIntCastOperation_CompilesNatively(
        string kernelName,
        string target) =>
        SmallIntCastOperation_CompilesNatively(kernelName, target);

    [SkippableTheory]
    [MemberData(nameof(KernelsOf), BackendType.Metal)]
    [Trait("Backend", "Metal")]
    public Task Metal_SmallIntCastOperation_CompilesNatively(
        string kernelName,
        string target) =>
        SmallIntCastOperation_CompilesNatively(kernelName, target);

    [SkippableTheory]
    [MemberData(nameof(KernelsOf), BackendType.OpenCL)]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_SmallIntCastOperation_CompilesNatively(
        string kernelName,
        string target) =>
        SmallIntCastOperation_CompilesNatively(kernelName, target);

    public static IEnumerable<object?[]> KernelsOf(BackendType backend) =>
        BackendRows.Select(Kernels(), row => GetBackendType((string)row[1]!) == backend);
}

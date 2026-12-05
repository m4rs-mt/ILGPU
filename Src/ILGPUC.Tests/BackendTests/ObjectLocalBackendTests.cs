// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ObjectLocalBackendTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Boxes stored in <see cref="object"/> locals (<c>object o = x</c>), which the C#
/// compiler keeps in Debug builds, such as the build of this test project, and for
/// locals that are used several times. The locals hold the box references as they
/// are, as the IL stack does in Release builds.
/// </summary>
public sealed class ObjectLocalBackendTests
{
    /// <summary>
    /// Helpers that store boxes in object locals.
    /// </summary>
    private static class Helpers
    {
        public static int NullTests<T>(T value)
        {
            object o = value!;
            int bits = 0;
            if (o == null)
                bits |= 1;
            if (o != null)
                bits |= 2;
            return bits;
        }

        public static int Unbox(int value)
        {
            object o = value;
            return (int)o + 1;
        }

        public static int IsInt<T>(T value)
        {
            object o = value!;
            return o is int i ? i : -1;
        }

        public static int IsIntOfMerged(int value, int flag)
        {
            object o = flag != 0 ? value : null!;
            return o is int i ? i : -1;
        }
    }

    /// <summary>
    /// Kernels that call the helpers.
    /// </summary>
    private static class Kernels
    {
        public static void NullTestKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> flags,
            ArrayView1D<int, Stride1D.Dense> output)
        {
            int flag = flags[index];
            int? value = flag != 0 ? flag : null;
            output[index] = Helpers.NullTests(flag) + Helpers.NullTests(value) * 4;
        }

        public static void UnboxKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> flags,
            ArrayView1D<int, Stride1D.Dense> output)
        {
            int flag = flags[index];
            output[index] = Helpers.Unbox(flag) + Helpers.IsInt(flag) +
                Helpers.IsInt((long)flag);
        }

        public static void MergedTypeTestKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> flags,
            ArrayView1D<int, Stride1D.Dense> output)
        {
            int flag = flags[index];
            output[index] = Helpers.IsIntOfMerged(flag, flag);
        }
    }

    private static readonly string[] KernelNames =
    [
        nameof(Kernels.NullTestKernel),
        nameof(Kernels.UnboxKernel),
    ];

    /// <summary>
    /// Creates a static method that stores the box of an int, or of an int?
    /// that has a value if the argument is not 0, in an object local and tests
    /// the local against null. The method has the object local whatever the
    /// configuration of this test project is, as it is not compiled by C#.
    /// </summary>
    private static MethodInfo CreateNullTestMethod(bool nullable)
    {
        var type = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("ObjectLocalNullTests"),
            AssemblyBuilderAccess.RunAndCollect)
            .DefineDynamicModule("ObjectLocalNullTests")
            .DefineType("Methods", TypeAttributes.Public);
        var method = type.DefineMethod(
            "Method",
            MethodAttributes.Public | MethodAttributes.Static,
            typeof(int),
            [typeof(int)]);
        var il = method.GetILGenerator();
        var objectLocal = il.DeclareLocal(typeof(object));
        if (nullable)
        {
            var value = il.DeclareLocal(typeof(int?));
            var hasValue = il.DefineLabel();
            var box = il.DefineLabel();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Brtrue, hasValue);
            il.Emit(OpCodes.Ldloca, value);
            il.Emit(OpCodes.Initobj, typeof(int?));
            il.Emit(OpCodes.Br, box);
            il.MarkLabel(hasValue);
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Newobj, typeof(int?).GetConstructor([typeof(int)])!);
            il.Emit(OpCodes.Stloc, value);
            il.MarkLabel(box);
            il.Emit(OpCodes.Ldloc, value);
            il.Emit(OpCodes.Box, typeof(int?));
        }
        else
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Box, typeof(int));
        }
        il.Emit(OpCodes.Stloc, objectLocal);

        // (o != null ? 1 : 0) + (o == null ? 2 : 0)
        il.Emit(OpCodes.Ldloc, objectLocal);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Cgt_Un);
        il.Emit(OpCodes.Ldloc, objectLocal);
        il.Emit(OpCodes.Ldnull);
        il.Emit(OpCodes.Ceq);
        il.Emit(OpCodes.Ldc_I4_2);
        il.Emit(OpCodes.Mul);
        il.Emit(OpCodes.Add);
        il.Emit(OpCodes.Ret);
        return type.CreateType().GetMethod(method.Name)!;
    }

    public static TheoryData<BackendType, bool> NullTestCases()
    {
        var data = new TheoryData<BackendType, bool>();
        foreach (var backend in Enum.GetValues<BackendType>())
        {
            data.Add(backend, false);
            data.Add(backend, true);
        }
        return data;
    }

    /// <summary>
    /// The null tests of a boxed value in an object local are folded, and those of
    /// a boxed Nullable value test its hasValue field, as for boxes on the IL
    /// stack: the method compiles for every backend, and no local copy remains
    /// whose address they would compare with null.
    /// </summary>
    [Theory]
    [MemberData(nameof(NullTestCases))]
    public void NullTests_FoldWithObjectLocals(BackendType backend, bool nullable)
    {
        var method = CreateNullTestMethod(nullable);
        Assert.Contains(
            method.GetMethodBody()!.LocalVariables,
            local => local.LocalType == typeof(object));

        var properties = new CompilationProperties
        {
            OptimizationLevel = OptimizationLevel.O2,
        };
        using var compilation = new CompilationHelper(backend);
        var result = compilation.GenerateBackendCode(method, backend, properties);
        Assert.NotEmpty(result.SourceCode);

        var ir = compilation.GetNormalizedIR(
            method,
            IRDumpPoint.AfterGlobalOpt,
            properties);

        Assert.False(ir.Contains("alloca", StringComparison.Ordinal), ir);
    }

    /// <summary>
    /// A type test of a box that control flow merges with null, whose type is not
    /// known at compile time, is not supported, which is pinned here.
    /// </summary>
    [Fact]
    public void TypeTest_OfMergedBoxIsNotSupported()
    {
        var kernel = typeof(Kernels).GetMethod(nameof(Kernels.MergedTypeTestKernel))!;
        using var compilation = new CompilationHelper(BackendType.CPU);
        var exception = Assert.ThrowsAny<Exception>(
            () => compilation.GenerateBackendCode(kernel, BackendType.CPU));
        var notSupported = Assert.IsType<NotSupportedException>(
            exception is InternalCompilerException
                ? exception.InnerException
                : exception);
        Assert.Contains("Type tests", notSupported.Message, StringComparison.Ordinal);
    }

    public static TheoryData<BackendType, OptimizationLevel, string> KernelCases()
    {
        var data = new TheoryData<BackendType, OptimizationLevel, string>();
        var backends = new[]
        {
            BackendType.Metal,
            BackendType.Cuda,
            BackendType.ROCm,
            BackendType.OpenCL,
        };
        foreach (var backend in backends)
        {
            foreach (var level in new[] { OptimizationLevel.O0, OptimizationLevel.O2 })
            {
                foreach (var name in KernelNames)
                    data.Add(backend, level, name);
            }
        }
        return data;
    }

    private async Task ObjectLocals_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName)
    {
        Skip.IfNot(
            await Availability.IsCompilerAvailableAsync(backend),
            $"Native compiler for {backend} is not available");

        using var helper = new CompilationHelper(backend);
        var result = await helper.CompileToNativeAsync(
            typeof(Kernels).GetMethod(kernelName)!,
            backend,
            new CompilationProperties { OptimizationLevel = level });

        Assert.NotNull(result);
        Assert.True(
            result!.Success,
            $"Native compilation failed: {result.StdErr}");
    }

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.Metal)]
    [Trait("Backend", "Metal")]
    public Task Metal_ObjectLocals_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName) =>
        ObjectLocals_CompileNatively(backend, level, kernelName);

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.Cuda)]
    [Trait("Backend", "Cuda")]
    public Task Cuda_ObjectLocals_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName) =>
        ObjectLocals_CompileNatively(backend, level, kernelName);

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.ROCm)]
    [Trait("Backend", "ROCm")]
    public Task ROCm_ObjectLocals_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName) =>
        ObjectLocals_CompileNatively(backend, level, kernelName);

    [SkippableTheory]
    [MemberData(nameof(KernelCasesOf), BackendType.OpenCL)]
    [Trait("Backend", "OpenCL")]
    public Task OpenCL_ObjectLocals_CompileNatively(
        BackendType backend,
        OptimizationLevel level,
        string kernelName) =>
        ObjectLocals_CompileNatively(backend, level, kernelName);

    public static IEnumerable<object?[]> KernelCasesOf(BackendType backend) =>
        BackendRows.Select(KernelCases(), backend);
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: TypeTestRegressionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Frontend;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Regression tests for type tests on boxed value types: folded results must match
/// .NET, and what .NET rejects at run time must not compile silently.
/// </summary>
public sealed class TypeTestRegressionTests
{
    /// <summary>
    /// Enumerations with different underlying types, and a structure that
    /// implements no interface.
    /// </summary>
    private enum IntEnum { A = 1 }

    private enum OtherIntEnum { B = 2 }

    private enum ByteEnum : byte { C = 3 }

    private struct Plain
    {
        public int Value { get; set; }
    }

    /// <summary>
    /// Helpers evaluated against their run-time results.
    /// </summary>
    private static class Helpers
    {
        public static bool IsComparableBoxed<T>() => default(T) is IComparable;

        public static bool IsNullableInt<T>() => default(T) is int?;

        public static int UnboxAsInt<T>()
            where T : struct
        {
            object value = default(T);
            return (int)value;
        }

        public static bool IsFloatBoxed<T>() => default(T) is float;

        public static bool SameBox<T>(int x)
        {
            object a = x;
            object b = a;
            return a == b;
        }

        public static bool DistinctBox<T>(int x)
        {
            object a = x;
            object b = x;
            return a == b;
        }

        public static int DefaultLocal<T>()
            where T : struct
        {
            T value = default;
            return value is int i ? i : 7;
        }
    }

    /// <summary>
    /// Kernels that must fold, compile or fail with a named error.
    /// </summary>
    private static class Kernels
    {
        public static void IsComparable<T>(
            Index1D index,
            ArrayView1D<T, Stride1D.Dense> x,
            ArrayView1D<int, Stride1D.Dense> data)
            where T : unmanaged
        {
            data[index] = x[index] is IComparable ? 11 : 22;
        }

        public static void NullableHelper<T>(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
            where T : unmanaged
        {
            data[index] = Helpers.IsNullableInt<T>() ? 11 : 22;
        }

        public static void IsOnNullableBox(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> x,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            // The boxed Nullable<int> may be null: its type cannot be folded
            int? nullable = x[index] > 0 ? x[index] : null;
            data[index] = (object?)nullable is int ? 11 : 22;
        }

        public static void BoxedHelperGuard<T>(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
            where T : unmanaged
        {
            if (Helpers.IsFloatBoxed<T>())
                data[index] = 1;
            else
                throw new NotSupportedException();
        }

        public static void TwoBoxes<T>(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data,
            ArrayView1D<T, Stride1D.Dense> x)
            where T : unmanaged
        {
            data[index] = (object)x[index] == (object)x[index] ? 11 : 22;
        }

        public static void AsNullable<T>(
            Index1D index,
            ArrayView1D<T, Stride1D.Dense> x,
            ArrayView1D<int, Stride1D.Dense> data)
            where T : unmanaged
        {
            data[index] = (x[index] as int?).GetValueOrDefault(-1);
        }

        public static void UnboxToNullable<T>(
            Index1D index,
            ArrayView1D<T, Stride1D.Dense> x,
            ArrayView1D<int, Stride1D.Dense> data)
            where T : unmanaged
        {
            data[index] = ((int?)(object)x[index]).GetValueOrDefault(-1);
        }

        public static void UnboxMismatch<T>(
            Index1D index,
            ArrayView1D<T, Stride1D.Dense> x,
            ArrayView1D<int, Stride1D.Dense> data)
            where T : unmanaged
        {
            data[index] = (int)(object)x[index];
        }

        public static void UnboxAsOtherEnum<T>(
            Index1D index,
            ArrayView1D<T, Stride1D.Dense> x,
            ArrayView1D<int, Stride1D.Dense> data)
            where T : unmanaged
        {
            data[index] = (int)(OtherIntEnum)(object)x[index];
        }
    }

    private readonly ConcurrentDictionary<
        (MethodBase, string, bool),
        ConstantEvaluationResult> _memo = new();

    /// <summary>
    /// Disassembles a method, or returns null.
    /// </summary>
    private static DisassembledMethod? Disassemble(MethodBase method)
    {
        try
        {
            return Disassembler.TryDisassemble(method);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns a kernel or helper closed over <paramref name="type"/>.
    /// </summary>
    private static MethodInfo Get(Type owner, string name, Type type) =>
        owner.GetMethod(name, BindingFlags.Public | BindingFlags.Static)!
            .MakeGenericMethod(type);

    /// <summary>
    /// Compiles a kernel and returns the messages of the error it fails with.
    /// </summary>
    private static string CompileError(MethodInfo kernel)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var exception = Assert.ThrowsAny<Exception>(() =>
            helper.GenerateBackendCode(kernel, BackendType.CPU));
        var messages = new List<string>();
        for (var current = exception;
             current is not null;
             current = current.InnerException)
        {
            messages.Add(current.Message);
        }
        return string.Join("\n", messages);
    }

    [Theory]
    [InlineData(nameof(Helpers.IsFloatBoxed), typeof(float), new object[0])]
    [InlineData(nameof(Helpers.IsFloatBoxed), typeof(int), new object[0])]
    [InlineData(nameof(Helpers.SameBox), typeof(int), new object[] { 3 })]
    [InlineData(nameof(Helpers.DistinctBox), typeof(int), new object[] { 3 })]
    [InlineData(nameof(Helpers.DefaultLocal), typeof(int), new object[0])]
    [InlineData(nameof(Helpers.DefaultLocal), typeof(float), new object[0])]
    [InlineData(nameof(Helpers.IsComparableBoxed), typeof(int), new object[0])]
    [InlineData(nameof(Helpers.IsComparableBoxed), typeof(Plain), new object[0])]
    [InlineData(nameof(Helpers.UnboxAsInt), typeof(int), new object[0])]
    [InlineData(nameof(Helpers.UnboxAsInt), typeof(IntEnum), new object[0])]
    public void Evaluation_MatchesRuntime(string name, Type type, object[] arguments)
    {
        var method = Get(typeof(Helpers), name, type);
        var evaluator = new ConstantEvaluator(_memo, Disassemble, 100_000, true);

        var result = evaluator.Evaluate(method, (object?[])arguments.Clone());

        // Not evaluable is fine for the box identity helpers; a constant must
        // be the run-time answer
        bool mustBeConstant = name is nameof(Helpers.IsFloatBoxed) or
            nameof(Helpers.DefaultLocal) or nameof(Helpers.IsComparableBoxed) or
            nameof(Helpers.SameBox) or nameof(Helpers.DistinctBox) ||
            name == nameof(Helpers.UnboxAsInt) && type == typeof(int);
        if (result.IsConstant || mustBeConstant)
        {
            Assert.True(result.IsConstant, result.Reason);
            Assert.Equal(method.Invoke(null, arguments), result.Value);
        }
    }

    [Fact]
    public void BoxedHelperGuard_FoldsAndCompiles()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = Get(
            typeof(Kernels),
            nameof(Kernels.BoxedHelperGuard),
            typeof(float));

        var code = helper.GenerateBackendCode(kernel, BackendType.CPU);

        Assert.False(string.IsNullOrEmpty(code.SourceCode));
    }

    [Fact]
    public void DistinctBoxes_AreNotEqual()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = Get(typeof(Kernels), nameof(Kernels.TwoBoxes), typeof(int));

        var ir = helper.GetNormalizedIR(kernel, IRDumpPoint.AfterFrontend);

        Assert.Contains("store i32 22", ir, StringComparison.Ordinal);
        Assert.DoesNotContain("store i32 11", ir, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(float))]
    public void NullableTargets_AreRejected(Type type) =>
        Assert.Contains(
            "Int32",
            CompileError(Get(typeof(Kernels), nameof(Kernels.AsNullable), type)),
            StringComparison.Ordinal);

    /// <summary>
    /// Unboxing to a Nullable has an error message of its own: it is not a type
    /// test.
    /// </summary>
    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(float))]
    public void UnboxToNullable_IsRejectedWithItsOwnMessage(Type type)
    {
        var text = CompileError(
            Get(typeof(Kernels), nameof(Kernels.UnboxToNullable), type));

        Assert.Contains("Unboxing to", text, StringComparison.Ordinal);
        Assert.Contains("Nullable<Int32>", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Type tests", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MismatchedUnbox_IsAnInvalidCast()
    {
        var text = CompileError(
            Get(typeof(Kernels), nameof(Kernels.UnboxMismatch), typeof(float)));

        Assert.Contains("'InvalidCastException'", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MatchingUnbox_Compiles()
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = Get(typeof(Kernels), nameof(Kernels.UnboxMismatch), typeof(int));

        var code = helper.GenerateBackendCode(kernel, BackendType.CPU);

        Assert.False(string.IsNullOrEmpty(code.SourceCode));
    }

    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(float))]
    public void Evaluation_NullableTarget_IsNotConstant(Type type)
    {
        // .NET answers true for a boxed int tested against int?, which
        // IsAssignableFrom does not: the evaluator must not fold the test
        var method = Get(typeof(Helpers), nameof(Helpers.IsNullableInt), type);
        var evaluator = new ConstantEvaluator(_memo, Disassemble, 100_000, true);

        var result = evaluator.Evaluate(method, []);

        Assert.False(result.IsConstant, "Folded to " + result.Value);
    }

    [Theory]
    [InlineData(typeof(int))]
    [InlineData(typeof(float))]
    public void NullableTargetInHelper_IsRejected(Type type)
    {
        var text = CompileError(
            Get(typeof(Kernels), nameof(Kernels.NullableHelper), type));

        Assert.Contains("Type tests", text, StringComparison.Ordinal);
        Assert.Contains("Nullable<Int32>", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(int), "store i32 11", "store i32 22")]
    [InlineData(typeof(Plain), "store i32 22", "store i32 11")]
    public void InterfaceTypeTest_Folds(Type type, string expected, string absent)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = Get(typeof(Kernels), nameof(Kernels.IsComparable), type);

        var ir = helper.GetNormalizedIR(kernel, IRDumpPoint.AfterFrontend);

        Assert.Contains(expected, ir, StringComparison.Ordinal);
        Assert.DoesNotContain(absent, ir, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(typeof(IntEnum))]
    [InlineData(typeof(OtherIntEnum))]
    public void EnumUnboxedAsUnderlyingType_Compiles(Type type)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = Get(typeof(Kernels), nameof(Kernels.UnboxMismatch), type);

        var code = helper.GenerateBackendCode(kernel, BackendType.CPU);

        Assert.False(string.IsNullOrEmpty(code.SourceCode));
    }

    [Theory]
    [InlineData(typeof(IntEnum))]
    [InlineData(typeof(OtherIntEnum))]
    public void EnumUnboxedAsEnumWithSameUnderlyingType_Compiles(Type type)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var kernel = Get(typeof(Kernels), nameof(Kernels.UnboxAsOtherEnum), type);

        var code = helper.GenerateBackendCode(kernel, BackendType.CPU);

        Assert.False(string.IsNullOrEmpty(code.SourceCode));
    }

    [Fact]
    public void EnumUnboxedAsEnumWithOtherUnderlyingType_IsAnInvalidCast()
    {
        var text = CompileError(
            Get(typeof(Kernels), nameof(Kernels.UnboxAsOtherEnum), typeof(ByteEnum)));

        Assert.Contains("'InvalidCastException'", text, StringComparison.Ordinal);
    }

    [Fact]
    public void EnumUnboxedAsOtherUnderlyingType_IsAnInvalidCast()
    {
        var text = CompileError(
            Get(typeof(Kernels), nameof(Kernels.UnboxMismatch), typeof(ByteEnum)));

        Assert.Contains("'InvalidCastException'", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TypeTestOnUnfoldableReference_IsRejected()
    {
        var text = CompileError(
            typeof(Kernels).GetMethod(
                nameof(Kernels.IsOnNullableBox),
                BindingFlags.Public | BindingFlags.Static)!);

        Assert.Contains("Type tests", text, StringComparison.Ordinal);
        Assert.Contains("Int32", text, StringComparison.Ordinal);
    }
}

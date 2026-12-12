// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: NullableBoxCompareTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Tests.Framework;
using System;
using System.Reflection;
using System.Reflection.Emit;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Comparisons of boxed <see cref="Nullable{T}"/> values with null in IL code,
/// which C# does not emit for ordered comparisons of references: with the
/// reference on either side, and negated as the compiler emits &lt;=, &gt;= and
/// !=. A boxed value without a value is null, any other box is a reference above
/// null, so the comparisons fold to constants that follow the unsigned comparison
/// of the addresses.
/// </summary>
public sealed class NullableBoxCompareTests
{
    /// <summary>
    /// The comparison instructions that IL has for references.
    /// </summary>
    public enum Compare
    {
        Equal,
        GreaterThanUnsigned,
        LessThanUnsigned,
    }

    /// <summary>
    /// Creates a static method that returns the result of comparing a boxed
    /// int? with null, as an int.
    /// </summary>
    private static MethodInfo CreateMethod(
        bool hasValue,
        Compare compare,
        bool nullOnTheLeft,
        bool negate)
    {
        var type = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("NullableBoxCompare"),
            AssemblyBuilderAccess.RunAndCollect)
            .DefineDynamicModule("NullableBoxCompare")
            .DefineType("Methods", TypeAttributes.Public);
        var method = type.DefineMethod(
            "Method",
            MethodAttributes.Public | MethodAttributes.Static,
            typeof(int),
            []);
        var il = method.GetILGenerator();

        void EmitBox()
        {
            if (hasValue)
            {
                il.Emit(OpCodes.Ldc_I4, 5);
                il.Emit(
                    OpCodes.Newobj,
                    typeof(int?).GetConstructor([typeof(int)])!);
            }
            else
            {
                var local = il.DeclareLocal(typeof(int?));
                il.Emit(OpCodes.Ldloca, local);
                il.Emit(OpCodes.Initobj, typeof(int?));
                il.Emit(OpCodes.Ldloc, local);
            }
            il.Emit(OpCodes.Box, typeof(int?));
        }

        if (nullOnTheLeft)
        {
            il.Emit(OpCodes.Ldnull);
            EmitBox();
        }
        else
        {
            EmitBox();
            il.Emit(OpCodes.Ldnull);
        }
        il.Emit(compare switch
        {
            Compare.Equal => OpCodes.Ceq,
            Compare.GreaterThanUnsigned => OpCodes.Cgt_Un,
            _ => OpCodes.Clt_Un,
        });
        if (negate)
        {
            il.Emit(OpCodes.Ldc_I4_0);
            il.Emit(OpCodes.Ceq);
        }
        il.Emit(OpCodes.Ret);
        return type.CreateType().GetMethod(method.Name)!;
    }

    /// <summary>
    /// Returns the result of the comparison, with null as the address 0 and the
    /// box of a value as an address above it.
    /// </summary>
    private static int Evaluate(
        bool hasValue,
        Compare compare,
        bool nullOnTheLeft,
        bool negate)
    {
        uint box = hasValue ? 8U : 0U;
        var (left, right) = nullOnTheLeft ? (0U, box) : (box, 0U);
        bool result = compare switch
        {
            Compare.Equal => left == right,
            Compare.GreaterThanUnsigned => left > right,
            _ => left < right,
        };
        return result != negate ? 1 : 0;
    }

    public static TheoryData<bool, Compare, bool, bool> Cases()
    {
        var data = new TheoryData<bool, Compare, bool, bool>();
        foreach (bool hasValue in new[] { false, true })
        {
            foreach (var compare in Enum.GetValues<Compare>())
            {
                foreach (bool nullOnTheLeft in new[] { false, true })
                {
                    foreach (bool negate in new[] { false, true })
                        data.Add(hasValue, compare, nullOnTheLeft, negate);
                }
            }
        }
        return data;
    }

    /// <summary>
    /// The comparison of a boxed Nullable with null folds to the constant of the
    /// comparison of the addresses.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void BoxCompare_FoldsToTheAddressComparison(
        bool hasValue,
        Compare compare,
        bool nullOnTheLeft,
        bool negate)
    {
        using var helper = new CompilationHelper(BackendType.CPU);
        var ir = helper.GetNormalizedIR(
            CreateMethod(hasValue, compare, nullOnTheLeft, negate),
            IRDumpPoint.AfterGlobalOpt);

        int expected = Evaluate(hasValue, compare, nullOnTheLeft, negate);
        Assert.Contains($"ret i32 {expected}", ir, StringComparison.Ordinal);
    }
}

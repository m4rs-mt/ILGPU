// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: StructureConstantPaddingTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using ILGPUC.Tests.Framework;
using System.Runtime.CompilerServices;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Constants of structures laid out at the offsets of the runtime, such as value
/// tuples, have zeros in their padding fields, whatever bytes the padding of the
/// host value holds.
/// </summary>
public sealed class StructureConstantPaddingTests
{
    /// <summary>
    /// Creates a value tuple whose padding bytes are not zero.
    /// </summary>
    private static (byte, (long, short)) CreateTuple()
    {
        var tuple = default((byte, (long, short)));
        ref byte bytes = ref Unsafe.As<(byte, (long, short)), byte>(ref tuple);
        for (int i = 0; i < Unsafe.SizeOf<(byte, (long, short))>(); ++i)
            Unsafe.Add(ref bytes, i) = 0xAB;
        tuple.Item1 = 1;
        tuple.Item2 = (2, 3);
        return tuple;
    }

    [Fact]
    public void RuntimePadding_IsZero()
    {
        var moduleBuilder = new ModuleBuilder(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());
        var methodBuilder = moduleBuilder.GetOrCreateMethod(new MethodDeclaration(
            MethodHandle.Create("Padding"),
            moduleBuilder.VoidType,
            MethodFlags.None));
        var value = methodBuilder.EntryBuilder.CreateObjectValue(
            Location.Unknown,
            CreateTuple());

        var structure = Assert.IsType<StructureValue>(value);
        var type = structure.StructureType;
        int numPadding = 0;
        for (int i = 0; i < type.NumFields; ++i)
        {
            var field = structure.Values[i];
            if (type.Fields[i] is not PaddingType)
                continue;
            ++numPadding;
            var padding = Assert.IsType<PrimitiveValue>(field);
            Assert.Equal(0L, padding.Int64Value);
        }
        Assert.True(numPadding > 0, "The tuple has no padding fields");
    }
}

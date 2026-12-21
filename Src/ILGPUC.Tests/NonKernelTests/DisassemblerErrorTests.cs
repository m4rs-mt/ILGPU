// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: DisassemblerErrorTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Frontend;
using System;
using System.Reflection;
using System.Reflection.Emit;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that IL that kernels cannot contain is reported by the disassembler with
/// the offset of the instruction: fault clauses, opcodes that do not exist and code
/// that ends within an instruction. The methods are emitted with
/// <see cref="System.Reflection.Emit"/>, since the C# compiler cannot produce them.
/// </summary>
public sealed class DisassemblerErrorTests
{
    private static MethodBuilder DefineMethod(out TypeBuilder type)
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("DisassemblerErrorTests_" + Guid.NewGuid().ToString("N")),
            AssemblyBuilderAccess.RunAndCollect);
        var module = assembly.DefineDynamicModule("Module");
        type = module.DefineType(
            "Methods",
            TypeAttributes.Public | TypeAttributes.Sealed);
        return type.DefineMethod(
            "Probe",
            MethodAttributes.Public | MethodAttributes.Static,
            typeof(void),
            Type.EmptyTypes);
    }

    /// <summary>
    /// Overwrites the code that the given generator has emitted, as the emitter has no
    /// way to write bytes that are no instruction. The length is the number of bytes
    /// of the code to keep.
    /// </summary>
    private static void Patch(ILGenerator il, byte[] code, int length)
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = il.GetType();
        var stream = (byte[])type.GetField("m_ILStream", Flags)!.GetValue(il)!;
        code.CopyTo(stream, 0);
        type.GetField("m_length", Flags)!.SetValue(il, length);
    }

    private static MethodInfo Create(MethodBuilder method, TypeBuilder type)
    {
        var created = type.CreateType();
        return created.GetMethod(method.Name)!;
    }

    /// <summary>
    /// A fault clause is not supported and is reported at the start of its try block.
    /// </summary>
    [Fact]
    public void FaultClause_IsReportedAtTheTryBlock()
    {
        var builder = DefineMethod(out var type);
        var il = builder.GetILGenerator();
        il.BeginExceptionBlock();
        il.Emit(OpCodes.Nop);
        il.BeginFaultBlock();
        il.Emit(OpCodes.Nop);
        il.EndExceptionBlock();
        il.Emit(OpCodes.Ret);
        var method = Create(builder, type);

        var exception = Assert.Throws<DisassemblerException>(
            () => Disassembler.TryDisassemble(method));
        Assert.Equal("Not supported IL instruction of type 'Fault'", exception.Message);
        Assert.Equal(0, exception.ILOffset);
    }

    /// <summary>
    /// An opcode that does not exist is reported at its offset.
    /// </summary>
    [Fact]
    public void UnknownOpCode_IsReportedAtItsOffset()
    {
        var builder = DefineMethod(out var type);
        var il = builder.GetILGenerator();
        il.Emit(OpCodes.Nop);
        il.Emit(OpCodes.Nop);
        il.Emit(OpCodes.Ret);
        // nop, an unassigned opcode, ret
        Patch(il, [0x00, 0x24, 0x2A], 3);
        var method = Create(builder, type);

        var exception = Assert.Throws<DisassemblerException>(
            () => Disassembler.TryDisassemble(method));
        Assert.Contains("Not supported IL instruction", exception.Message);
        Assert.Equal(1, exception.ILOffset);
    }

    /// <summary>
    /// Code that ends within the operand of an instruction is reported.
    /// </summary>
    [Fact]
    public void TruncatedInstruction_IsReported()
    {
        var builder = DefineMethod(out var type);
        var il = builder.GetILGenerator();
        il.Emit(OpCodes.Ldc_I4, 1);
        il.Emit(OpCodes.Ret);
        // ldc.i4 with an operand of two bytes
        Patch(il, [0x20, 0x01, 0x00], 3);
        var method = Create(builder, type);

        var exception = Assert.ThrowsAny<Exception>(
            () => Disassembler.TryDisassemble(method));
        Assert.Contains("ends within an instruction", exception.Message);
    }
}

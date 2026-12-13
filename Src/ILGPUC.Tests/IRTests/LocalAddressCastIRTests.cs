// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LocalAddressCastIRTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.Transformations;
using ILGPUC.Tests.Framework;
using Xunit;
using IRModule = ILGPUC.IR.ModuleValues.Module;

namespace ILGPUC.Tests.IRTests;

/// <summary>
/// Tests the gate of the address space inference that tests whether a module
/// casts an address in local memory to the generic address space. The modules
/// are built by hand.
/// </summary>
public sealed class LocalAddressCastIRTests
{
    /// <summary>
    /// Builds a module with the method <c>int Method(int* pointer)</c>, whose
    /// pointer points into the given address space, and which casts it to the
    /// given address space.
    /// </summary>
    private static IRModule CreateModule(
        MemoryAddressSpace source,
        MemoryAddressSpace target)
    {
        var module = new ModuleBuilder(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());
        var intType = module.GetPrimitiveType(BasicValueType.Int32);
        var declaration = new MethodDeclaration(
            MethodHandle.Create("Method"),
            intType,
            MethodFlags.None);
        var method = module.GetOrCreateMethod(declaration);
        var pointer = method.CreateParameter(
            module.CreatePointerType(intType, source),
            "pointer");
        var entry = method.EntryBuilder;
        var cast = entry.CreateAddressSpaceCast(Location.Unknown, pointer, target);
        var load = entry.CreateLoad(Location.Unknown, cast);
        entry.CreateReturnTermination(load);
        return module.Seal(declaration.Handle);
    }

    [Fact]
    public void LocalToGenericCast_IsFound()
    {
        var module = CreateModule(MemoryAddressSpace.Local, MemoryAddressSpace.Generic);
        Assert.True(InferAddressSpaces.CastsLocalAddressesToGeneric(module));
    }

    [Fact]
    public void GlobalToGenericCast_IsNotFound()
    {
        var module = CreateModule(MemoryAddressSpace.Global, MemoryAddressSpace.Generic);
        Assert.False(InferAddressSpaces.CastsLocalAddressesToGeneric(module));
    }

    [Fact]
    public void SharedToGenericCast_IsNotFound()
    {
        var module = CreateModule(MemoryAddressSpace.Shared, MemoryAddressSpace.Generic);
        Assert.False(InferAddressSpaces.CastsLocalAddressesToGeneric(module));
    }

    [Fact]
    public void GenericToLocalCast_IsNotFound()
    {
        var module = CreateModule(MemoryAddressSpace.Generic, MemoryAddressSpace.Local);
        Assert.False(InferAddressSpaces.CastsLocalAddressesToGeneric(module));
    }
}

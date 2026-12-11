// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PredicateAddressSpaceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPUC.IR;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using ILGPUC.Tests.Framework;
using Xunit;

namespace ILGPUC.Tests.NonKernelTests;

/// <summary>
/// Tests that predicates selecting values whose types differ in address spaces
/// select values of one type: pointers, views and structures holding them are
/// converted to generic address spaces, also if the address spaces differ in
/// the element types of pointers and views.
/// </summary>
public sealed class PredicateAddressSpaceTests
{
    private readonly ModuleBuilder _module;
    private readonly MethodBuilder _method;
    private readonly Parameter _condition;

    public PredicateAddressSpaceTests()
    {
        _module = new ModuleBuilder(
            new CompilationProperties(),
            new Generation(),
            Location.Unknown,
            new TypeInformationManager());
        var declaration = new MethodDeclaration(
            MethodHandle.Create("Select"),
            _module.VoidType,
            MethodFlags.None);
        _method = _module.GetOrCreateMethod(declaration);
        _condition = _method.CreateParameter(
            _module.GetPrimitiveType(BasicValueType.Int1),
            "condition");
    }

    private TypeValue Int => _module.GetPrimitiveType(BasicValueType.Int32);

    private PointerType Pointer(TypeValue element, MemoryAddressSpace space) =>
        _module.CreatePointerType(element, space);

    // Single field structures are unwrapped by the module builder, so that
    // every structure has an additional integer field
    private TypeValue Structure(params TypeValue[] fields)
    {
        var builder = _module.CreateStructureType(fields.Length);
        foreach (var field in fields)
            builder.Add(field);
        return builder.Seal();
    }

    private Predicate Select(TypeValue trueType, TypeValue falseType)
    {
        var location = Location.Unknown;
        var trueValue = _method.CreateParameter(trueType, "a");
        var falseValue = _method.CreateParameter(falseType, "b");
        var result = _method.CreatePredicate(
            location,
            _condition,
            trueValue,
            falseValue);
        var predicate = Assert.IsType<Predicate>(result);
        Assert.Equal(predicate.TrueValue.Type, predicate.FalseValue.Type);
        Assert.Equal(predicate.TrueValue.Type, predicate.Type);
        return predicate;
    }

    [Fact]
    public void PointerFields_AreSelectedAsGenericPointers()
    {
        var local = Pointer(Int, MemoryAddressSpace.Local);
        var global = Pointer(Int, MemoryAddressSpace.Global);
        var predicate = Select(Structure(local, Int), Structure(global, Int));

        var type = Assert.IsType<StructureType>(predicate.Type);
        var field = Assert.IsType<PointerType>(type[0]);
        Assert.Equal(MemoryAddressSpace.Generic, field.AddressSpace);
        Assert.Equal(Int, field.ElementType);
    }

    [Fact]
    public void PointerToPointerFields_AreSelectedWithGenericElements()
    {
        // int(local)** and int(global)** in the same address space
        var local = Pointer(
            Pointer(Int, MemoryAddressSpace.Local),
            MemoryAddressSpace.Local);
        var global = Pointer(
            Pointer(Int, MemoryAddressSpace.Global),
            MemoryAddressSpace.Local);
        var predicate = Select(Structure(local, Int), Structure(global, Int));

        var type = Assert.IsType<StructureType>(predicate.Type);
        var field = Assert.IsType<PointerType>(type[0]);
        Assert.Equal(MemoryAddressSpace.Local, field.AddressSpace);
        var element = Assert.IsType<PointerType>(field.ElementType);
        Assert.Equal(MemoryAddressSpace.Generic, element.AddressSpace);
        Assert.Equal(Int, element.ElementType);
    }

    [Fact]
    public void PointersToStructuresWithPointers_AreSelectedWithGenericFields()
    {
        // Pointers to structures holding pointers into different address spaces
        var local = Pointer(
            Structure(Pointer(Int, MemoryAddressSpace.Local), Int),
            MemoryAddressSpace.Global);
        var global = Pointer(
            Structure(Pointer(Int, MemoryAddressSpace.Global), Int),
            MemoryAddressSpace.Shared);
        var predicate = Select(Structure(local, Int), Structure(global, Int));

        var type = Assert.IsType<StructureType>(predicate.Type);
        var field = Assert.IsType<PointerType>(type[0]);
        Assert.Equal(MemoryAddressSpace.Generic, field.AddressSpace);
        var element = Assert.IsType<StructureType>(field.ElementType);
        var nested = Assert.IsType<PointerType>(element[0]);
        Assert.Equal(MemoryAddressSpace.Generic, nested.AddressSpace);
    }

    [Fact]
    public void ViewsOfPointerFields_AreSelectedWithGenericElements()
    {
        var local = _module.CreateViewType(
            Pointer(Int, MemoryAddressSpace.Local),
            MemoryAddressSpace.Global);
        var global = _module.CreateViewType(
            Pointer(Int, MemoryAddressSpace.Global),
            MemoryAddressSpace.Global);
        var predicate = Select(Structure(local, Int), Structure(global, Int));

        var type = Assert.IsType<StructureType>(predicate.Type);
        var field = Assert.IsType<ViewType>(type[0]);
        Assert.Equal(MemoryAddressSpace.Global, field.AddressSpace);
        var element = Assert.IsType<PointerType>(field.ElementType);
        Assert.Equal(MemoryAddressSpace.Generic, element.AddressSpace);
    }

    [Fact]
    public void ViewFieldsInDifferentSpaces_AreSelectedAsGenericViews()
    {
        var global = _module.CreateViewType(Int, MemoryAddressSpace.Global);
        var shared = _module.CreateViewType(Int, MemoryAddressSpace.Shared);
        var predicate = Select(Structure(global, Int), Structure(shared, Int));

        var type = Assert.IsType<StructureType>(predicate.Type);
        var field = Assert.IsType<ViewType>(type[0]);
        Assert.Equal(MemoryAddressSpace.Generic, field.AddressSpace);
        Assert.Equal(Int, field.ElementType);
    }

    [Fact]
    public void PointersToPointers_AreSelectedWithGenericElements()
    {
        // int(local)** and int(global)** selected directly, without a holder
        // structure: the pointee of the false arm must not be retyped
        var local = Pointer(
            Pointer(Int, MemoryAddressSpace.Local),
            MemoryAddressSpace.Local);
        var global = Pointer(
            Pointer(Int, MemoryAddressSpace.Global),
            MemoryAddressSpace.Local);
        var predicate = Select(local, global);

        var type = Assert.IsType<PointerType>(predicate.Type);
        Assert.Equal(MemoryAddressSpace.Local, type.AddressSpace);
        var element = Assert.IsType<PointerType>(type.ElementType);
        Assert.Equal(MemoryAddressSpace.Generic, element.AddressSpace);
        Assert.Equal(Int, element.ElementType);
    }

    [Fact]
    public void PointersToPointersInDifferentSpaces_AreSelectedAsGenericPointers()
    {
        var local = Pointer(
            Pointer(Int, MemoryAddressSpace.Local),
            MemoryAddressSpace.Local);
        var global = Pointer(
            Pointer(Int, MemoryAddressSpace.Global),
            MemoryAddressSpace.Global);
        var predicate = Select(local, global);

        var type = Assert.IsType<PointerType>(predicate.Type);
        Assert.Equal(MemoryAddressSpace.Generic, type.AddressSpace);
        var element = Assert.IsType<PointerType>(type.ElementType);
        Assert.Equal(MemoryAddressSpace.Generic, element.AddressSpace);
    }
}

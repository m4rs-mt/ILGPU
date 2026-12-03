// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2020-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LowerArrays.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System.Runtime.CompilerServices;

namespace ILGPUC.IR.Transformations;

/// <summary>
/// Lowers array values and types into view/pointer operations.
/// 1D arrays become ViewType values; nD arrays become structs with a view + dim lengths.
/// </summary>
/// <param name="args">The transformation args.</param>
/// <param name="viewTablesAsLocalArrays">
/// True to view the tables of static arrays in read-only memory that are passed to
/// methods, or whose element addresses are, as local arrays, which the generic pointers
/// of the target accept (see <see cref="LowerStaticTables.UsesPointerViewsOfTables"/>).
/// </param>
sealed class LowerArrays(TransformationArgs args, bool viewTablesAsLocalArrays = false)
    : LowerTypes<ArrayType>(args)
{
    /// <summary>
    /// Maps all array operations to be transformed.
    /// </summary>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        MapPureValue<ArrayValue>(Lower);
        MapPureValue<GetArrayLength>(Lower);
        MapPureValue<LoadArrayElementAddress>(Lower);
        MapPureValue<ArrayToViewCast>(Lower);
    }

    /// <summary>
    /// Returns the number of fields for the lowered type.
    /// 1D → 1 field (just the view).
    /// nD → N+1 fields (view + N dimension lengths).
    /// </summary>
    protected override int GetNumFields(ArrayType type) =>
        type.NumDimensions == 1 ? 1 : type.NumDimensions + 1;

    /// <summary>
    /// Returns true if the given type depends on an array type.
    /// </summary>
    protected override bool IsTypeDependent(TypeValue type) =>
        type.HasFlags(TypeFlags.ArrayDependent);

    /// <summary>
    /// Transforms the given array type into a view or struct type.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    protected override TypeValue TransformType(
        ModuleTransform transform,
        ArrayType type)
    {
        var elementType = transform.Rewrite(type.ElementType);
        var viewType = transform.CreateViewType(
            elementType,
            MemoryAddressSpace.Local);

        if (type.NumDimensions == 1)
            return viewType;

        // nD: struct { ViewType, Int32, Int32, ..., Int32 }
        var builder = transform.CreateStructureType(type.NumDimensions + 1);
        builder.Add(viewType);
        var int32Type = transform.GetPrimitiveType(BasicValueType.Int32);
        for (int i = 0; i < type.NumDimensions; ++i)
            builder.Add(int32Type);
        return builder.Seal();
    }

    /// <summary>
    /// Lowers an array value (allocation) to a view or struct.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private Value? Lower(PureValueTransform transform, ArrayValue value)
    {
        var location = value.Location;
        var backBuffer = transform.Rewrite(value.BackBuffer);
        if (viewTablesAsLocalArrays && IsTablePassedToMethod(value))
        {
            // The methods take the arrays as views of the local address space, whose
            // structures are distinct types of the generated source. The generic
            // pointers of the target accept the read-only data of the table
            backBuffer = transform.CreateAddressSpaceCast(
                location,
                backBuffer,
                MemoryAddressSpace.Local);
        }
        int numDims = value.NumDimensions;

        // Compute total length for the view
        Value totalLength = transform.CreatePrimitiveValue(location, 1);
        for (int i = 0; i < numDims; ++i)
        {
            totalLength = transform.CreateArithmetic(
                location,
                totalLength,
                transform.Rewrite(value.Dimensions[i])!,
                BinaryArithmeticKind.Mul)!;
        }

        var view = transform.CreateNewView(location, backBuffer, totalLength);

        if (numDims == 1)
            return view;

        // nD: build struct { view, dim0, dim1, ..., dimN-1 }
        var structBuilder = transform.CreateDynamicStructure(
            location,
            numDims + 1);
        structBuilder.Add(view);
        for (int i = 0; i < numDims; ++i)
            structBuilder.Add(transform.Rewrite(value.Dimensions[i]));
        return structBuilder.Seal();
    }

    /// <summary>
    /// Returns true if the given array is a table of a static array in read-only
    /// memory that is passed to a method that is not inlined or returned from a
    /// method, or whose element addresses are passed to one. The view of the
    /// read-only data is cast for every use of the array, so that the direct loads
    /// and the methods use the same pointer.
    /// </summary>
    private static bool IsTablePassedToMethod(ArrayValue value)
    {
        if (value.BackBuffer is not Global
            {
                IsTable: true,
                AddressSpace: not MemoryAddressSpace.Local
            })
        {
            return false;
        }
        return IsPassedToMethod(value);
    }

    /// <summary>
    /// Returns true if the given array or address derived from it is passed to a
    /// method that is not inlined or returned from a method.
    /// </summary>
    private static bool IsPassedToMethod(Value value)
    {
        foreach (var use in value.Uses)
        {
            switch (use.Target)
            {
                case MethodCall when use.Index > 0:
                    return true;
                case BasicBlock block when
                    block.TerminationKind == BlockTerminationKind.Return:
                    // The return type of the method is a view of local memory
                    return true;
                case LoadArrayElementAddress or LoadElementAddress or
                    LoadFieldAddress or PointerCast or BaseAddressSpaceCast
                    when use.Index == 0 && IsPassedToMethod(use.Target):
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Lowers a GetArrayLength operation.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Value? Lower(
        PureValueTransform transform,
        GetArrayLength value)
    {
        var location = value.Location;
        var loweredArray = transform.Rewrite(value.ArrayValue)!;
        var arrayType = value.ArrayValue.GetTypeAs<ArrayType>();
        int numDims = arrayType.NumDimensions;

        if (value.IsFullLength)
        {
            // Full linear length
            if (numDims == 1)
                return transform.CreateGetViewLength(location, loweredArray);

            // nD: get view length from field 0
            var view = transform.CreateGetField(
                location,
                loweredArray,
                new FieldSpan(0));
            return transform.CreateGetViewLength(location, view);
        }

        // Specific dimension length
        if (numDims == 1)
        {
            // 1D: dimension length is just the view length
            return transform.CreateGetViewLength(location, loweredArray);
        }

        // nD: check if dimension is a constant
        var dimension = value.Dimension;
        if (dimension is PrimitiveValue constDim)
        {
            int dimIndex = constDim.Int32Value;
            // Dimension lengths are stored at fields 1..N
            return transform.CreateGetField(
                location,
                loweredArray,
                new FieldSpan(dimIndex + 1));
        }

        // Dynamic dimension index: build a conditional ladder
        // Start with dim 0 length, then select based on the index
        Value result = transform.CreateGetField(
            location,
            loweredArray,
            new FieldSpan(1))!;
        for (int i = 1; i < numDims; ++i)
        {
            var dimValue = transform.CreateGetField(
                location,
                loweredArray,
                new FieldSpan(i + 1));
            var cmp = transform.CreateCompare(
                location,
                transform.Rewrite(dimension)!,
                transform.CreatePrimitiveValue(location, i),
                CompareKind.Equal,
                CompareFlags.None)!;
            result = transform.CreatePredicate(
                location,
                cmp,
                dimValue,
                result)!;
        }
        return result;
    }

    /// <summary>
    /// Lowers a LoadArrayElementAddress to a pointer via Horner linearization.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Value? Lower(
        PureValueTransform transform,
        LoadArrayElementAddress value)
    {
        var location = value.Location;
        var loweredArray = transform.Rewrite(value.ArrayValue)!;
        var arrayType = value.ArrayValue.GetTypeAs<ArrayType>();
        int numDims = arrayType.NumDimensions;

        if (numDims == 1)
        {
            // 1D: direct element address into the view
            return KeepAddressSpace(
                transform,
                value,
                transform.CreateLoadElementAddress(
                    location,
                    loweredArray,
                    transform.Rewrite(value.Dimensions[0])));
        }

        // nD: extract the view from field 0
        var view = transform.CreateGetField(
            location,
            loweredArray,
            new FieldSpan(0));

        // Horner linearization:
        // linearIdx = idx0
        // for i = 1 to N-1:
        //   linearIdx = linearIdx * dimLength[i] + idx[i]
        Value linearIdx = transform.Rewrite(value.Dimensions[0])!;
        for (int i = 1; i < numDims; ++i)
        {
            var dimLength = transform.CreateGetField(
                location,
                loweredArray,
                new FieldSpan(i + 1));
            linearIdx = transform.CreateArithmetic(
                location,
                linearIdx,
                dimLength,
                BinaryArithmeticKind.Mul)!;
            linearIdx = transform.CreateArithmetic(
                location,
                linearIdx,
                transform.Rewrite(value.Dimensions[i])!,
                BinaryArithmeticKind.Add)!;
        }

        return KeepAddressSpace(
            transform,
            value,
            transform.CreateLoadElementAddress(
                location,
                view,
                linearIdx));
    }

    /// <summary>
    /// Converts a lowered element address into the local view of an array back
    /// to the address space of the original element address if it flows into a
    /// phi, such as a reference that selects one of two elements of a local
    /// array (c ? ref a[1] : ref a[2]) at O0. A phi keeps its type, so all of
    /// its arguments must keep their types as well. So do values stored to
    /// memory and the fields of structure values, whose types follow the
    /// unchanged types of their memory and structures, such as the pointer of a
    /// fixed statement stored in a pointer local whose address is passed to a
    /// helper method. The cast replaces the element address for all of its
    /// users, also for those that would accept the local address, as a value
    /// has one replacement: splitting it per user would need a copy of the
    /// address for the typed users, and the cast to the generic space is
    /// removed again where address space inference shows that no user needs it.
    /// </summary>
    /// <param name="transform">The current transformation.</param>
    /// <param name="value">The original element address.</param>
    /// <param name="address">The lowered element address.</param>
    /// <returns>The element address to use.</returns>
    private static Value? KeepAddressSpace(
        PureValueTransform transform,
        LoadArrayElementAddress value,
        Value? address)
    {
        if (value.Type is not PointerType { AddressSpace: var addressSpace } ||
            address?.Type is not PointerType loweredType ||
            loweredType.AddressSpace == addressSpace ||
            !FlowsIntoTypedUser(value))
        {
            return address;
        }
        return transform.CreateAddressSpaceCast(
            value.Location,
            address,
            addressSpace);
    }

    /// <summary>
    /// Returns true if the given module, whose arrays have been lowered, uses
    /// the address of an element of a local array as a generic pointer: it
    /// casts the address back to the generic address space (see
    /// <see cref="KeepAddressSpace"/>), passes it, or an address derived from
    /// it, to a generic parameter of a helper method, which keeps its type
    /// (such as <c>Increment(ref a[i])</c>), or returns it from a method whose
    /// return type is generic (such as <c>ref int At(int[] a, int i)</c>). The
    /// address of the first element is the global of the array or the pointer
    /// of its lowered view.
    /// </summary>
    /// <param name="module">The module to test.</param>
    public static bool UsesElementAddressesAsGeneric(Module module)
    {
        bool result = false;
        foreach (var method in module.Methods)
        {
            method.ForEachValue<AddressSpaceCast>(cast =>
                result |= cast.TargetAddressSpace == MemoryAddressSpace.Generic &&
                    cast.Source is LoadElementAddress or GetField or Global &&
                    cast.SourceType.AddressSpace == MemoryAddressSpace.Local);
            method.ForEachValue<MethodCall>(call =>
                result |= PassesLocalAddressAsGeneric(call));
            result |= ReturnsLocalAddressAsGeneric(method);
        }
        return result;
    }

    /// <summary>
    /// Returns true if a value of the given type is a pointer or view into local
    /// memory, or a structure holding one in a field, that is used as a value of
    /// the given generic type.
    /// </summary>
    /// <param name="type">The type of the value.</param>
    /// <param name="usedType">The type the value is used as.</param>
    private static bool IsLocalAsGeneric(TypeValue type, TypeValue usedType)
    {
        if (type is StructureType structure &&
            usedType is StructureType usedStructure &&
            structure.NumFields == usedStructure.NumFields)
        {
            // Structures that hold such pointers in their fields
            for (int i = 0; i < structure.NumFields; ++i)
            {
                if (IsLocalAsGeneric(structure[i], usedStructure[i]))
                    return true;
            }
            return false;
        }
        return type is AddressSpaceType { AddressSpace: MemoryAddressSpace.Local } &&
            usedType is AddressSpaceType { AddressSpace: MemoryAddressSpace.Generic };
    }

    /// <summary>
    /// Returns true if the given call passes a pointer or view into local
    /// memory to a generic parameter of a method with an implementation.
    /// </summary>
    /// <param name="call">The call to test.</param>
    private static bool PassesLocalAddressAsGeneric(MethodCall call)
    {
        var target = call.Target;
        if (!target.HasImplementation)
            return false;
        var arguments = call.Arguments;
        for (int i = 0; i < arguments.Length; ++i)
        {
            if (IsLocalAsGeneric(arguments[i].Type, target.Parameters[i].Type))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns true if the given method returns a pointer or view into local
    /// memory as its generic return type.
    /// </summary>
    /// <param name="method">The method to test.</param>
    private static bool ReturnsLocalAddressAsGeneric(Method method)
    {
        if (!method.HasImplementation)
            return false;
        foreach (var block in method.Blocks)
        {
            if (ReturnView.TryCreate(block, out var returnView) &&
                IsLocalAsGeneric(returnView.ReturnValue.Type, method.Type))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Returns true if the given address flows into a phi directly or through
    /// addresses derived from it, whose types follow the type of the address,
    /// such as the selected values of predicates (the pointer of a fixed
    /// statement or the null pointer), or into a stored value or a field of a
    /// structure value, which keep their types like phis.
    /// </summary>
    /// <param name="address">The address to test.</param>
    private static bool FlowsIntoTypedUser(Value address)
    {
        foreach (var use in address.Uses)
        {
            switch (use.Target)
            {
                case PhiValue or StructureValue:
                case Store or SetField when use.Index == 1:
                    return true;
                case PointerCast or LoadElementAddress or LoadFieldAddress
                    when use.Index == 0 && FlowsIntoTypedUser(use.Target):
                    return true;
                case Predicate when use.Index > 0 && FlowsIntoTypedUser(use.Target):
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Lowers an ArrayToViewCast.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static Value? Lower(
        PureValueTransform transform,
        ArrayToViewCast value)
    {
        var location = value.Location;
        var loweredSource = transform.Rewrite(value.Source)!;
        var arrayType = value.SourceType;

        if (arrayType.NumDimensions == 1)
        {
            // 1D: the lowered array IS the view
            return loweredSource;
        }

        // nD: extract the view from field 0
        return transform.CreateGetField(
            location,
            loweredSource,
            new FieldSpan(0));
    }
}

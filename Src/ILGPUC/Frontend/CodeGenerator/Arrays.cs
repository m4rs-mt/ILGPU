// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2019-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Arrays.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Util;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ILGPUC.Frontend;

partial class CodeGenerator
{
    /// <summary>
    /// Realizes an array creation.
    /// </summary>
    /// <param name="managedElementType">The element type.</param>
    private void MakeNewArray(Type managedElementType)
    {
        VerifyNoDelegateArray(managedElementType);
        // Create the array type to create
        var elementType = ModuleBuilder.CreateType(
            managedElementType,
            MemoryAddressSpace.Generic);
        var arrayType = ModuleBuilder.CreateArrayType(elementType, 1);

        // Build the actual array instance
        var arrayBuilder = Builder.CreateNewArray(Location, arrayType);
        arrayBuilder.Add(
            Builder.CreateConvertToInt32(
                Location,
                Block.PopInt(Location, ConvertFlags.None)));
        var array = arrayBuilder.Seal();
        if (!IsInitializedRightAway())
            ReinitializeArrayInLoop(array);
        _arrayElementTypes[array] = managedElementType;

        // Push array instance
        Block.Push(array);
    }

    /// <summary>
    /// Returns true if the array of the current <c>newarr</c> instruction is
    /// passed to <c>RuntimeHelpers.InitializeArray</c> right away, as the C#
    /// compiler emits array initializers (<c>newarr</c>, <c>dup</c>,
    /// <c>ldtoken</c>, <c>call</c>). <see cref="InitializeArray"/> stores every
    /// element, so the array does not have to be cleared in loops. The pattern
    /// is the one of the <c>RuntimeHelpers.InitializeArray</c> intrinsic, whose
    /// handler depends on it as well.
    /// </summary>
    private bool IsInitializedRightAway()
    {
        int index = CurrentInstructionIndex;
        if (index + 3 >= DisassembledMethod.Count)
            return false;
        var call = DisassembledMethod[index + 3];
        return DisassembledMethod[index + 1].InstructionType == ILInstructionType.Dup &&
            DisassembledMethod[index + 2].InstructionType == ILInstructionType.LdToken &&
            call.InstructionType == ILInstructionType.Call &&
            call.Argument is MethodBase method &&
            method.DeclaringType == typeof(RuntimeHelpers) &&
            method.Name == nameof(RuntimeHelpers.InitializeArray);
    }

    /// <summary>
    /// Stores the elements that <c>RuntimeHelpers.InitializeArray</c> copies
    /// from the data of the given field into an array created in this method,
    /// as the C# compiler emits it for array initializers of primitive types
    /// and enums.
    /// </summary>
    /// <param name="array">The array to initialize.</param>
    /// <param name="field">The field with the data of the elements.</param>
    /// <remarks>
    /// The elements are read by initializing an array of the same length on the
    /// host, which applies the checks, element sizes and byte order of .NET.
    /// Every element is stored, so arrays created in loops, which are not
    /// cleared beyond <see cref="MaxNumArrayElementsToReinitialize"/>
    /// elements, start from their initial elements in every iteration.
    /// </remarks>
    internal void InitializeArray(Value array, FieldInfo field)
    {
        if (array is not ArrayValue { NumDimensions: 1 } arrayValue ||
            !_arrayElementTypes.TryGetValue(array, out var managedElementType))
        {
            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportedArrayInitializer);
        }
        if (arrayValue.Dimensions[0] is not PrimitiveValue length)
        {
            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportNonConstArrayDimension,
                0);
        }

        // Read the elements on the host
        var elements = Array.CreateInstance(managedElementType, length.Int32Value);
        RuntimeHelpers.InitializeArray(elements, field.FieldHandle);

        for (int i = 0; i < elements.Length; ++i)
        {
            var laeaBuilder = Builder.CreateLoadArrayElementAddress(
                Location,
                arrayValue);
            laeaBuilder.Add(Builder.CreatePrimitiveValue(Location, i));
            CreateStore(
                laeaBuilder.Seal(),
                Builder.CreateValue(
                    Location,
                    elements.GetValue(i).AsNotNull(),
                    managedElementType));
        }
    }

    /// <summary>
    /// The IL offset ranges of all backward branches (lazily computed).
    /// </summary>
    private List<(int Start, int End)>? _backwardBranchRanges;

    /// <summary>
    /// Returns true if the current instruction can execute more than once, since
    /// it lies between the target and the source of a backward branch.
    /// </summary>
    private bool IsCurrentInstructionInLoop()
    {
        if (_backwardBranchRanges is null)
        {
            _backwardBranchRanges = [];
            for (int i = 0, e = DisassembledMethod.Count; i < e; ++i)
            {
                var instruction = DisassembledMethod[i];
                if (instruction.Argument is not ILInstructionBranchTargets targets)
                    continue;
                foreach (var target in targets.GetTargetOffsets())
                {
                    if (target <= instruction.Offset)
                        _backwardBranchRanges.Add((target, instruction.Offset));
                }
            }
        }

        int offset = CurrentInstructionOffset;
        foreach (var (start, end) in _backwardBranchRanges)
        {
            if (start <= offset && offset <= end)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The maximum number of elements of an array allocated in a loop that are
    /// cleared explicitly at the allocation point.
    /// </summary>
    internal const int MaxNumArrayElementsToReinitialize = 1024;

    /// <summary>
    /// Clears all elements of an array allocated inside a loop or inside a
    /// method other than the kernel entry point, which can be inlined into a
    /// loop of its caller. Arrays are backed by a single per-thread buffer that
    /// is zero-initialized once, but every execution of the allocation has to
    /// yield a fresh zeroed array.
    /// </summary>
    /// <param name="array">The allocated array.</param>
    internal void ReinitializeArrayInLoop(Value array)
    {
        if (array is not ArrayValue arrayValue ||
            IsEntryPoint && !IsCurrentInstructionInLoop())
        {
            return;
        }

        // Determine the constant lengths of all dimensions
        int numDimensions = arrayValue.NumDimensions;
        var lengths = new int[numDimensions];
        long numElements = 1;
        for (int i = 0; i < numDimensions; ++i)
        {
            if (arrayValue.Dimensions[i] is not PrimitiveValue length)
                return;
            lengths[i] = length.Int32Value;
            numElements *= lengths[i];
        }
        if (numElements < 1 || numElements > MaxNumArrayElementsToReinitialize)
            return;

        // Store the default value to every element
        var zero = Builder.CreateNull(Location, arrayValue.ElementType);
        var indices = new int[numDimensions];
        for (long element = 0; element < numElements; ++element)
        {
            var laeaBuilder = Builder.CreateLoadArrayElementAddress(
                Location,
                arrayValue);
            for (int i = 0; i < numDimensions; ++i)
                laeaBuilder.Add(Builder.CreatePrimitiveValue(Location, indices[i]));
            CreateStore(laeaBuilder.Seal(), zero);

            // Advance the row-major index tuple
            for (int i = numDimensions - 1; i >= 0; --i)
            {
                if (++indices[i] < lengths[i])
                    break;
                indices[i] = 0;
            }
        }
    }

    /// <summary>
    /// Creates an array element address load.
    /// </summary>
    /// <param name="elementType">The element type to load.</param>
    /// <param name="type">The IR element type to load.</param>
    /// <returns>The loaded array element address.</returns>
    private Value CreateLoadArrayElementAddress(Type elementType, out TypeValue type)
    {
        var index = Block.PopInt(Location, ConvertFlags.None);
        var array = Block.Pop();
        VerifyNoJaggedArrayElement(elementType, array);

        type = ModuleBuilder.CreateType(elementType);

        var laeaBuilder = Builder.CreateLoadArrayElementAddress(Location, array);
        laeaBuilder.Add(index);
        return laeaBuilder.Seal();
    }

    /// <summary>
    /// Rejects the loads and stores of elements of jagged arrays (arrays of
    /// arrays), for which C# emits ldelem.ref and stelem.ref. These are typed as
    /// object, the class type of which would be rejected instead of the array.
    /// </summary>
    /// <param name="elementType">The element type of the instruction.</param>
    /// <param name="array">The array instance.</param>
    /// <remarks>
    /// Accesses typed by the array type of the elements, such as the ldelem and
    /// stelem instructions of generic code and the element addresses of
    /// ldelema, are left unchanged: these build where optimization removes the
    /// array of arrays.
    /// </remarks>
    private void VerifyNoJaggedArrayElement(Type elementType, Value array)
    {
        if (elementType != typeof(object) ||
            array.Type is not ArrayType { ElementType: ArrayType })
        {
            return;
        }
        throw Location.GetNotSupportedException(
            ErrorMessages.NotSupportedJaggedArray,
            Method.GetDisplayName());
    }

    /// <summary>
    /// Realizes an array load-element operation.
    /// </summary>
    /// <param name="elementType">The element type to load.</param>
    private void MakeLoadElementAddress(Type elementType) =>
        Block.Push(
            CreateLoadArrayElementAddress(elementType, out var _));

    /// <summary>
    /// Realizes an array load-element operation.
    /// </summary>
    /// <param name="elementType">The element type to load.</param>
    private void MakeLoadElement(Type elementType) =>
        Block.Push(CreateLoad(
            CreateLoadArrayElementAddress(elementType, out var type),
            type,
            elementType.ToTargetUnsignedFlags()));

    /// <summary>
    /// Realizes an array store-element operation.
    /// </summary>
    /// <param name="elementType">The element type to store.</param>
    private void MakeStoreElement(Type elementType)
    {
        var value = Block.Pop();

        CreateStore(
            CreateLoadArrayElementAddress(elementType, out var type),
            CreateConversion(
                value,
                type,
                elementType.ToTargetUnsignedFlags()));
    }

    /// <summary>
    /// Compares two array references, such as an array with null. Every array
    /// has a buffer of its own, also an empty array, while the null array has
    /// none: arrays are compared by the addresses of their first elements.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <param name="kind">The comparison kind.</param>
    /// <param name="flags">The comparison flags.</param>
    private Value CreateArrayCompare(
        Value left,
        Value right,
        CompareKind kind,
        CompareFlags flags)
    {
        // The null reference of ldnull is the null array of the other operand
        if (left.Type is not ArrayType)
            left = CreateConversion(left, right.Type, ConvertFlags.None);
        if (right.Type is not ArrayType)
            right = CreateConversion(right, left.Type, ConvertFlags.None);

        // A reference is greater than null if it is not null (cgt.un)
        bool unsigned = (flags & CompareFlags.UnsignedOrUnordered) ==
            CompareFlags.UnsignedOrUnordered;
        if (unsigned &&
            (kind == CompareKind.GreaterThan && right is NullValue ||
            kind == CompareKind.LessThan && left is NullValue))
        {
            kind = CompareKind.NotEqual;
        }

        var leftAddress = CreateArrayAddress(left);
        var rightAddress = CreateArrayAddress(right);
        if (!leftAddress.Type.Equals(rightAddress.Type))
        {
            rightAddress = Builder.CreatePointerCast(
                Location,
                rightAddress,
                left.GetTypeAs<ArrayType>().ElementType);
        }
        return Builder.CreateCompare(
            Location,
            leftAddress,
            rightAddress,
            kind,
            flags).ThrowIfNull();
    }

    /// <summary>
    /// Creates the address of the first element of the given array.
    /// </summary>
    /// <param name="array">The array instance.</param>
    private Value CreateArrayAddress(Value array)
    {
        var laeaBuilder = Builder.CreateLoadArrayElementAddress(Location, array);
        for (int i = 0, e = laeaBuilder.ArrayType.NumDimensions; i < e; ++i)
            laeaBuilder.Add(Builder.CreatePrimitiveValue(Location, 0));
        return laeaBuilder.Seal();
    }

    /// <summary>
    /// Realizes an array length value.
    /// </summary>
    private void MakeLoadArrayLength()
    {
        var array = Block.Pop();

        // The length of the null reference of ldnull, such as of a null local
        // in a Release build, is the length 0 of the null array
        if (array is NullValue && array.Type is not ArrayType)
        {
            Block.Push(Builder.CreatePrimitiveValue(Location, 0));
            return;
        }

        var length = Builder.CreateGetArrayLength(
            Location,
            array).AsNotNull();
        Block.Push(length);
    }
}

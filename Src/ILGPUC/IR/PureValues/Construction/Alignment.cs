// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Alignment.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Alignment.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR.ModuleValues;
using ILGPUC.Util;

namespace ILGPUC.IR.PureValues.Construction;

partial class PureValueBuilder
{
    /// <summary>
    /// Creates a node that aligns the given view or pointer to a given number of
    /// bytes.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="viewOrPointer">The source view or pointer.</param>
    /// <param name="alignmentInBytes">The alignment in bytes.</param>
    /// <returns>The created node.</returns>
    public Value? CreateAlignTo(
        Location location,
        Value? viewOrPointer,
        Value? alignmentInBytes)
    {
        if (viewOrPointer is null || alignmentInBytes is null) return null;

        location.Assert(viewOrPointer.Type is ViewType or PointerType);
        location.Assert(alignmentInBytes.Type.BasicValueType.IsInt());

        if (viewOrPointer.Type is ViewType viewType)
            return CreateViewAlignTo(location, viewOrPointer, viewType, alignmentInBytes);

        return Append(new AlignTo(
            GetInitializer(location),
            viewOrPointer,
            alignmentInBytes));
    }

    /// <summary>
    /// Splits the given view into a prefix view of the elements in front of the
    /// first element whose address is aligned to the given number of bytes (at most
    /// all elements) and a main view of the remaining elements, as
    /// <c>ArrayView.AlignTo</c> does on the host. The result is a structure of the
    /// prefix and the main view, built from address computations and sub views that
    /// every backend supports.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="view">The source view.</param>
    /// <param name="viewType">The type of the source view.</param>
    /// <param name="alignmentInBytes">The alignment in bytes.</param>
    /// <returns>The created structure of the prefix and the main view.</returns>
    private Value CreateViewAlignTo(
        Location location,
        Value view,
        ViewType viewType,
        Value alignmentInBytes)
    {
        var length = CreateGetViewLongLength(location, view);
        var elementsToSkip = CreateNumUnalignedElements(
            location,
            view,
            viewType,
            alignmentInBytes);

        // The prefix starts at the start of the view and the main view after the
        // skipped elements
        var prefix = CreateSubView(
            location,
            view,
            CreatePrimitiveValue(location, 0L),
            elementsToSkip);
        var main = CreateSubView(
            location,
            view,
            elementsToSkip,
            CreateArithmetic(
                location,
                length,
                elementsToSkip,
                BinaryArithmeticKind.Sub));
        return CreateDynamicStructure(location, prefix, main);
    }

    /// <summary>
    /// Creates the number of elements of the given view in front of its first
    /// element whose address is aligned to the given number of bytes, at most all
    /// elements, with the arithmetic of
    /// <c>ArrayView.ComputeNumUnalignedElementsToSkip</c> on the host.
    /// </summary>
    /// <param name="location">The current location.</param>
    /// <param name="view">The source view.</param>
    /// <param name="viewType">The type of the source view.</param>
    /// <param name="alignmentInBytes">The alignment in bytes.</param>
    /// <returns>The number of unaligned elements as a 64-bit integer.</returns>
    public Value? CreateNumUnalignedElements(
        Location location,
        Value view,
        ViewType viewType,
        Value alignmentInBytes)
    {
        // The number of bytes up to the next aligned address:
        // (address & (alignment - 1)) == 0 ? 0 : alignment - (address & (alignment - 1))
        var address = CreatePointerAsIntCast(
            location,
            CreateLoadElementAddress(
                location,
                view,
                CreatePrimitiveValue(location, 0L)),
            BasicValueType.Int64);
        var alignment = CreateConvertToInt64(location, alignmentInBytes);
        var misalignment = CreateArithmetic(
            location,
            address,
            CreateArithmetic(
                location,
                alignment,
                CreatePrimitiveValue(location, 1L),
                BinaryArithmeticKind.Sub),
            BinaryArithmeticKind.And);
        var offsetInBytes = CreatePredicate(
            location,
            CreateCompare(
                location,
                misalignment,
                CreatePrimitiveValue(location, 0L),
                CompareKind.Equal),
            CreatePrimitiveValue(location, 0L),
            CreateArithmetic(
                location,
                alignment,
                misalignment,
                BinaryArithmeticKind.Sub));

        // The number of elements to skip: Min(offset / SizeOf(ElementType), length)
        return CreateArithmetic(
            location,
            CreateArithmetic(
                location,
                offsetInBytes,
                CreateLongSizeOf(location, viewType.ElementType),
                BinaryArithmeticKind.Div),
            CreateGetViewLongLength(location, view),
            BinaryArithmeticKind.Min);
    }
}

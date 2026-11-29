// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AlignValues.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR.ModuleValues;
using System;

namespace ILGPUC.IR.PureValues;

/// <summary>
/// Represents an abstract alignment operation value.
/// </summary>
/// <param name="initializer">The value initializer.</param>
/// <param name="type">
/// The type to use (not part of the generic initializer provided).
/// </param>
abstract class BaseAlignOperationValue(
    in PureValueInitializer initializer,
    TypeValue type) : PointerValue(initializer, type)
{
    /// <summary>
    /// Returns the alignment in bytes.
    /// </summary>
    public Value AlignmentInBytes => GetValue<Value>(1);

    /// <summary>
    /// Returns true if the current operation works on a view.
    /// </summary>
    public bool IsViewOperation => Source.Type is ViewType;

    /// <inheritdoc cref="Value.ToArgString()"/>
    protected override string ToArgString() =>
        $"{base.ToArgString()}, {AlignmentInBytes}";
}

/// <summary>
/// Aligns a pointer to a specified alignment in bytes. Views are never aligned by
/// this value: the builder expands <c>AlignTo</c> on a view into address
/// computations and sub views (see <c>CreateAlignTo</c>).
/// </summary>
sealed partial class AlignTo : BaseAlignOperationValue
{
    /// <summary>
    /// Constructs an aligned pointer.
    /// </summary>
    /// <param name="initializer">The value initializer.</param>
    /// <param name="source">The underlying pointer.</param>
    /// <param name="alignmentInBytes">The alignment in bytes.</param>
    public AlignTo(
        in PureValueInitializer initializer,
        Value source,
        Value alignmentInBytes)
        : base(initializer, source.Type)
    {
        Seal(source, alignmentInBytes);
    }

    /// <inheritdoc/>/>
    public override Value? Rewrite<TRewriter>(in TRewriter rewriter) =>
        rewriter.Builder.CreateAlignTo(
            Location,
            rewriter.Rewrite(Source),
            rewriter.Rewrite(AlignmentInBytes));

    /// <inheritdoc cref="Value.ToPrefixString"/>
    protected override string ToPrefixString() => "alignPtrTo";
}

/// <summary>
/// Interprets the given pointer or view to be aligned to the given alignment in
/// bytes.
/// </summary>
sealed partial class AsAligned : BaseAlignOperationValue
{
    /// <summary>
    /// Constructs an alignment interpretation value.
    /// </summary>
    /// <param name="initializer">The value initializer.</param>
    /// <param name="source">The underlying view.</param>
    /// <param name="alignmentInBytes">The alignment in bytes.</param>
    public AsAligned(
        in PureValueInitializer initializer,
        Value source,
        Value alignmentInBytes)
        : base(initializer, source.Type)
    {
        Seal(source, alignmentInBytes);
    }

    /// <inheritdoc/>/>
    public override Value? Rewrite<TRewriter>(in TRewriter rewriter) =>
        rewriter.Builder.CreateAsAligned(
            Location,
            rewriter.Rewrite(Source),
            rewriter.Rewrite(AlignmentInBytes));


    /// <inheritdoc cref="Value.ToPrefixString"/>
    protected override string ToPrefixString() =>
        IsViewOperation ? "asAlignedView" : "asAlignedPtr";
}

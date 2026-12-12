// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Debug.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

namespace ILGPUC.IR.BasicBlockValues;

/// <summary>
/// Represents a debug assert operation.
/// </summary>
sealed partial class DebugAssertOperation : MemoryValue
{
    /// <summary>
    /// Constructs a new debug operation.
    /// </summary>
    /// <param name="initializer">The value initializer.</param>
    /// <param name="condition">The assert condition.</param>
    /// <param name="message">The debug message.</param>
    /// <param name="isLibraryCheck">
    /// True if the assertion is a check of the ILGPU library, such as an index range
    /// check, instead of one in the code of the kernel.
    /// </param>
    public DebugAssertOperation(
        in BasicBlockValueInitializer initializer,
        Value condition,
        Value message,
        bool isLibraryCheck)
        : base(initializer, initializer.ModuleBuilder.VoidType)
    {
        IsLibraryCheck = isLibraryCheck;
        Seal(condition, message);
    }

    /// <summary>
    /// The debug condition.
    /// </summary>
    public Value Condition => GetValue<Value>(0);

    /// <summary>
    /// Returns the message.
    /// </summary>
    public Value Message => GetValue<Value>(1);

    /// <summary>
    /// Returns true if the assertion is a check of the ILGPU library, such as an index
    /// range check, instead of one in the code of the kernel.
    /// </summary>
    public bool IsLibraryCheck { get; }

    /// <inheritdoc/>
    public override Value? Rewrite<TRewriter>(in TRewriter rewriter) =>
        rewriter.Builder.CreateDebugAssert(
            Location,
            rewriter.Rewrite(Condition),
            rewriter.Rewrite(Message),
            IsLibraryCheck);

    /// <summary cref="Value.ToPrefixString"/>
    protected override string ToPrefixString() => "debug.assert";

    /// <inheritdoc cref="Value.ToArgString()"/>
    protected override string ToArgString() => $"{Condition}, {Message}";
}

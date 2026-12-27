// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ControlFlow.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Collections.Generic;
using ILGPUC.IR;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;

namespace ILGPUC.Frontend;

partial class CodeGenerator
{
    /// <summary>
    /// Realizes a return instruction.
    /// </summary>
    private void MakeReturn()
    {
        var returnType = MethodBuilder.Method.Type;

        if (returnType is VoidType)
            Builder.CreateReturnTermination();
        else
            Builder.CreateReturnTermination(Block.Pop(returnType, ConvertFlags.None));
    }

    /// <summary>
    /// Realizes an unconditional branch instruction.
    /// </summary>
    private void MakeBranch()
    {
        var successors = Block.GetPendingSuccessors(1);
        Builder.CreateUnconditionalTermination(successors[0]);
    }

    /// <summary>
    /// Realizes a conditional branch instruction.
    /// </summary>
    /// <param name="compareKind">The comparison type of the condition.</param>
    /// <param name="instructionFlags">The instruction flags.</param>
    private void MakeBranch(
        CompareKind compareKind,
        ILInstructionFlags instructionFlags)
    {
        var successors = Block.GetPendingSuccessors(2);

        var condition = CreateCompare(compareKind, instructionFlags);
        RealizeConditionalTermination(condition, successors[0], successors[1]);
    }

    /// <summary>
    /// Make an intrinsic branch.
    /// </summary>
    /// <param name="kind">The current compare kind.</param>
    private void MakeIntrinsicBranch(CompareKind kind)
    {
        var comparisonValue = Block.PopCompareValue(Location, ConvertFlags.None);

        var successors = Block.GetPendingSuccessors(2);

        // Delegate caching pattern: when the comparison value is a NullValue
        // (from compiler-generated closure class field loads), the comparison
        // `null != null` is always false. Fold directly to an unconditional
        // branch and clean up the dead target's predecessor edges.
        if (comparisonValue is NullValue)
        {
            // brtrue (NotEqual): null != 0 -> false -> take false branch
            // brfalse (Equal): null == 0 -> true -> take true branch
            bool isTrue = kind != CompareKind.NotEqual;
            FoldBranch(
                isTrue ? successors[0] : successors[1],
                isTrue ? successors[1] : successors[0]);
            return;
        }

        // For pointer types, compare against a null of the same pointer type
        // instead of a primitive zero to avoid Int64 → ptr conversion failures.
        var rightValue = comparisonValue.Type is AddressSpaceType
            ? Builder.CreateNull(Location, comparisonValue.Type)
            : Builder.CreatePrimitiveValue(
                Location,
                comparisonValue.BasicValueType,
                0);

        var condition = CreateCompare(
            comparisonValue,
            rightValue,
            kind,
            CompareFlags.None);
        RealizeConditionalTermination(condition, successors[0], successors[1]);
    }

    /// <summary>
    /// Realizes a conditional branch over the given targets, folding a
    /// compile-time constant condition down to an unconditional branch.
    /// </summary>
    /// <param name="condition">The condition to branch on.</param>
    /// <param name="trueTarget">
    /// The target taken when the condition holds.
    /// </param>
    /// <param name="falseTarget">
    /// The target taken when the condition fails.
    /// </param>
    /// <remarks>
    /// A constant condition selects one target statically, which strands the
    /// other. The stranded target is retired here rather than left standing:
    /// the block collection is rebuilt from successor links when the method is
    /// sealed, so a block that keeps a predecessor edge it no longer earns
    /// would drop out of the collection while the phi values of the blocks
    /// still pointing at it carried on citing it.
    /// </remarks>
    private void RealizeConditionalTermination(
        Value condition,
        BasicBlock trueTarget,
        BasicBlock falseTarget)
    {
        // Carry the same tolerances the builder applies to this pair, so a
        // partly resolved successor degrades identically whichever path
        // realizes the terminator. Without them a null target reaches
        // FoldBranch and CleanupDeadPredecessorEdge dereferences it.
        if (trueTarget is null)
            return;

        if (falseTarget is null)
        {
            Builder.CreateUnconditionalTermination(trueTarget);
            return;
        }

        if (trueTarget == falseTarget)
        {
            // Both targets alike, so neither is stranded and there is no incoming
            // edge to withdraw. Mirrors the simplification the builder applies.
            Builder.CreateUnconditionalTermination(trueTarget);
            return;
        }

        if (condition is not PrimitiveValue constant)
        {
            Builder.CreateConditionalTermination(
                condition,
                trueTarget,
                falseTarget);
            return;
        }

        // The condition is a compile-time constant, so exactly one target is
        // reachable and the other has no incoming edges left.
        bool isTrue = constant.Int1Value;
        FoldBranch(
            isTrue ? trueTarget : falseTarget,
            isTrue ? falseTarget : trueTarget);
    }

    /// <summary>
    /// Realizes an unconditional branch to the given target and retires the
    /// target that the folded branch no longer transfers control to.
    /// </summary>
    /// <param name="liveTarget">The block control transfers to.</param>
    /// <param name="deadTarget">
    /// The block control no longer reaches, and whose incoming edges must
    /// therefore be withdrawn.
    /// </param>
    private void FoldBranch(BasicBlock liveTarget, BasicBlock deadTarget)
    {
        Builder.CreateUnconditionalTermination(liveTarget);

        // Reached directly from the null-comparison delegation, which pairs the
        // two pending successors without routing through the conditional path's
        // guards. A branch that named only one target has no stranded edge to
        // withdraw, and the cleanup below would dereference the absence.
        if (deadTarget is null)
            return;

        // Degenerate fold: both pending successors named the same block, so the
        // edge just created IS the live edge. Treating it as stranded would tear
        // down the terminator moments after wiring it and retire the block if it
        // held its last incoming edge. RealizeConditionalTermination guards the
        // same coincidence before branching; this path is reached directly from
        // the null-comparison delegation, which does not route through it.
        if (liveTarget == deadTarget)
            return;

        // The CFGBuilder's SetupPredecessors wired edges from the pending
        // termination, which named both targets. Withdraw the edge to the
        // stranded target and propagate, so that blocks which lose their last
        // incoming edge are retired with it.
        CleanupDeadPredecessorEdge(Block.BasicBlock, deadTarget);
    }

    /// <summary>
    /// Cleans up predecessor edges after a branch is folded to unconditional.
    /// Removes <paramref name="source"/> from <paramref name="deadTarget"/>'s
    /// predecessors, then propagates: if a block becomes unreachable (zero
    /// predecessors and not the method entry), its own successor edges are
    /// also removed.
    /// </summary>
    /// <param name="source">The block whose branch was folded.</param>
    /// <param name="deadTarget">The target that is no longer branched to.</param>
    private static void CleanupDeadPredecessorEdge(
        BasicBlock source,
        BasicBlock deadTarget)
        => CleanupDeadPredecessorEdge(
            source, deadTarget, new HashSet<BasicBlock>());

    /// <summary>
    /// Recursive worker behind
    /// <see cref="CleanupDeadPredecessorEdge(BasicBlock,BasicBlock)"/>,
    /// threading the unwind chain so a cyclic dead subgraph terminates.
    /// </summary>
    /// <param name="source">The block whose branch was folded.</param>
    /// <param name="deadTarget">The target that is no longer branched to.</param>
    /// <param name="onPath">
    /// The chain of blocks the current cascade is unwinding through. Folding a
    /// branch can strand a block INSIDE a loop, whose back edge points straight
    /// back at it; without this record the propagation alternates between the
    /// two forever and the compiler dies on the stack. Tracking the path rather
    /// than every block ever visited keeps a diamond-shaped retirement working:
    /// a block reached by two dying predecessors is still stripped of both.
    /// </param>
    private static void CleanupDeadPredecessorEdge(
        BasicBlock source,
        BasicBlock deadTarget,
        HashSet<BasicBlock> onPath)
    {
        if (!onPath.Add(deadTarget))
            return;

        deadTarget.RemovePredecessor(source);

        // If the dead target still has other predecessors it's reachable
        // through another path — nothing more to do.
        if (deadTarget.Predecessors.Length > 0)
        {
            onPath.Remove(deadTarget);
            return;
        }

        // The block is now unreachable. Remove it as a predecessor from
        // all of its successors (propagate transitively).
        foreach (var successor in deadTarget.Successors)
            CleanupDeadPredecessorEdge(deadTarget, successor, onPath);

        onPath.Remove(deadTarget);
    }

    /// <summary>
    /// Make a true branch.
    /// </summary>
    private void MakeBranchTrue() => MakeIntrinsicBranch(CompareKind.NotEqual);

    /// <summary>
    /// Make a false branch.
    /// </summary>
    private void MakeBranchFalse() => MakeIntrinsicBranch(CompareKind.Equal);

    /// <summary>
    /// Realizes a switch instruction.
    /// </summary>
    /// <param name="branchTargets">All switch branch targets.</param>
    private void MakeSwitch(ILInstructionBranchTargets branchTargets)
    {
        var successors = Block.GetPendingSuccessors(branchTargets.Count);

        var switchValue = Block.PopInt(Location, ConvertFlags.TargetUnsigned);

        // Create switch termination with default (first) and cases (rest)
        var switchBuilder = Builder.CreateSwitchTermination(
            switchValue,
            capacity: successors.Length);
        switchBuilder.AddDefault(successors[0]);
        for (int i = 1; i < successors.Length; i++)
            switchBuilder.AddCase(successors[i]);
        switchBuilder.Seal();
    }
}

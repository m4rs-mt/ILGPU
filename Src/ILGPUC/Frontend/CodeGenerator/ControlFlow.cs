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

using ILGPU.Resources;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Util;
using System;
using System.Collections.Generic;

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
        {
            Builder.CreateReturnTermination();
            return;
        }

        // Byte and ushort values are returned as the results of unsigned
        // conversions, such as the truncation of a zero-extended byte value, so
        // that the returned value keeps its unsigned type
        var returnValue = Block.Pop(
            returnType,
            Method.GetReturnType().ToTargetUnsignedFlags());
        Builder.CreateReturnTermination(returnValue);
        _returns.Add((Builder, Location));
    }

    /// <summary>
    /// Rejects returned addresses of local variables of this method, which no longer
    /// exist once the method returns. This is checked before any method is inlined,
    /// which would move the variable into the caller and hide the error. The returned
    /// values are verified once all blocks are sealed, so that returned phis and
    /// selects of addresses (such as <c>return ref (c ? ref a : ref b)</c>) are
    /// followed to their operands.
    /// </summary>
    /// <remarks>
    /// Addresses that are stored to memory and loaded again, or that are passed
    /// through a call, are not tracked.
    /// </remarks>
    private void VerifyNoReturnedLocalAddresses()
    {
        var visited = new HashSet<Value>();
        foreach (var (block, location) in _returns)
        {
            if (block.TerminationValue is not { } returnValue)
                continue;

            visited.Clear();
            if (FindLocalAddress(returnValue, visited) is not { } alloca)
                continue;

            string message = _staticFieldAllocas.Contains(alloca)
                ? ErrorMessages.KernelDiagnosticReturnedStaticFieldAddress
                : ErrorMessages.KernelDiagnosticReturnedLocalAddress;
            throw new KernelCompilationException(
                KernelDiagnostic.UnsupportedConstructId,
                string.Format(message, Method.GetDisplayName()),
                returnValue is not (PhiValue or Predicate) &&
                returnValue.Location.IsKnown
                    ? returnValue.Location
                    : location);
        }
    }

    /// <summary>
    /// Finds the alloca of a local variable, a parameter whose address is taken, or
    /// a static field copy that the given value points into, including the address of
    /// a field or an element of it, in any address space and as a pointer to any
    /// type. Phis and selects are searched in all of their operands.
    /// </summary>
    /// <remarks>
    /// The storage of boxed values and other temporaries is not reported: a
    /// boxed value is an object, which a helper cannot return because kernels
    /// support no class types (see
    /// <c>KernelDiagnosticTests.ReturnedBox_FailsBuild</c>).
    /// </remarks>
    /// <param name="value">The value to test.</param>
    /// <param name="visited">The values visited so far.</param>
    /// <returns>The alloca, or null if the value is not a local address.</returns>
    private Value? FindLocalAddress(Value value, HashSet<Value> visited)
    {
        if (!visited.Add(value))
            return null;
        switch (value)
        {
            case Alloca:
                return _variableAllocas.Contains(value) ||
                    _staticFieldAllocas.Contains(value)
                    ? value
                    : null;
            case LoadFieldAddress address:
                return FindLocalAddress(address.Source, visited);
            case LoadElementAddress address:
                return FindLocalAddress(address.Source, visited);
            case BaseAddressSpaceCast cast:
                return FindLocalAddress(cast.Source, visited);
            case PhiValue phi:
                foreach (var argument in phi.Arguments)
                {
                    if (FindLocalAddress(argument, visited) is { } found)
                        return found;
                }
                return null;
            case Predicate predicate:
                return FindLocalAddress(predicate.TrueValue, visited) ??
                    FindLocalAddress(predicate.FalseValue, visited);
            default:
                return null;
        }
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
        CreateConditionalBranch(condition, successors[0], successors[1]);
    }

    /// <summary>
    /// Make an intrinsic branch.
    /// </summary>
    /// <param name="kind">The current compare kind.</param>
    private void MakeIntrinsicBranch(CompareKind kind)
    {
        // The null test of a fixed statement on an array branches to the same
        // null pointer as its test for an empty array that follows. The null
        // test always falls through to the test for an empty array (its length
        // is 0), which gives the same result for a null array and keeps the
        // result of the statement.
        bool isFixedArrayNullTest = IsFixedArrayNullTest();
        var comparisonValue = isFixedArrayNullTest
            ? Block.Pop()
            : Block.PopCompareValue(Location, ConvertFlags.None);

        var successors = Block.GetPendingSuccessors(2);

        // A boxed value type is never null (Roslyn tests "box !!T; brtrue" to
        // find out whether T is a reference type), and neither is the array of
        // a fixed statement (see above)
        if (isFixedArrayNullTest || _boxedTypes.ContainsKey(comparisonValue))
        {
            FoldConstantBranch(successors, kind == CompareKind.NotEqual);
            return;
        }

        // A boxed Nullable<T> is null exactly if the value has no value
        if (_boxedNullables.TryGetValue(comparisonValue, out var boxedNullable))
            comparisonValue = boxedNullable.HasValue;

        // Delegate caching pattern: the delegate caches generated by the C#
        // compiler are empty in kernel code (see _delegateCacheLoads), and
        // other null constants are null as well: `null != null` is always
        // false. Fold directly to an unconditional branch and clean up the
        // dead target's predecessor edges.
        bool isCacheLoad = _delegateCacheLoads.Contains(comparisonValue);
        if (!isCacheLoad)
            VerifyNoDelegateNullTest(comparisonValue);
        if (isCacheLoad || comparisonValue is NullValue)
        {
            // brtrue (NotEqual): null != 0 -> false -> take false branch
            // brfalse (Equal): null == 0 -> true -> take true branch
            FoldConstantBranch(successors, kind != CompareKind.NotEqual);
            return;
        }

        // For pointer types, compare against a null of the same pointer type
        // instead of a primitive zero to avoid Int64 → ptr conversion failures.
        // Arrays are compared with the null array.
        var rightValue = comparisonValue.Type is AddressSpaceType or ArrayType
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
        CreateConditionalBranch(condition, successors[0], successors[1]);
    }

    /// <summary>
    /// Folds a branch whose outcome is known to the first (<paramref name="taken"/>)
    /// or the second target. The CFGBuilder's SetupPredecessors wired the edges
    /// based on the pending termination, which included both targets, so the dead
    /// edge and every block that becomes unreachable are removed; if the branch
    /// cannot be folded, a conditional termination on the constant is created
    /// that later passes fold.
    /// </summary>
    /// <param name="successors">The pending successors of the branch.</param>
    /// <param name="taken">True if the first successor is taken.</param>
    private void FoldConstantBranch(ReadOnlySpan<BasicBlock> successors, bool taken)
    {
        if (TryFoldBranch(
            taken ? successors[0] : successors[1],
            taken ? successors[1] : successors[0]))
        {
            return;
        }
        Builder.CreateUnfoldedConditionalTermination(
            Builder.CreatePrimitiveValue(Location, taken),
            successors[0],
            successors[1]);
    }

    /// <summary>
    /// Returns true if the current branch is the null test of a fixed statement
    /// on an array, which C# emits as <c>dup; stloc pinned; brfalse</c>
    /// followed by a test for an empty array:
    /// <c>p = array == null || array.Length == 0 ? null : &amp;array[0]</c>.
    /// </summary>
    private bool IsFixedArrayNullTest()
    {
        int index = CurrentInstructionIndex;
        if (index - 2 < Block.InstructionOffset ||
            Block.PeekType(Location) is not ArrayType ||
            DisassembledMethod[index - 2].InstructionType != ILInstructionType.Dup)
        {
            return false;
        }
        var store = DisassembledMethod[index - 1];
        return store.InstructionType == ILInstructionType.Stloc &&
            _pinnedArrayLocals.Contains(new VariableRef(
                store.GetArgumentAs<int>(),
                VariableRefType.Local));
    }

    /// <summary>
    /// Creates a conditional branch. A constant condition (e.g. the
    /// <c>ldc.i4.1; brtrue</c> sequences that debug builds emit around switch
    /// expressions) is folded to an unconditional branch, and the dead edge is
    /// removed so that the dead target no longer counts as a predecessor.
    /// Otherwise SSA construction would still feed phis from the unreachable
    /// block, which is never sealed.
    /// </summary>
    /// <param name="condition">The branch condition.</param>
    /// <param name="trueTarget">The target if the condition holds.</param>
    /// <param name="falseTarget">The target otherwise.</param>
    private void CreateConditionalBranch(
        Value condition,
        BasicBlock trueTarget,
        BasicBlock falseTarget)
    {
        if (condition is PrimitiveValue primitive && trueTarget != falseTarget)
        {
            bool isTrue = primitive.Int1Value;
            var liveTarget = isTrue ? trueTarget : falseTarget;
            var deadTarget = isTrue ? falseTarget : trueTarget;
            if (TryFoldBranch(liveTarget, deadTarget))
                return;
            Builder.CreateUnfoldedConditionalTermination(
                condition,
                trueTarget,
                falseTarget);
            return;
        }

        Builder.CreateConditionalTermination(condition, trueTarget, falseTarget);
    }

    /// <summary>
    /// Replaces the pending branch of the current block by an unconditional
    /// branch to <paramref name="liveTarget"/>, removes the edge to
    /// <paramref name="deadTarget"/> and prunes every block that becomes
    /// unreachable.
    /// </summary>
    /// <param name="liveTarget">The target that is still branched to.</param>
    /// <param name="deadTarget">The target that is no longer branched to.</param>
    /// <returns>
    /// False if the branch was not folded because the method has irreducible
    /// control flow (C# <c>goto</c> into a loop). There, reverse post order does
    /// not process all predecessors of a block first, so a fold could leave a
    /// reachable block whose only remaining predecessor has not been processed,
    /// or make an already processed block unreachable. The caller then emits the
    /// conditional branch, which later passes fold.
    /// </returns>
    private bool TryFoldBranch(BasicBlock liveTarget, BasicBlock deadTarget)
    {
        if (IsIrreducible)
            return false;
        Builder.CreateUnconditionalTermination(liveTarget);
        deadTarget.RemovePredecessor(Block.BasicBlock);
        PruneUnreachableBlocks();
        return true;
    }

    /// <summary>
    /// Returns true if the method has irreducible control flow: a retreating
    /// edge (to a block earlier in reverse post order) whose target does not
    /// dominate its source. Computed once, on the control flow of the IL.
    /// </summary>
    private bool IsIrreducible => _isIrreducible ??= ComputeIsIrreducible();

    /// <summary>
    /// Computes <see cref="IsIrreducible"/> with the iterative dominator algorithm
    /// of Cooper, Harvey and Kennedy over the blocks in reverse post order.
    /// </summary>
    private bool ComputeIsIrreducible()
    {
        var order = new Dictionary<BasicBlock, int>(ReferenceEqualityComparer.Instance);
        var blocks = new List<BasicBlock>();
        foreach (BasicBlock block in _cfgBuilder.Blocks)
        {
            order[block] = blocks.Count;
            blocks.Add(block);
        }

        var idom = new int[blocks.Count];
        Array.Fill(idom, -1);
        idom[0] = 0;
        int Intersect(int a, int b)
        {
            while (a != b)
            {
                while (a > b)
                    a = idom[a];
                while (b > a)
                    b = idom[b];
            }
            return a;
        }

        bool changed = true;
        while (changed)
        {
            changed = false;
            for (int i = 1; i < blocks.Count; ++i)
            {
                int newIdom = -1;
                foreach (var predecessor in blocks[i].Predecessors)
                {
                    if (!order.TryGetValue(predecessor, out int p) || idom[p] < 0)
                        continue;
                    newIdom = newIdom < 0 ? p : Intersect(p, newIdom);
                }
                if (newIdom >= 0 && idom[i] != newIdom)
                {
                    idom[i] = newIdom;
                    changed = true;
                }
            }
        }

        bool Dominates(int dominator, int block)
        {
            while (block != dominator && idom[block] >= 0 && idom[block] != block)
                block = idom[block];
            return block == dominator;
        }

        for (int i = 0; i < blocks.Count; ++i)
        {
            foreach (var successor in blocks[i].Successors)
            {
                if (order.TryGetValue(successor, out int target) &&
                    target <= i &&
                    !Dominates(target, i))
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Finds the blocks that can no longer be reached from the entry block and
    /// removes them as predecessors of their successors, so that SSA
    /// construction neither waits for them nor feeds phis from them, and code
    /// generation skips them before anything they contain is rejected.
    /// </summary>
    /// <remarks>
    /// Reachability is computed by a forward walk from the entry block, because
    /// counting predecessors misses dead cycles: the latch of an unreachable loop
    /// keeps its header alive. Processed blocks contribute the successors of
    /// their emitted terminator, the others those of their pending terminator.
    /// Blocks that were already processed are always reachable, since the
    /// blocks are processed in reverse post order.
    /// </remarks>
    private void PruneUnreachableBlocks()
    {
        var reachable = new HashSet<BasicBlock>(ReferenceEqualityComparer.Instance);
        var workList = new Stack<BasicBlock>();
        reachable.Add(EntryBlock.BasicBlock);
        workList.Push(EntryBlock.BasicBlock);
        while (workList.Count > 0)
        {
            var current = workList.Pop();
            foreach (var successor in current.Successors)
            {
                if (reachable.Add(successor))
                    workList.Push(successor);
            }
        }

        foreach (BasicBlock block in _cfgBuilder.Blocks)
        {
            if (reachable.Contains(block) || !_unreachableBlocks.Add(block))
                continue;
            foreach (var successor in block.Successors)
                successor.RemovePredecessor(block);
        }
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

        // A constant selector (e.g. a folded type test) has a single live target
        if (switchValue is PrimitiveValue constant)
        {
            // IL compares the selector as an unsigned integer
            ulong index = constant.BasicValueType == BasicValueType.Int64
                ? (ulong)constant.Int64Value
                : (uint)constant.Int32Value;
            int liveIndex = index < (ulong)(successors.Length - 1)
                ? (int)index + 1
                : 0;
            var liveTarget = successors[liveIndex];
            var current = Block.BasicBlock;
            if (IsIrreducible)
                goto EmitSwitch;
            Builder.CreateUnconditionalTermination(liveTarget);
            for (int i = 0; i < successors.Length; ++i)
            {
                if (i != liveIndex)
                    successors[i].RemovePredecessor(current);
            }
            PruneUnreachableBlocks();
            return;
        }

    EmitSwitch:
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

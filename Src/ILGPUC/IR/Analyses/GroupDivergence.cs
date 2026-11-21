// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GroupDivergence.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System.Collections.Generic;

namespace ILGPUC.IR.Analyses;

/// <summary>
/// Finds the blocks of a kernel that the threads of a group may reach a
/// different number of times, because a branch whose condition may differ
/// between the threads of a group, such as an early return of the threads
/// beyond an extent, decides whether a thread reaches them before the branches
/// join again or the kernel returns.
/// </summary>
/// <remarks>
/// The analysis is conservative: a condition is the same for all threads of a
/// group only if it depends on constants, the parameters of the kernel after
/// its index, the grid index (<c>Grid.Index</c> and the grid index of a
/// <c>KernelIndex</c> parameter), the grid and group dimensions, the group thread
/// count, and the values of phis that only such values and branches reach. Every
/// other value, such as a thread index (including the group index of a
/// <c>KernelIndex</c>), a load or a call, may differ.
/// </remarks>
sealed class GroupDivergence
{
    /// <summary>
    /// The conditional and switch blocks whose condition may differ between the
    /// threads of a group.
    /// </summary>
    private readonly HashSet<BasicBlock> _divergentBranches = [];

    /// <summary>
    /// The blocks between a divergent branch and its immediate post dominator,
    /// which only some threads of a group may reach.
    /// </summary>
    private readonly HashSet<BasicBlock> _divergentBlocks = [];

    /// <summary>
    /// The blocks whose phis may join different values from the paths of a
    /// divergent branch: the divergent blocks and the post dominators of the
    /// divergent branches.
    /// </summary>
    private readonly HashSet<BasicBlock> _joinBlocks = [];

    /// <summary>
    /// The values that may differ between the threads of a group.
    /// </summary>
    private readonly HashSet<Value> _divergentValues = [];

    /// <summary>
    /// Analyzes the given kernel.
    /// </summary>
    /// <param name="method">The entry point of the kernel.</param>
    public GroupDivergence(Method method)
    {
        var postDominators = method.Blocks.CreatePostDominators();
        bool changed;
        do
        {
            changed = false;
            UpdateDivergentValues(method);
            foreach (var block in method.Blocks)
            {
                if (block.TerminationKind is not (BlockTerminationKind.Conditional or
                    BlockTerminationKind.Switch) ||
                    _divergentBranches.Contains(block) ||
                    !_divergentValues.Contains(block.TerminationCondition!))
                {
                    continue;
                }

                _divergentBranches.Add(block);
                AddRegion(block, postDominators.GetImmediateDominator(block));
                changed = true;
            }
        }
        while (changed);
    }

    /// <summary>
    /// Returns true if all threads of a group reach the given block equally
    /// often, provided that they all start the kernel.
    /// </summary>
    /// <param name="block">The block.</param>
    public bool IsReachedByAllThreads(BasicBlock block) =>
        !_divergentBlocks.Contains(block);

    /// <summary>
    /// Adds the blocks that the successors of the given divergent branch reach
    /// before its post dominator to the divergent blocks.
    /// </summary>
    private void AddRegion(BasicBlock branch, BasicBlock postDominator)
    {
        _joinBlocks.Add(postDominator);
        var visited = new HashSet<BasicBlock>();
        var worklist = new Stack<BasicBlock>();
        foreach (var successor in branch.Successors)
            worklist.Push(successor);
        while (worklist.TryPop(out var block))
        {
            if (block == postDominator || !visited.Add(block))
                continue;
            _divergentBlocks.Add(block);
            _joinBlocks.Add(block);
            foreach (var successor in block.Successors)
                worklist.Push(successor);
        }
    }

    /// <summary>
    /// Marks the branch conditions that may differ between the threads of a
    /// group, and the values they depend on, as divergent: starts from the
    /// assumption that the values that may be the same are the same, and marks
    /// the values that depend on divergent values until no value changes.
    /// </summary>
    private void UpdateDivergentValues(Method method)
    {
        var values = new List<Value>();
        var visited = new HashSet<Value>();
        var worklist = new Stack<Value>();
        foreach (var block in method.Blocks)
        {
            if (block.TerminationCondition is { } condition)
                worklist.Push(condition);
        }
        while (worklist.TryPop(out var value))
        {
            if (!visited.Add(value))
                continue;
            values.Add(value);
            foreach (var operand in GetOperands(value))
                worklist.Push(operand);
        }

        bool changed;
        do
        {
            changed = false;
            foreach (var value in values)
            {
                if (!_divergentValues.Contains(value) && IsDivergent(value))
                {
                    _divergentValues.Add(value);
                    changed = true;
                }
            }
        }
        while (changed);
    }

    /// <summary>
    /// Returns the operands that decide whether the given value may differ
    /// between the threads of a group.
    /// </summary>
    private static Value[] GetOperands(Value value) =>
        value switch
        {
            UnaryArithmeticValue unary => [unary.Value],
            BinaryArithmeticValue binary => [binary.Left, binary.Right],
            TernaryArithmeticValue ternary =>
                [ternary.First, ternary.Second, ternary.Third],
            CompareValue compare => [compare.Left, compare.Right],
            ConvertValue convert => [convert.Value],
            CastValue cast => [cast.Source],
            Predicate predicate =>
                [predicate.Condition, predicate.TrueValue, predicate.FalseValue],
            GetViewLength length => [length.Source],
            PhiValue phi => phi.Arguments.ToArray(),
            _ => [],
        };

    /// <summary>
    /// Returns true if the given value may differ between the threads of a
    /// group, given the values and blocks found divergent so far.
    /// </summary>
    private bool IsDivergent(Value value)
    {
        switch (value)
        {
            case PrimitiveValue or NullValue or GridIndexValue or GridDimensionValue
                or GroupDimensionValue or GroupThreadCountValue or AcceleratorTypeValue
                or FastMathValue or FlushToZeroValue or AcceleratorArchitectureValue:
                return false;
            case Parameter parameter:
                // The first parameter of a kernel may be the index of the thread
                return parameter.Index < 1 ||
                    parameter.Type is not (PrimitiveType or ViewType);
            case GetField getField:
                // The grid index of the kernel index is the index of the group
                // that all of its threads share
                return !IsGridIndexOfKernelIndex(getField);
            case PhiValue phi when _joinBlocks.Contains(phi.BasicBlock):
                return true;
            case UnaryArithmeticValue or BinaryArithmeticValue or
                TernaryArithmeticValue or CompareValue or ConvertValue or CastValue or
                Predicate or GetViewLength or PhiValue:
                foreach (var operand in GetOperands(value))
                {
                    if (_divergentValues.Contains(operand))
                        return true;
                }
                return false;
            default:
                return true;
        }
    }

    /// <summary>
    /// Returns true if the given field access reads the grid index of the
    /// <c>KernelIndex</c> parameter of the kernel, which is the same for all
    /// threads of a group (unlike its group index). The parameter has the shape
    /// of <c>ILGPU.KernelIndex</c>, <c>{ long GridIndex, int GroupIndex }</c>.
    /// </summary>
    private static bool IsGridIndexOfKernelIndex(GetField getField) =>
        getField.Source is Parameter { Index: 0, Type: StructureType type } &&
        type.NumFields == 2 &&
        type.Fields[0] is PrimitiveType { BasicValueType: BasicValueType.Int64 } &&
        type.Fields[1] is PrimitiveType { BasicValueType: BasicValueType.Int32 } &&
        getField.FieldSpan.Index == 0 &&
        getField.FieldSpan.Span == 1;
}

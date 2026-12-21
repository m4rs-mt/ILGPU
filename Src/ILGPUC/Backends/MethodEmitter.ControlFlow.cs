// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MethodEmitter.ControlFlow.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using static ILGPUC.Backends.StructuredControlFlow;

namespace ILGPUC.Backends;

partial class MethodEmitter
{
    #region Nested Types

    /// <summary>
    /// The kinds of breakable constructs in the emitted code.
    /// </summary>
    private enum ConstructKind
    {
        /// <summary>
        /// A <c>while (true)</c>, <c>while (cond)</c> or
        /// <c>do { } while (cond)</c> loop.
        /// </summary>
        Loop,

        /// <summary>
        /// A <c>do { } while (false)</c> region.
        /// </summary>
        Region,

        /// <summary>
        /// A <c>switch</c> statement.
        /// </summary>
        Switch,
    }

    /// <summary>
    /// A breakable construct enclosing the code being emitted.
    /// </summary>
    /// <param name="kind">The construct kind.</param>
    /// <param name="breakTarget">
    /// The jump target reached by a <c>break</c> out of this construct, or null
    /// if leaving the construct does not reach a jump target.
    /// </param>
    /// <param name="header">The loop header, for loops.</param>
    private sealed class Construct(
        ConstructKind kind,
        JumpTarget? breakTarget,
        BasicBlock? header = null)
    {
        public ConstructKind Kind { get; } = kind;
        public JumpTarget? BreakTarget { get; } = breakTarget;
        public BasicBlock? Header { get; } = header;

        /// <summary>
        /// The jump targets of jumps that left this construct through the jump
        /// variable and must be dispatched right after it.
        /// </summary>
        public List<JumpTarget> Pending { get; } = [];
    }

    #endregion

    #region Instance

    private readonly List<Construct> _constructs = [];
    private readonly List<LabeledNode> _labeledNodes = [];
    private readonly Dictionary<JumpTarget, int> _jumpIds = [];
    private CodePlacement? _placement;
    private string _jumpVariable = string.Empty;
    private bool _printing;
    private bool _materialized;
    private bool _usesJumpVariable;
    private IfNode? _latchTest;
    private readonly List<JumpNode> _indirectJumps = [];
    private readonly List<BasicBlock> _interveningBlocks = [];
    private int _jumpStatements;
    private int _regions;
    private bool _resolving;
    private bool _unreachable;

    #endregion

    #region Structured Control Flow

    /// <summary>
    /// Emits the structured statements of a method.
    /// </summary>
    /// <remarks>
    /// The statement tree is walked until the set of regions that need a
    /// breakable construct is stable, and printed afterwards. Jumps that
    /// cannot be expressed by a single <c>break</c> or <c>continue</c> store
    /// their target in a jump variable, leave the innermost construct, and are
    /// dispatched after each construct they leave.
    /// </remarks>
    private void EmitStructuredControlFlow(
        StructuredControlFlow controlFlow,
        CodePlacement placement)
    {
        _placement = placement;
        _jumpIds.Clear();
        _printing = false;

        var tree = BuildTree(controlFlow);

        if (_usesJumpVariable)
        {
            _jumpVariable = $"_jump{_emitterLocalId++}";
            context.WriteLine($"int {_jumpVariable} = 0;");
        }

        _printing = true;
        WalkTree(tree);
        _printing = false;
        _placement = null;
    }

    /// <summary>
    /// The maximum number of statements of a block that is duplicated. A larger
    /// block is never duplicated, so the jumps that reach it stay as they are.
    /// </summary>
    private const int MaxDuplicatedBlockSize = 4;

    /// <summary>
    /// The maximum number of statements that the copies of the target of an
    /// inlined edge add to the tree. A trial that exceeds it is discarded, so
    /// that its jumps stay (expressed by regions and the jump variable).
    /// </summary>
    private const int MaxDuplicatedStatements = 16;

    /// <summary>
    /// The maximum number of duplication trials of one search. The search then
    /// stops with the best tree it has found.
    /// </summary>
    private const int MaxDuplicationTrials = 32;

    /// <summary>
    /// The maximum number of times the jumps added by duplicated code are
    /// replaced by duplicated blocks in turn. The jumps that remain after the
    /// last round stay as they are.
    /// </summary>
    private const int MaxDuplicationDepth = 4;

    /// <summary>
    /// The cost of the jumps of a statement tree: the number of statements
    /// using the jump variable, and the number of regions.
    /// </summary>
    private readonly record struct JumpCost(int JumpStatements, int Regions)
        : IComparable<JumpCost>
    {
        public int CompareTo(JumpCost other) =>
            JumpStatements != other.JumpStatements
                ? JumpStatements.CompareTo(other.JumpStatements)
                : Regions.CompareTo(other.Regions);
    }

    /// <summary>
    /// Builds the statement tree of a method and resolves its regions.
    /// </summary>
    /// <remarks>
    /// A jump that needs a region or the jump variable is removed by
    /// duplicating small blocks: either its target is inlined at the edge of
    /// the jump, or a follow block whose code lies between the jump and its
    /// target is inlined at all of its edges, so that the jump reaches its
    /// target by falling through. The tree is rebuilt with the inlined blocks,
    /// and with the jumps their code adds removed in the same way. A change is
    /// kept only if it lowers the jump cost of the tree, so blocks are only
    /// duplicated where this removes jumps. Duplicating a block is bounded by
    /// <see cref="MaxDuplicatedStatements"/>.
    ///
    /// The first search keeps the first change that lowers the jump cost. If
    /// it leaves jumps or duplicates code, a second search compares all
    /// changes and keeps the one with the lowest jump cost that duplicates the
    /// least code (see <see cref="GetDuplicationWeight"/>), so that a store
    /// in a merge block is shared if duplicating the smaller blocks in front
    /// of it removes the same jumps. The second result is used only if it has
    /// a lower jump cost, or the same cost and less duplicated code.
    /// </remarks>
    private Node BuildTree(StructuredControlFlow controlFlow)
    {
        var inlined = controlFlow.InlinedEdges;
        var sizes = new Dictionary<BasicBlock, int>();
        bool CanDuplicate(BasicBlock block)
        {
            if (!controlFlow.IsDuplicable(block))
                return false;
            if (!sizes.TryGetValue(block, out int size))
            {
                size = CountStatements(controlFlow, block);
                sizes.Add(block, size);
            }
            return size <= MaxDuplicatedBlockSize;
        }

        // Each candidate is identified by an edge (or by (block, block) for
        // all edges of a block) and lists the edges to inline
        List<((BasicBlock, BasicBlock) Key, List<(BasicBlock, BasicBlock)> Edges)>
            GetCandidates()
        {
            var candidates =
                new List<((BasicBlock, BasicBlock), List<(BasicBlock, BasicBlock)>)>();
            void Add((BasicBlock, BasicBlock) key, List<(BasicBlock, BasicBlock)> edges)
            {
                edges.RemoveAll(inlined.Contains);
                if (edges.Count > 0
                    && !candidates.Exists(c => c.Item1 == key))
                {
                    candidates.Add((key, edges));
                }
            }
            foreach (var jump in _indirectJumps)
            {
                var target = jump.Target.Block;
                if (!jump.Target.IsContinue && CanDuplicate(target))
                    Add((jump.Source, target), [(jump.Source, target)]);
            }
            foreach (var block in _interveningBlocks)
            {
                if (CanDuplicate(block))
                    Add((block, block), controlFlow.GetEntryEdges(block));
            }
            return candidates;
        }

        // Evaluates one candidate: inlines its edges and, for the jumps the
        // inlined code adds, either their targets or (preferFollows) the
        // follow blocks between jumps and their targets. Every edge of the
        // trial is checked in a resolved tree, and all edges are removed again
        bool TryTrial(
            List<(BasicBlock Source, BasicBlock Target)> edges,
            bool preferFollows,
            HashSet<(BasicBlock, BasicBlock)> startKeys,
            out List<(BasicBlock Source, BasicBlock Target)> trial,
            out JumpCost trialCost,
            out int trialWeight)
        {
            trial = new List<(BasicBlock Source, BasicBlock Target)>(edges);
            trialCost = default;
            trialWeight = 0;
            inlined.UnionWith(edges);
            try
            {
                for (int depth = 0; depth < MaxDuplicationDepth; ++depth)
                {
                    var tree = controlFlow.BuildTree();
                    var counts = CountBlocks(tree);
                    foreach (var e in trial)
                    {
                        if ((counts.GetValueOrDefault(e.Target) - 1) * sizes[e.Target]
                            > MaxDuplicatedStatements)
                        {
                            return false;
                        }
                    }
                    if (!TryResolveTree(tree, out trialCost))
                        return false;
                    trialWeight = GetDuplicationWeight(controlFlow, counts);
                    if (depth + 1 >= MaxDuplicationDepth)
                        break;
                    var targets = new List<(BasicBlock Source, BasicBlock Target)>();
                    var follows = new List<(BasicBlock Source, BasicBlock Target)>();
                    foreach (var (other, otherEdges) in GetCandidates())
                    {
                        if (other.Item1 == other.Item2)
                            follows.AddRange(otherEdges);
                        else if (!startKeys.Contains(other))
                            targets.AddRange(otherEdges);
                    }
                    var added = preferFollows && follows.Count > 0 ? follows : targets;
                    if (added.Count < 1)
                        break;
                    trial.AddRange(added);
                    inlined.UnionWith(added);
                }
                return true;
            }
            finally
            {
                foreach (var edge in trial)
                    inlined.Remove(edge);
            }
        }

        // A greedy search from the tree without inlined edges. Without
        // compareAll, it keeps the first trial that lowers the jump cost, with
        // the targets of added jumps inlined. With compareAll, it tries every
        // candidate with both ways of removing added jumps, and keeps the
        // trial with the lowest jump cost and then the least duplicated code
        (HashSet<(BasicBlock, BasicBlock)> Edges, JumpCost Cost, int Weight)
            Search(bool compareAll)
        {
            inlined.Clear();
            ResolveTree(controlFlow.BuildTree(), out var cost);
            int weight = 0;
            var failed = new HashSet<(BasicBlock, BasicBlock)>();
            for (int trials = 0; trials < MaxDuplicationTrials;)
            {
                var candidates = GetCandidates();
                candidates.RemoveAll(c => failed.Contains(c.Key));
                if (candidates.Count < 1)
                    break;
                var startKeys = new HashSet<(BasicBlock, BasicBlock)>();
                foreach (var (key, _) in candidates)
                    startKeys.Add(key);

                List<(BasicBlock Source, BasicBlock Target)>? best = null;
                var bestCost = cost;
                int bestWeight = 0;
                foreach (var (key, edges) in candidates)
                {
                    foreach (bool preferFollows in compareAll
                        ? new[] { false, true }
                        : new[] { false })
                    {
                        if (trials >= MaxDuplicationTrials)
                            break;
                        ++trials;
                        if (!TryTrial(edges, preferFollows, startKeys,
                                out var trial, out var trialCost, out int trialWeight)
                            || trialCost.CompareTo(cost) >= 0)
                        {
                            if (!compareAll)
                                failed.Add(key);
                            continue;
                        }
                        int byCost = trialCost.CompareTo(bestCost);
                        if (best is null
                            || byCost < 0
                            || byCost == 0 && trialWeight < bestWeight)
                        {
                            best = trial;
                            bestCost = trialCost;
                            bestWeight = trialWeight;
                        }
                    }
                    if (!compareAll && best is not null)
                        break;
                }
                if (best is null)
                    break;
                inlined.UnionWith(best);
                cost = bestCost;
                weight = bestWeight;

                // The walk state of the last trial belongs to a different
                // tree, so resolve the committed tree again before the next
                // round reads its jumps and intervening blocks
                ResolveTree(controlFlow.BuildTree(), out _);
            }
            return ([.. inlined], cost, weight);
        }

        // Keep the result with the lowest jump cost, then the least
        // duplicated code, then the first search
        var first = Search(compareAll: false);
        var chosen = first;
        if (first.Cost.JumpStatements > 0
            || first.Cost.Regions > 0
            || first.Weight > 0)
        {
            var second = Search(compareAll: true);
            int byCost = second.Cost.CompareTo(first.Cost);
            if (byCost < 0 || byCost == 0 && second.Weight < first.Weight)
                chosen = second;
        }
        inlined.Clear();
        inlined.UnionWith(chosen.Edges);

        // Number the jump targets of the final tree only
        _jumpIds.Clear();
        var result = controlFlow.BuildTree();
        ResolveTree(result, out _);
        return result;
    }

    /// <summary>
    /// Walks the given statement tree until the set of regions that need a
    /// breakable construct is stable, or returns false if a jump in the tree
    /// cannot reach its target.
    /// </summary>
    private bool TryResolveTree(Node tree, out JumpCost cost)
    {
        _resolving = true;
        try
        {
            ResolveTree(tree, out cost);
            return !_unreachable;
        }
        finally
        {
            _resolving = false;
            _unreachable = false;
        }
    }

    /// <summary>
    /// Walks the given statement tree until the set of regions that need a
    /// breakable construct is stable.
    /// </summary>
    /// <param name="tree">The statement tree.</param>
    /// <param name="cost">The jump cost of the resolved tree.</param>
    /// <returns>The given tree.</returns>
    private Node ResolveTree(Node tree, out JumpCost cost)
    {
        do
        {
            if (_unreachable)
                break;
            _materialized = false;
            _usesJumpVariable = false;
            _indirectJumps.Clear();
            _interveningBlocks.Clear();
            _jumpStatements = 0;
            _regions = 0;
            WalkTree(tree);
        }
        while (_materialized);
        cost = new JumpCost(_jumpStatements, _regions);
        return tree;
    }

    /// <summary>
    /// Returns the number of times each block occurs in the given tree.
    /// </summary>
    private static Dictionary<BasicBlock, int> CountBlocks(Node tree)
    {
        // Visits the statements in order, the next one on top of the stack
        var counts = new Dictionary<BasicBlock, int>();
        var pending = new Stack<Node>();
        pending.Push(tree);
        while (pending.TryPop(out var node))
        {
            switch (node)
            {
                case SequenceNode sequence:
                    for (int i = sequence.Nodes.Count - 1; i >= 0; --i)
                        pending.Push(sequence.Nodes[i]);
                    break;
                case BlockNode block:
                    counts.TryGetValue(block.Block, out int count);
                    counts[block.Block] = count + 1;
                    break;
                case IfNode ifNode:
                    pending.Push(ifNode.FalseNode);
                    pending.Push(ifNode.TrueNode);
                    break;
                case SwitchNode switchNode:
                    pending.Push(switchNode.DefaultNode);
                    for (int i = switchNode.Cases.Count - 1; i >= 0; --i)
                        pending.Push(switchNode.Cases[i].Body);
                    break;
                case LoopNode loop:
                    pending.Push(loop.Body);
                    break;
                case LabeledNode labeled:
                    pending.Push(labeled.Body);
                    break;
            }
        }
        return counts;
    }

    /// <summary>
    /// Returns the weighted size of the code duplicated in a tree with the
    /// given block counts: stores and atomics weigh most, as backend compilers
    /// do not merge their copies again, then other statements, then phi copies
    /// (more if their argument is computed inline).
    /// </summary>
    private int GetDuplicationWeight(
        StructuredControlFlow controlFlow,
        Dictionary<BasicBlock, int> counts)
    {
        int weight = 0;
        foreach (var (block, count) in counts)
        {
            if (count < 2)
                continue;
            int size = 0;
            foreach (var value in _placement.AsNotNull().GetPlacedBlock(block))
            {
                switch (value)
                {
                    case PhiValue:
                        break;
                    case PureValue:
                        if (context.NeedsVariable(value))
                            size += 2;
                        break;
                    case Store:
                    case AtomicValue:
                        size += 4;
                        break;
                    default:
                        size += 2;
                        break;
                }
            }
            foreach (var (source, target) in controlFlow.GetOutgoingEdges(block))
            {
                foreach (var (_, argument) in GetEdgeCopies(source, target))
                {
                    size += argument is PureValue and not PrimitiveValue
                        && !context.NeedsVariable(argument) ? 2 : 1;
                }
            }
            weight += (count - 1) * size;
        }
        return weight;
    }

    /// <summary>
    /// Returns the number of statements <see cref="EmitBasicBlock"/> and the
    /// phi copies of its outgoing edges emit for the given block, not
    /// counting its return statement.
    /// </summary>
    private int CountStatements(
        StructuredControlFlow controlFlow,
        BasicBlock block)
    {
        int count = 0;
        foreach (var value in _placement.AsNotNull().GetPlacedBlock(block))
        {
            switch (value)
            {
                case PhiValue:
                    break;
                case PureValue:
                    if (context.NeedsVariable(value))
                        ++count;
                    break;
                case BasicBlockValue bbv when bbv.Type is VoidType
                    || !context.NeedsVariable(bbv):
                    if (!string.IsNullOrEmpty(expressionEmitter.EmitStatement(bbv)))
                        ++count;
                    break;
                default:
                    ++count;
                    break;
            }
        }
        foreach (var (source, target) in controlFlow.GetOutgoingEdges(block))
            count += GetEdgeCopies(source, target).Count;
        return count;
    }

    /// <summary>
    /// Walks the whole statement tree once.
    /// </summary>
    private void WalkTree(Node tree)
    {
        _constructs.Clear();
        _labeledNodes.Clear();
        _walkSteps.Clear();
        Walk(tree, null);
        while (_walkSteps.TryPop(out var step))
        {
            if (step.Action is { } action)
                action();
            else
                Visit(step.Node.AsNotNull(), step.Fallthrough);
        }
        if (_constructs.Count > 0 || _labeledNodes.Count > 0)
            throw new InvalidOperationException("Unbalanced control-flow constructs");
    }

    /// <summary>
    /// A step of a walk: a statement with its fallthrough target, or an action
    /// to run once the steps before it are done.
    /// </summary>
    private readonly record struct WalkStep(
        Node? Node,
        JumpTarget? Fallthrough,
        Action? Action)
    {
        public WalkStep(Node node, JumpTarget? fallthrough)
            : this(node, fallthrough, null)
        { }

        public WalkStep(Action action)
            : this(null, null, action)
        { }
    }

    /// <summary>
    /// The pending steps of the current walk, the next step on top.
    /// </summary>
    /// <remarks>
    /// The statement tree is as deep as the chain of blocks inlined into each
    /// other, so it is walked with an explicit stack instead of one stack
    /// frame per statement. Visiting a statement runs the code in front of its
    /// first part right away and schedules its parts and the code between and
    /// after them, which run before all steps scheduled earlier.
    /// </remarks>
    private readonly Stack<WalkStep> _walkSteps = new();

    /// <summary>
    /// Schedules the given steps to run next, in order.
    /// </summary>
    private void Schedule(params ReadOnlySpan<WalkStep> steps)
    {
        for (int i = steps.Length - 1; i >= 0; --i)
            _walkSteps.Push(steps[i]);
    }

    /// <summary>
    /// Schedules walking a statement whose end continues at the given jump
    /// target.
    /// </summary>
    /// <param name="node">The statement.</param>
    /// <param name="fallthrough">
    /// The jump target reached by falling off the end of the statement, or
    /// null if the end of the statement is unreachable.
    /// </param>
    private void Walk(Node node, JumpTarget? fallthrough) =>
        _walkSteps.Push(new WalkStep(node, fallthrough));

    /// <summary>
    /// Walks a statement whose end continues at the given jump target.
    /// </summary>
    private void Visit(Node node, JumpTarget? fallthrough)
    {
        switch (node)
        {
            case SequenceNode sequence:
                for (int i = sequence.Nodes.Count - 1, e = i; i >= 0; --i)
                    Walk(sequence.Nodes[i], i == e ? fallthrough : null);
                break;
            case BlockNode block:
                if (_printing)
                    EmitBasicBlock(block.Block, _placement.AsNotNull());
                break;
            case EdgeNode edge:
                if (_printing)
                    EmitEdgeCopies(edge.Source, edge.Target);
                break;
            case IfNode ifNode when ifNode == _latchTest:
                // Emitted as the condition of the enclosing do-while loop
                break;
            case IfNode ifNode:
                WalkIf(ifNode, fallthrough);
                break;
            case SwitchNode switchNode:
                WalkSwitch(switchNode, fallthrough);
                break;
            case LoopNode loop:
                WalkLoop(loop, fallthrough);
                break;
            case LabeledNode labeled:
                WalkLabeled(labeled);
                break;
            case JumpNode jump:
                if (jump.Target != fallthrough)
                    EmitJump(jump);
                break;
        }
    }

    /// <summary>
    /// Walks a two-way branch.
    /// </summary>
    private void WalkIf(IfNode ifNode, JumpTarget? fallthrough)
    {
        if (!_printing)
        {
            Schedule(
                new(ifNode.TrueNode, fallthrough),
                new(ifNode.FalseNode, fallthrough));
            return;
        }

        bool trueEmpty = IsEmpty(ifNode.TrueNode, fallthrough);
        bool falseEmpty = IsEmpty(ifNode.FalseNode, fallthrough);
        if (trueEmpty && falseEmpty)
            return;

        var condition = expressionEmitter.EmitExpression(
            ifNode.Block.TerminationCondition.AsNotNull());
        if (trueEmpty)
        {
            context.WriteLine($"if (!({condition}))");
            context.OpenScope();
            Schedule(
                new(ifNode.FalseNode, fallthrough),
                new(context.CloseScope));
            return;
        }

        context.WriteLine($"if ({condition})");
        context.OpenScope();
        if (falseEmpty)
        {
            Schedule(
                new(ifNode.TrueNode, fallthrough),
                new(context.CloseScope));
            return;
        }
        Schedule(
            new(ifNode.TrueNode, fallthrough),
            new(() =>
            {
                context.CloseScope();
                context.WriteLine("else");
                context.OpenScope();
            }),
            new(ifNode.FalseNode, fallthrough),
            new(context.CloseScope));
    }

    /// <summary>
    /// Walks a multi-way branch. Falling off the end of a case leaves the
    /// switch, which continues at the fallthrough target of the switch.
    /// </summary>
    private void WalkSwitch(SwitchNode switchNode, JumpTarget? fallthrough)
    {
        if (_printing)
        {
            var condition = expressionEmitter.EmitExpression(
                switchNode.Block.TerminationCondition.AsNotNull());
            context.WriteLine($"switch ({condition})");
            context.OpenScope();
        }

        var construct = new Construct(ConstructKind.Switch, fallthrough);
        _constructs.Add(construct);
        var steps = new List<WalkStep>();
        foreach (var (values, body) in switchNode.Cases)
        {
            if (_printing)
            {
                steps.Add(new(() =>
                {
                    foreach (var value in values)
                        context.WriteLine($"case {value}:");
                }));
            }
            AddCaseSteps(steps, body, fallthrough);
        }
        if (_printing)
            steps.Add(new(() => context.WriteLine("default:")));
        AddCaseSteps(steps, switchNode.DefaultNode, fallthrough);
        steps.Add(new(() =>
        {
            _constructs.RemoveAt(_constructs.Count - 1);

            if (_printing)
                context.CloseScope();
            Dispatch(construct, fallthrough);
        }));
        Schedule(CollectionsMarshal.AsSpan(steps));
    }

    /// <summary>
    /// Adds the steps walking the body of a switch case.
    /// </summary>
    private void AddCaseSteps(List<WalkStep> steps, Node body, JumpTarget? fallthrough)
    {
        if (_printing)
            steps.Add(new(context.OpenScope));
        steps.Add(new(body, fallthrough));
        if (_printing)
        {
            steps.Add(new(() =>
            {
                if (!NeverFallsThrough(body, fallthrough))
                    context.WriteLine("break;");
                context.CloseScope();
            }));
        }
    }

    /// <summary>
    /// Walks a loop in the most structured form its shape allows.
    /// </summary>
    private void WalkLoop(LoopNode loop, JumpTarget? fallthrough)
    {
        // Code on the exit edge of the test runs after the loop, where other
        // exits would have to skip it through the jump variable: such loops
        // are better off with breaks.
        //
        // A header that is also the latch is a do-while loop: as a while loop,
        // its values would be computed in front of the body and again after
        // the loop.
        bool isSelfLoop = loop.LatchTest?.Branch.Block == loop.Header;
        if (loop.HeaderTest is { } headerTest
            && !isSelfLoop
            && IsTestOnly(loop.Header)
            && (!loop.HasOtherExits(headerTest) || !HasExitCode(loop, headerTest)))
        {
            WalkWhileLoop(loop, headerTest, fallthrough);
        }
        else if (loop.LatchTest is { } latchTest
            && TryOrderCopies(latchTest.Branch.Block, loop.Header, out var copies)
            && (!loop.HasOtherExits(latchTest) || !HasExitCode(loop, latchTest)))
        {
            WalkDoWhileLoop(loop, latchTest, copies, fallthrough);
        }
        else
            WalkEndlessLoop(loop, fallthrough);
    }

    /// <summary>
    /// Walks a loop as <c>while (true)</c>. Falling off the end of the loop
    /// body starts the next iteration; the loop is left by jumps only.
    /// </summary>
    private void WalkEndlessLoop(LoopNode loop, JumpTarget? fallthrough)
    {
        if (_printing)
        {
            context.WriteLine("while (true)");
            context.OpenScope();
        }

        var construct = new Construct(ConstructKind.Loop, fallthrough, loop.Header);
        _constructs.Add(construct);
        Schedule(
            new(loop.Body, new JumpTarget(loop.Header, IsContinue: true)),
            new(() =>
            {
                _constructs.RemoveAt(_constructs.Count - 1);

                if (_printing)
                    context.CloseScope();
                Dispatch(construct, fallthrough);
            }));
    }

    /// <summary>
    /// Walks a loop whose header only computes the exit test as
    /// <c>while (cond) { ... }</c>. Header values the test depends on are
    /// computed in the condition, all other header values at the start of
    /// the body and, if the code after the loop needs them, after the loop.
    /// </summary>
    private void WalkWhileLoop(
        LoopNode loop,
        LoopTest test,
        JumpTarget? fallthrough)
    {
        var header = loop.Header;
        var condition = header.TerminationCondition.AsNotNull();
        var values = GetHeaderAssignments(header);

        // Determine the values the test depends on
        var needed = new HashSet<Value>(ReferenceEqualityComparer.Instance);
        var reads = new HashSet<Value>(ReferenceEqualityComparer.Instance);
        for (int i = values.Count - 1; i >= 0; --i)
        {
            reads.Clear();
            reads.Add(values[i]);
            bool isNeeded = ReadsAny(condition, reads);
            foreach (var other in needed)
                isNeeded |= ReadsAnyOperand(other, reads);
            if (isNeeded)
                needed.Add(values[i]);
        }

        // Determine the values to compute again after the loop, since the
        // body is skipped when the test leaves the loop: values used after the
        // loop or by the phi copies of the exit edge, and every other body
        // value they read, as those still hold the previous iteration. The
        // header stores nothing, so loads read the same memory again
        var exitJump = GetExitJump(test);
        var exitCopies = GetExitCopies(test);
        var exits = new HashSet<Value>(ReferenceEqualityComparer.Instance);
        for (int i = values.Count - 1; i >= 0; --i)
        {
            var value = values[i];
            if (needed.Contains(value))
                continue;
            reads.Clear();
            reads.Add(value);
            bool isExit = IsUsedOutside(value, loop.Members);
            foreach (var (_, argument) in exitCopies)
                isExit |= ReadsAny(argument, reads);
            foreach (var other in exits)
                isExit |= ReadsAnyOperand(other, reads);
            if (isExit)
                exits.Add(value);
        }

        var bodyValues = new List<Value>();
        var exitValues = new List<Value>();
        foreach (var value in values)
        {
            if (needed.Contains(value))
                continue;
            bodyValues.Add(value);
            if (exits.Contains(value))
                exitValues.Add(value);
        }

        // A break lands in front of the exit code, which may only be skipped
        // if it consists of the exit jump alone
        bool exitHasCode = exitValues.Count > 0
            || exitCopies.Count > 0
            || HasInlinedExit(test);
        JumpTarget? after = exitHasCode ? null : exitJump;

        if (_printing)
        {
            var parts = new List<string>();
            foreach (var value in values)
            {
                if (needed.Contains(value))
                    parts.Add(GetAssignment(value));
            }
            var check = expressionEmitter.EmitExpression(condition);
            parts.Add(test.ExitsOnTrue ? $"!({check})" : check);
            context.WriteLine($"while ({string.Join(", ", parts)})");
            context.OpenScope();
            foreach (var value in bodyValues)
                context.WriteLine(GetAssignment(value) + ";");
        }

        var construct = new Construct(ConstructKind.Loop, after, header);
        _constructs.Add(construct);
        Schedule(
            new(test.LoopNode, new JumpTarget(header, IsContinue: true)),
            new(() =>
            {
                _constructs.RemoveAt(_constructs.Count - 1);

                if (_printing)
                    context.CloseScope();
                Dispatch(construct, after);

                if (_printing)
                {
                    foreach (var value in exitValues)
                        context.WriteLine(GetAssignment(value) + ";");
                }
            }),
            new(test.ExitNode, fallthrough));
    }

    /// <summary>
    /// Walks a loop whose only back edge is a branch at the end of its body as
    /// <c>do { ... } while (cond);</c>. The phi copies of the back edge are
    /// part of the condition and run only if the loop continues, so that the
    /// exit sees the values of the last iteration.
    /// </summary>
    private void WalkDoWhileLoop(
        LoopNode loop,
        LoopTest test,
        List<(PhiValue Phi, Value Argument)> copies,
        JumpTarget? fallthrough)
    {
        var latch = test.Branch.Block;
        var exitJump = GetExitJump(test);
        JumpTarget? after = GetExitCopies(test).Count > 0 || HasInlinedExit(test)
            ? null
            : exitJump;

        if (_printing)
        {
            context.WriteLine("do");
            context.OpenScope();
        }

        // Without a header, a continue would jump to the condition: all jumps
        // to the next iteration use the condition instead
        var construct = new Construct(ConstructKind.Loop, after);
        _constructs.Add(construct);
        var previousTest = _latchTest;
        _latchTest = test.Branch;
        Schedule(
            new(loop.Body, null),
            new(() =>
            {
                _latchTest = previousTest;
                _constructs.RemoveAt(_constructs.Count - 1);

                if (_printing)
                    EmitDoWhileCondition(latch, test, copies);
                Dispatch(construct, after);
            }),
            new(test.ExitNode, fallthrough));
    }

    /// <summary>
    /// Emits the end of a <c>do</c>-<c>while</c> loop with its condition.
    /// </summary>
    private void EmitDoWhileCondition(
        BasicBlock latch,
        LoopTest test,
        List<(PhiValue Phi, Value Argument)> copies)
    {
        var condition = expressionEmitter.EmitExpression(
            latch.TerminationCondition.AsNotNull());
        if (test.ExitsOnTrue)
            condition = $"!({condition})";
        if (copies.Count > 0)
        {
            var assignments = new List<string>(copies.Count + 1);
            foreach (var (phi, argument) in copies)
            {
                var incoming = expressionEmitter.EmitExpression(argument);
                assignments.Add($"{context.GetValueName(phi)} = {incoming}");
            }
            assignments.Add("true");
            condition = test.ExitsOnTrue
                ? $"{condition} && ({string.Join(", ", assignments)})"
                : $"({condition}) && ({string.Join(", ", assignments)})";
        }
        context.PopIndent();
        context.WriteLine($"}} while ({condition});");
    }

    /// <summary>
    /// Returns true if leaving a loop through the given test runs code after
    /// the loop: phi copies of the exit edge or, for a header test, header
    /// values used after the loop.
    /// </summary>
    private bool HasExitCode(LoopNode loop, LoopTest test)
    {
        var block = test.Branch.Block;
        if (GetExitCopies(test).Count > 0 || HasInlinedExit(test))
            return true;
        if (block != loop.Header || !IsTestOnly(block))
            return false;
        foreach (var value in GetHeaderAssignments(block))
        {
            if (IsUsedOutside(value, loop.Members))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns the jump target of the exit side of a loop test, or null if
    /// the exit block is inlined.
    /// </summary>
    private static JumpTarget? GetExitJump(LoopTest test) =>
        (((SequenceNode)test.ExitNode).Nodes[^1] as JumpNode)?.Target;

    /// <summary>
    /// Returns true if the exit block of a loop test is inlined at the exit.
    /// </summary>
    private static bool HasInlinedExit(LoopTest test) =>
        GetExitJump(test) is null;

    /// <summary>
    /// Returns the phi assignments of all edges on the exit side of a loop
    /// test, including the edges through forwarding blocks.
    /// </summary>
    private static List<(PhiValue Phi, Value Argument)> GetExitCopies(LoopTest test)
    {
        var copies = new List<(PhiValue Phi, Value Argument)>();
        foreach (var node in ((SequenceNode)test.ExitNode).Nodes)
        {
            if (node is EdgeNode edge)
                copies.AddRange(GetEdgeCopies(edge.Source, edge.Target));
        }
        return copies;
    }

    /// <summary>
    /// Returns true if the emitted code of the given block consists of
    /// assignments that can be evaluated as part of a loop condition.
    /// </summary>
    private bool IsTestOnly(BasicBlock block)
    {
        foreach (var value in _placement.AsNotNull().GetPlacedBlock(block))
        {
            switch (value)
            {
                case PhiValue:
                    continue;
                case SetField when context.NeedsVariable(value):
                    return false;
                case PureValue:
                    continue;
                case Load when context.NeedsVariable(value):
                    continue;
                case BasicBlockValue bbv when bbv.Type is VoidType
                    || !context.NeedsVariable(bbv):
                    if (!string.IsNullOrEmpty(expressionEmitter.EmitStatement(bbv)))
                        return false;
                    continue;
                default:
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Returns the values of a test-only block that are assigned to
    /// variables, in emission order.
    /// </summary>
    private List<Value> GetHeaderAssignments(BasicBlock block)
    {
        var values = new List<Value>();
        foreach (var value in _placement.AsNotNull().GetPlacedBlock(block))
        {
            if (value is PureValue or Load
                && value.Type is not VoidType
                && context.NeedsVariable(value)
                && !values.Contains(value))
            {
                values.Add(value);
            }
        }
        return values;
    }

    /// <summary>
    /// Returns the assignment expression of a value with a variable.
    /// </summary>
    private string GetAssignment(Value value) =>
        $"{context.GetValueName(value)} = {expressionEmitter.EmitDefinition(value)}";

    /// <summary>
    /// Returns true if the given value is used outside the given loop.
    /// </summary>
    private static bool IsUsedOutside(Value value, HashSet<BasicBlock> members)
    {
        var visited = new HashSet<Value>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<Value>();
        pending.Push(value);
        while (pending.Count > 0)
        {
            foreach (var use in pending.Pop().Uses)
            {
                switch (use.Target)
                {
                    case BasicBlock block when !members.Contains(block):
                        return true;
                    case PhiValue phi when use.Index >= 0 && use.Index < phi.NumArguments:
                        // The argument is read on the incoming edge
                        if (!members.Contains(phi.Sources[use.Index]))
                            return true;
                        break;
                    case BasicBlockValue user when !members.Contains(user.BasicBlock):
                        return true;
                    case PureValue user when visited.Add(user):
                        pending.Push(user);
                        break;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Walks a labeled region, which is immediately followed by the code of its
    /// follow block. Exits that cannot fall off the end of the region use a
    /// <c>do { } while (false)</c> construct to break out of it.
    /// </summary>
    private void WalkLabeled(LabeledNode labeled)
    {
        var exit = new JumpTarget(labeled.Follow, IsContinue: false);
        _labeledNodes.Add(labeled);
        if (!labeled.IsMaterialized)
        {
            Schedule(
                new(labeled.Body, exit),
                new(() => _labeledNodes.RemoveAt(_labeledNodes.Count - 1)));
            return;
        }

        if (_printing)
        {
            context.WriteLine("do");
            context.OpenScope();
        }
        ++_regions;

        var construct = new Construct(ConstructKind.Region, exit);
        _constructs.Add(construct);
        Schedule(
            new(labeled.Body, exit),
            new(() =>
            {
                _constructs.RemoveAt(_constructs.Count - 1);
                _labeledNodes.RemoveAt(_labeledNodes.Count - 1);

                if (_printing)
                {
                    context.PopIndent();
                    context.WriteLine("} while (false);");
                }
                Dispatch(construct, exit);
            }));
    }

    /// <summary>
    /// Emits a jump that is not reached by falling through. Jumps that leave
    /// a region or use the jump variable are recorded as indirect jumps.
    /// </summary>
    private void EmitJump(JumpNode jump)
    {
        var target = jump.Target;
        if (TryEmitDirectJump(target))
        {
            if (_constructs[^1].Kind == ConstructKind.Region
                && _constructs[^1].BreakTarget == target)
            {
                AddIndirectJump(jump);
            }
            return;
        }

        AddIndirectJump(jump);
        EnsureReachable(target);
        if (_constructs.Count < 1)
            return;

        _usesJumpVariable = true;
        ++_jumpStatements;
        if (_printing)
        {
            context.WriteLine($"{_jumpVariable} = {GetJumpId(target)};");
            context.WriteLine("break;");
        }
        AddPending(_constructs[^1], target);
    }

    /// <summary>
    /// Records a jump that needs a region or the jump variable, and the
    /// follow blocks whose code lies between the jump and its target.
    /// </summary>
    private void AddIndirectJump(JumpNode jump)
    {
        if (_printing)
            return;
        _indirectJumps.Add(jump);
        if (jump.Target.IsContinue)
            return;
        int index = _labeledNodes.FindLastIndex(
            labeled => labeled.Follow == jump.Target.Block);
        if (index < 0)
            return;
        for (int i = index + 1; i < _labeledNodes.Count; ++i)
        {
            var follow = _labeledNodes[i].Follow;
            if (!_interveningBlocks.Contains(follow))
                _interveningBlocks.Add(follow);
        }
    }

    /// <summary>
    /// Tries to emit a jump as a single <c>break</c> or <c>continue</c>.
    /// </summary>
    private bool TryEmitDirectJump(JumpTarget target)
    {
        var statement = GetDirectJump(target);
        if (statement is null)
            return false;
        if (_printing)
            context.WriteLine(statement);
        return true;
    }

    /// <summary>
    /// Returns the single statement reaching the given target from the current
    /// position, or null if there is none.
    /// </summary>
    private string? GetDirectJump(JumpTarget target)
    {
        if (_constructs.Count < 1)
            return null;
        if (_constructs[^1].BreakTarget == target)
            return "break;";
        if (!target.IsContinue)
            return null;

        // A continue passes through switches, but not through regions
        for (int i = _constructs.Count - 1; i >= 0; --i)
        {
            var construct = _constructs[i];
            if (construct.Kind == ConstructKind.Switch)
                continue;
            return construct.Kind == ConstructKind.Loop
                && construct.Header == target.Block
                ? "continue;"
                : null;
        }
        return null;
    }

    /// <summary>
    /// Ensures that an enclosing construct is left at the given target,
    /// materializing the labeled region of a follow block if necessary.
    /// </summary>
    private void EnsureReachable(JumpTarget target)
    {
        foreach (var construct in _constructs)
        {
            if (construct.BreakTarget == target ||
                target.IsContinue && construct.Header == target.Block)
            {
                return;
            }
        }

        if (!target.IsContinue)
        {
            foreach (var labeled in _labeledNodes)
            {
                if (labeled.Follow != target.Block)
                    continue;
                // Only possible while resolving: printing uses the final set
                // of materialized regions
                labeled.IsMaterialized = true;
                _materialized = true;
                return;
            }
        }

        // Jumps that left a region materialized during this walk are resolved
        // in the next walk
        if (_materialized && !_printing)
            return;

        // Trees with duplicated blocks are rejected if a jump is unreachable
        if (_resolving)
        {
            _unreachable = true;
            return;
        }

        throw new InvalidOperationException(
            $"Jump target {target.Block.ToReferenceString()} is not reachable");
    }

    /// <summary>
    /// Dispatches the pending jumps that left the given construct.
    /// </summary>
    /// <param name="construct">The construct that has just been closed.</param>
    /// <param name="fallthrough">
    /// The jump target reached by falling off the end of the construct.
    /// </param>
    private void Dispatch(Construct construct, JumpTarget? fallthrough)
    {
        bool propagate = false;
        foreach (var target in construct.Pending)
        {
            var id = GetJumpId(target);
            ++_jumpStatements;
            if (target == fallthrough)
            {
                if (_printing)
                {
                    context.WriteLine(
                        $"if ({_jumpVariable} == {id}) {_jumpVariable} = 0;");
                }
                continue;
            }

            var statement = GetDirectJump(target);
            if (statement is not null)
            {
                if (_printing)
                {
                    context.WriteLine($"if ({_jumpVariable} == {id})");
                    context.OpenScope();
                    context.WriteLine($"{_jumpVariable} = 0;");
                    context.WriteLine(statement);
                    context.CloseScope();
                }
                continue;
            }

            EnsureReachable(target);
            if (_constructs.Count > 0)
                AddPending(_constructs[^1], target);
            propagate = true;
        }

        if (propagate && _printing)
            context.WriteLine($"if ({_jumpVariable} != 0) break;");
    }

    /// <summary>
    /// Registers a pending jump target with a construct.
    /// </summary>
    private static void AddPending(Construct construct, JumpTarget target)
    {
        if (!construct.Pending.Contains(target))
            construct.Pending.Add(target);
    }

    /// <summary>
    /// Returns the jump-variable value identifying the given target.
    /// </summary>
    private int GetJumpId(JumpTarget target)
    {
        if (!_jumpIds.TryGetValue(target, out int id))
        {
            id = _jumpIds.Count + 1;
            _jumpIds.Add(target, id);
        }
        return id;
    }

    /// <summary>
    /// Returns true if the given statement emits no code.
    /// </summary>
    private bool IsEmpty(Node node, JumpTarget? fallthrough)
    {
        // Every statement on the stack must be empty: they are checked in order,
        // the next one on top
        var pending = new Stack<(Node Node, JumpTarget? Fallthrough)>();
        pending.Push((node, fallthrough));
        while (pending.TryPop(out var entry))
        {
            bool isEmpty = true;
            switch (entry.Node)
            {
                case SequenceNode sequence:
                    for (int i = sequence.Nodes.Count - 1, e = i; i >= 0; --i)
                    {
                        pending.Push((
                            sequence.Nodes[i],
                            i == e ? entry.Fallthrough : null));
                    }
                    break;
                case BlockNode block:
                    isEmpty = EmitsNoCode(block.Block);
                    break;
                case EdgeNode edge:
                    isEmpty = GetEdgeCopies(edge.Source, edge.Target).Count < 1;
                    break;
                case IfNode ifNode when ifNode == _latchTest:
                    break;
                case IfNode ifNode:
                    pending.Push((ifNode.FalseNode, entry.Fallthrough));
                    pending.Push((ifNode.TrueNode, entry.Fallthrough));
                    break;
                case LabeledNode labeled:
                    isEmpty = !labeled.IsMaterialized;
                    pending.Push((
                        labeled.Body,
                        new JumpTarget(labeled.Follow, IsContinue: false)));
                    break;
                case JumpNode jump:
                    isEmpty = jump.Target == entry.Fallthrough;
                    break;
                default:
                    isEmpty = false;
                    break;
            }
            if (!isEmpty)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Returns true if <see cref="EmitBasicBlock"/> emits nothing for the
    /// given block: it does not return and all of its values are inlined
    /// into their uses.
    /// </summary>
    private bool EmitsNoCode(BasicBlock block)
    {
        if (block.TerminationKind == BlockTerminationKind.Return)
            return false;
        foreach (var value in _placement.AsNotNull().GetPlacedBlock(block))
        {
            switch (value)
            {
                case PhiValue:
                    continue;
                case PureValue when !context.NeedsVariable(value):
                    continue;
                case BasicBlockValue bbv and not Alloca
                    when bbv.Type is VoidType || !context.NeedsVariable(bbv):
                    if (!string.IsNullOrEmpty(expressionEmitter.EmitStatement(bbv)))
                        return false;
                    continue;
                default:
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Returns true if control never falls off the end of the emitted code of
    /// the given statement. A jump to the fallthrough target emits nothing
    /// and falls off the end.
    /// </summary>
    private bool NeverFallsThrough(Node node, JumpTarget? fallthrough)
    {
        // Control must never fall off the end of any statement on the stack
        var pending = new Stack<Node>();
        pending.Push(node);
        while (pending.TryPop(out var current))
        {
            switch (current)
            {
                case IfNode ifNode when ifNode == _latchTest:
                    return false;
                case SequenceNode { Nodes.Count: > 0 } sequence:
                    pending.Push(sequence.Nodes[^1]);
                    break;
                case BlockNode block
                    when block.Block.TerminationKind == BlockTerminationKind.Return:
                    break;
                case IfNode ifNode:
                    pending.Push(ifNode.FalseNode);
                    pending.Push(ifNode.TrueNode);
                    break;
                case JumpNode jump when jump.Target != fallthrough:
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    #endregion

    #region Phi Copies

    /// <summary>
    /// Returns the phi assignments of the edge from source to target.
    /// </summary>
    private static List<(PhiValue Phi, Value Argument)> GetEdgeCopies(
        BasicBlock source,
        BasicBlock target)
    {
        var copies = new List<(PhiValue, Value)>();
        foreach (var phi in target.PhiValues)
        {
            for (int i = 0; i < phi.NumArguments; i++)
            {
                if (phi.Sources[i] != source)
                    continue;
                var argument = phi.Arguments[i];
                if (argument != phi)
                    copies.Add((phi, argument));
                break;
            }
        }
        return copies;
    }

    /// <summary>
    /// Moves the phi assignments of an edge whose phi is not read by another
    /// pending argument from the pending list to the ordered list, until only
    /// cyclic assignments remain. Emitting the ordered assignments in order
    /// reads every argument before its value is overwritten.
    /// </summary>
    private void OrderCopies(
        List<(PhiValue Phi, Value Argument)> pending,
        List<(PhiValue Phi, Value Argument)> ordered)
    {
        var phis = new HashSet<Value>(ReferenceEqualityComparer.Instance);
        bool progress = true;
        while (pending.Count > 0 && progress)
        {
            progress = false;
            for (int i = 0; i < pending.Count; i++)
            {
                phis.Clear();
                phis.Add(pending[i].Phi);
                bool isRead = false;
                for (int j = 0; j < pending.Count && !isRead; j++)
                    isRead = j != i && ReadsAny(pending[j].Argument, phis);
                if (isRead)
                    continue;

                ordered.Add(pending[i]);
                pending.RemoveAt(i--);
                progress = true;
            }
        }
    }

    /// <summary>
    /// Returns the phi assignments of an edge in an order that needs no
    /// temporaries, if there is one.
    /// </summary>
    private bool TryOrderCopies(
        BasicBlock source,
        BasicBlock target,
        out List<(PhiValue Phi, Value Argument)> ordered)
    {
        var pending = GetEdgeCopies(source, target);
        ordered = new(pending.Count);
        OrderCopies(pending, ordered);
        return pending.Count < 1;
    }

    /// <summary>
    /// Emits the phi assignments of the edge from source to target as a
    /// parallel copy: every argument is read before any phi is assigned.
    /// Cyclic assignments go through temporaries.
    /// </summary>
    private void EmitEdgeCopies(BasicBlock source, BasicBlock target)
    {
        var pending = GetEdgeCopies(source, target);
        var ordered = new List<(PhiValue Phi, Value Argument)>(pending.Count);
        OrderCopies(pending, ordered);
        foreach (var (phi, argument) in ordered)
        {
            var incoming = expressionEmitter.EmitExpression(argument);
            context.WriteLine($"{context.GetValueName(phi)} = {incoming};");
        }
        if (pending.Count < 1)
            return;

        context.OpenScope();
        var temporaries = new string[pending.Count];
        for (int i = 0; i < pending.Count; i++)
        {
            var (phi, argument) = pending[i];
            temporaries[i] = $"_phi{_emitterLocalId++}";
            var typeName = typeEmitter.GetTypeName(phi.Type);
            var incoming = expressionEmitter.EmitExpression(argument);
            context.WriteLine($"{typeName} {temporaries[i]} = {incoming};");
        }
        for (int i = 0; i < pending.Count; i++)
        {
            var phiName = context.GetValueName(pending[i].Phi);
            context.WriteLine($"{phiName} = {temporaries[i]};");
        }
        context.CloseScope();
    }

    /// <summary>
    /// Returns true if the emitted expression of the given value reads the
    /// variable of one of the given values. Values with their own variable
    /// are read from that variable and do not read their operands.
    /// </summary>
    private bool ReadsAny(Value value, HashSet<Value> variables) =>
        ReadsAny(value, variables, context.NeedsVariable);

    /// <summary>
    /// Returns true if the emitted expression of the given value reads the
    /// variable of one of the given values.
    /// </summary>
    /// <param name="value">The value to test.</param>
    /// <param name="variables">The values whose variables are read.</param>
    /// <param name="hasVariable">Tests whether a value has its own variable.</param>
    /// <exception cref="KernelCompilationException">
    /// The expression is nested too deeply.
    /// </exception>
    internal static bool ReadsAny(
        Value value,
        HashSet<Value> variables,
        Func<Value, bool> hasVariable)
    {
        if (variables.Contains(value))
            return true;
        if (value is not PureValue pureValue || hasVariable(value))
            return false;

        // Recurses once per nesting level of an expression
        StackGuard.EnsureSufficientStack(pureValue, pureValue.Scope);
        foreach (var operand in value.Values)
        {
            if (ReadsAny(operand, variables, hasVariable))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns true if the defining expression of the given value reads the
    /// variable of one of the given values.
    /// </summary>
    private bool ReadsAnyOperand(Value value, HashSet<Value> variables)
    {
        foreach (var operand in value.Values)
        {
            if (ReadsAny(operand, variables))
                return true;
        }
        return false;
    }

    #endregion

    #region State Machine

    /// <summary>
    /// Emits a method with irreducible control flow as a state machine that
    /// dispatches on the current block in a loop.
    /// </summary>
    private void EmitStateMachine(Method method, CodePlacement placement)
    {
        var stateIds = new Dictionary<BasicBlock, int>();
        foreach (var block in method.Blocks)
            stateIds[block] = stateIds.Count;

        var stateVariable = $"_state{_emitterLocalId++}";
        context.WriteLine($"int {stateVariable} = {stateIds[method.EntryBlock]};");
        context.WriteLine("while (true)");
        context.OpenScope();
        context.WriteLine($"switch ({stateVariable})");
        context.OpenScope();

        foreach (var block in method.Blocks)
        {
            context.WriteLine($"case {stateIds[block]}:");
            context.OpenScope();
            EmitBasicBlock(block, placement);
            EmitStateTransitions(block, stateVariable, stateIds);
            context.CloseScope();
        }

        context.CloseScope(); // switch
        context.CloseScope(); // while
    }

    /// <summary>
    /// Emits the transitions of a block within a state machine.
    /// </summary>
    private void EmitStateTransitions(
        BasicBlock block,
        string stateVariable,
        Dictionary<BasicBlock, int> stateIds)
    {
        void EmitTransition(BasicBlock target)
        {
            EmitEdgeCopies(block, target);
            context.WriteLine($"{stateVariable} = {stateIds[target]};");
        }

        switch (block.TerminationKind)
        {
            case BlockTerminationKind.Unconditional:
                EmitTransition(block.Successors[0]);
                break;
            case BlockTerminationKind.Conditional:
                {
                    var view = block.AsConditionalView();
                    var condition = expressionEmitter.EmitExpression(view.Condition);
                    context.WriteLine($"if ({condition})");
                    context.OpenScope();
                    EmitTransition(view.TrueTarget);
                    context.CloseScope();
                    context.WriteLine("else");
                    context.OpenScope();
                    EmitTransition(view.FalseTarget);
                    context.CloseScope();
                    break;
                }
            case BlockTerminationKind.Switch:
                {
                    var view = block.AsSwitchView();
                    var condition = expressionEmitter.EmitExpression(view.Condition);
                    context.WriteLine($"switch ({condition})");
                    context.OpenScope();
                    for (int i = 0; i < view.NumCases; i++)
                    {
                        context.WriteLine($"case {i}:");
                        context.PushIndent();
                        EmitTransition(view.GetCaseTarget(i));
                        context.WriteLine("break;");
                        context.PopIndent();
                    }
                    context.WriteLine("default:");
                    context.PushIndent();
                    EmitTransition(view.DefaultTarget);
                    context.WriteLine("break;");
                    context.PopIndent();
                    context.CloseScope();
                    break;
                }
            case BlockTerminationKind.Return:
                // The return statement is part of the block
                return;
        }
        context.WriteLine("break;");
    }

    #endregion
}

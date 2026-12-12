// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Block.CFGBuilder.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues.Construction;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace ILGPUC.Frontend;

partial class Block
{
    /// <summary>
    /// Constructs CFGs out of disassembled methods.
    /// </summary>
    internal sealed class CFGBuilder
    {
        #region Nested Types

        /// <summary>
        /// Registers instruction offset mappings.
        /// </summary>
        /// <param name="builder">The parent builder instance.</param>
        /// <param name="instructionIndex">
        /// The current instruction index to map to.
        /// </param>
        private readonly struct RegisterOffsetMapping(
            CFGBuilder builder,
            int instructionIndex) :
            IILInstructionOffsetOperation
        {
            /// <summary>
            /// Returns the parent builder.
            /// </summary>
            public CFGBuilder Builder { get; } = builder;

            /// <summary>
            /// Returns the parent instruction index.
            /// </summary>
            public int InstructionIndex { get; } = instructionIndex;

            /// <summary>
            /// Registers the given instruction offset.
            /// </summary>
            public void Apply(ILInstruction instruction, int offset) =>
                Builder._offsetMapping[offset] = InstructionIndex;
        }

        #endregion

        #region Instance

        private readonly Dictionary<int, int> _offsetMapping = [];
        private readonly Dictionary<int, Block> _blockMapping = [];
        private readonly Dictionary<BasicBlock, Block> _basicBlockMapping =
            new(new Value.Comparer());
        private readonly Dictionary<Block, List<Block>> _successorMapping = [];
        private readonly HashSet<int> _tailCalls = [];
        private readonly HashSet<int> _handlerStarts = [];

        /// <summary>
        /// Constructs a new CFG builder.
        /// </summary>
        /// <param name="codeGenerator">The current code generator.</param>
        /// <param name="methodBuilder">The current method builder.</param>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal CFGBuilder(
            CodeGenerator codeGenerator,
            MethodBuilder methodBuilder)
        {
            CodeGenerator = codeGenerator;
            Builder = methodBuilder;

            var mainEntry = methodBuilder.EntryBuilder;
            EntryBlock = new Block(codeGenerator, mainEntry)
            {
                InstructionCount = 0
            };
            _basicBlockMapping.Add(EntryBlock.BasicBlock, EntryBlock);

            // Create a temporary entry block to ensure that we have a single entry
            // block without any predecessors in all cases
            var internalEntryBlock = new Block(
                codeGenerator,
                methodBuilder.CreateBasicBlock(
                    mainEntry.BasicBlock.Location,
                    mainEntry.BasicBlock.Name));
            _blockMapping.Add(0, internalEntryBlock);
            _basicBlockMapping.Add(internalEntryBlock.BasicBlock, internalEntryBlock);
            RegisterHandlerStarts();
            BuildBasicBlocks();

            var visited = new HashSet<Block>();
            SetupBasicBlocks(visited, internalEntryBlock);
            WireBlocks();

            // Wire the main entry block with the actual entry block
            mainEntry.CreateUnconditionalTermination(
                internalEntryBlock.BasicBlock);

            // Update control-flow structure to refresh all successor/predecessor
            // edge relations
            Blocks = mainEntry.BasicBlock.TraverseToCollection<
                ReversePostOrder<BasicBlock>,
                BasicBlock.SuccessorsProvider<Forwards>,
                Forwards>(visited.Count);

            // Connect predecessors for SSA builder
            foreach (var block in Blocks)
                block.SetupPredecessors();
        }

        /// <summary>
        /// Appends a basic block with the given target.
        /// </summary>
        /// <param name="location">The current location.</param>
        /// <param name="target">The block target.</param>
        private Block AppendBasicBlock(Location location, int target)
        {
            if (!_blockMapping.TryGetValue(target, out Block? block))
            {
                var basicBlock = Builder.CreateBasicBlock(location);
                block = new Block(CodeGenerator, basicBlock);
                _blockMapping.Add(target, block);
                _basicBlockMapping.Add(block.BasicBlock, block);
            }
            return block;
        }

        /// <summary>
        /// Registers the first instructions of all exception handlers and filters,
        /// which control never falls through into.
        /// </summary>
        private void RegisterHandlerStarts()
        {
            var disassembledMethod = CodeGenerator.DisassembledMethod;
            foreach (var clause in disassembledMethod.CatchClauses.Span)
            {
                _handlerStarts.Add(clause.HandlerStart);
                if (clause.FilterBlock is int filterStart)
                    _handlerStarts.Add(filterStart);
            }
            foreach (var clause in disassembledMethod.FinallyClauses.Span)
                _handlerStarts.Add(clause.FinallyStart);
        }

        /// <summary>
        /// Build all required basic blocks.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void BuildBasicBlocks()
        {
            var disassembledMethod = CodeGenerator.DisassembledMethod;
            for (int i = 0, e = disassembledMethod.Count; i < e; ++i)
            {
                var instruction = disassembledMethod[i];
                instruction.ForEachOffset(
                    new RegisterOffsetMapping(
                        this,
                        i));
                if (!instruction.IsTerminator)
                    continue;
                if (instruction.Argument is ILInstructionBranchTargets targets)
                {
                    foreach (var target in targets.GetTargetOffsets())
                    {
                        if (_blockMapping.ContainsKey(target))
                            continue;
                        AppendBasicBlock(instruction.Location, target);
                    }
                }
            }
        }

        /// <summary>
        /// Adds a new successor to the current block.
        /// </summary>
        /// <param name="current">The current block.</param>
        /// <param name="successor">
        /// The successor to add to the current block.
        /// </param>
        private void AddSuccessor(Block current, Block successor)
        {
            if (!_successorMapping.TryGetValue(current, out List<Block>? successors))
            {
                successors = new List<Block>();
                _successorMapping.Add(current, successors);
            }
            successors.Add(successor);
        }

        /// <summary>
        /// An edge to a block that is set up when it is taken: the block
        /// continues at the given instruction with the given stack counter.
        /// </summary>
        private readonly record struct PendingEdge(
            Block Source,
            Block Target,
            int StackCounter,
            int InstructionIndex);

        /// <summary>
        /// Setups all basic blocks reachable from the given entry block.
        /// </summary>
        /// <param name="visited">The set of visited blocks.</param>
        /// <param name="entry">The entry block.</param>
        /// <remarks>
        /// The depth-first search keeps the edges still to take on an explicit
        /// stack instead of the call stack, as its depth grows with the number
        /// of blocks. The edges of a block are taken in order, each after all
        /// blocks reached through the previous one have been set up.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void SetupBasicBlocks(HashSet<Block> visited, Block entry)
        {
            var edges = new Stack<PendingEdge>();
            SetupBasicBlock(visited, edges, entry, 0);
            while (edges.TryPop(out var edge))
            {
                AddSuccessor(edge.Source, edge.Target);
                edge.Target.StackCounter = edge.StackCounter;
                SetupBasicBlock(
                    visited,
                    edges,
                    edge.Target,
                    edge.InstructionIndex);
            }
        }

        /// <summary>
        /// Creates the edge from the current block to the block at the given
        /// target offset.
        /// </summary>
        /// <param name="current">The current block.</param>
        /// <param name="stackCounter">The current stack counter.</param>
        /// <param name="target">The target offset.</param>
        private PendingEdge CreateEdge(Block current, int stackCounter, int target) =>
            new(current, _blockMapping[target], stackCounter, _offsetMapping[target]);

        /// <summary>
        /// Setups a single basic block (fills in the required information) and
        /// schedules the edges to its successors.
        /// </summary>
        /// <param name="visited">The set of visited blocks.</param>
        /// <param name="edges">The edges still to take, the next one on top.</param>
        /// <param name="current">The current block.</param>
        /// <param name="instructionIdx">The starting instruction index.</param>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void SetupBasicBlock(
            HashSet<Block> visited,
            Stack<PendingEdge> edges,
            Block current,
            int instructionIdx)
        {
            if (!visited.Add(current))
                return;

            var disassembledMethod = CodeGenerator.DisassembledMethod;
            current.InstructionOffset = instructionIdx;
            var stackCounter = current.StackCounter;
            for (
                int e = disassembledMethod.Count;
                instructionIdx < e;
                ++instructionIdx)
            {
                // A try block that ends in a throw is directly followed by a
                // handler or a filter, which control never falls through into:
                // they are only entered by the exception handling of the runtime
                if (_handlerStarts.Contains(instructionIdx))
                    break;

                var instruction = disassembledMethod[instructionIdx];
                // Handle implicit cases: jumps to blocks without a jump instruction
                if (_blockMapping.TryGetValue(instruction.Offset, out Block? other) &&
                    current != other)
                {
                    // Wire current and new block
                    edges.Push(new(current, other, stackCounter, instructionIdx));
                    break;
                }
                else
                {
                    // Update the current block
                    var (popCount, pushCount) = ILInstructionTypes.GetPushPopBehavior(
                        instruction);
                    stackCounter += pushCount - popCount;
                    Debug.Assert(stackCounter >= 0, "Invalid stack counter");
                    current.InstructionCount += 1;

                    // A call of the method itself in tail position, with only its
                    // arguments on the stack, jumps to the start of the method
                    if (stackCounter == pushCount &&
                        CodeGenerator.IsTailCallCandidate(instructionIdx))
                    {
                        _tailCalls.Add(instructionIdx);
                        edges.Push(CreateEdge(current, 0, 0));
                        break;
                    }

                    if (instruction.IsTerminator)
                    {
                        if (instruction.Argument is
                            ILInstructionBranchTargets targets)
                        {
                            // Take the edges to the targets in order
                            var targetOffsets = targets.GetTargetOffsets();
                            for (int i = targetOffsets.Length - 1; i >= 0; --i)
                            {
                                edges.Push(CreateEdge(
                                    current,
                                    stackCounter,
                                    targetOffsets[i]));
                            }
                        }
                        break;
                    }
                }
            }
        }

        /// <summary>
        /// Wires all terminators and connects all basic blocks.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        private void WireBlocks()
        {
            foreach (var entry in _successorMapping)
            {
                var block = entry.Key;
                var targets = new BasicBlock[entry.Value.Count];
                for (int i = 0; i < targets.Length; ++i)
                    targets[i] = entry.Value[i].BasicBlock;
                block.Builder.CreatePendingTermination(targets);
            }

            // Handle blocks without terminator
            foreach (var block in _blockMapping.Values)
            {
                if (!_successorMapping.ContainsKey(block))
                    block.Builder.CreatePendingTermination([]);
            }
        }

        #endregion

        #region Properties

        /// <summary>
        /// Returns the associated code generator.
        /// </summary>
        public CodeGenerator CodeGenerator { get; }

        /// <summary>
        /// Returns the associated SSA block collection.
        /// </summary>
        public BasicBlockCollection<ReversePostOrder<BasicBlock>, Forwards> Blocks
        {
            get;
        }

        /// <summary>
        /// Returns the internal method builder.
        /// </summary>
        public MethodBuilder Builder { get; }

        /// <summary>
        /// Returns the entry block.
        /// </summary>
        public Block EntryBlock { get; }

        /// <summary>
        /// Returns true if the instruction at the given index is a call of the
        /// method itself that jumps to the start of the method (see
        /// <see cref="CodeGenerator.IsTailCallCandidate(int)"/>).
        /// </summary>
        /// <param name="instructionIndex">The instruction index.</param>
        public bool IsTailCall(int instructionIndex) =>
            _tailCalls.Contains(instructionIndex);

        /// <summary>
        /// Resolves the block for the given basic block.
        /// </summary>
        /// <param name="basicBlock">The source basic block.</param>
        /// <returns>The resolved frontend block.</returns>
        public Block this[BasicBlock basicBlock] => _basicBlockMapping[basicBlock];

        #endregion
    }
}

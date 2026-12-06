// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: IRVerifier.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace ILGPUC.IR.Analyses;

/// <summary>
/// Comprehensive IR verifier that checks structural integrity of the IR after
/// each transformation step. Only active in DEBUG builds.
/// </summary>
static class IRVerifier
{
    /// <summary>
    /// Verifies the structural integrity of the given module. Throws
    /// <see cref="IRVerificationException"/> with all violations found.
    /// Only active in DEBUG builds.
    /// </summary>
    /// <param name="module">The module to verify.</param>
    /// <param name="transformName">
    /// Optional name of the transformation that produced this module.
    /// </param>
    [Conditional("DEBUG")]
    public static void Verify(Module module, string? transformName = null)
    {
        var ctx = new VerificationContext(module.Generation, transformName);
        ctx.VerifyModule(module);
        ctx.ThrowIfErrors();
    }

}

/// <summary>
/// Accumulates verification errors found during a single verification pass and
/// formats them into an <see cref="IRVerificationException"/> on demand.
/// </summary>
sealed class VerificationContext
{
    #region Instance

    /// <summary>The expected IR generation for all values in this pass.</summary>
    private readonly Generation _gen;

    /// <summary>Returns the expected IR generation.</summary>
    public Generation Generation => _gen;

    /// <summary>
    /// Name of the transformation that produced the IR being verified, or
    /// <see langword="null"/> if no name was provided.
    /// </summary>
    private readonly string? _transformName;

    /// <summary>
    /// Set of pure-value IDs already visited during the current pass, used to
    /// avoid re-verifying shared pure-value sub-trees.
    /// </summary>
    private readonly HashSet<ValueId> _visitedPureValues = new();

    /// <summary>
    /// Human-readable error messages collected during the current pass.
    /// </summary>
    private readonly List<string> _errors = new();

    /// <summary>
    /// The block and the position in its block of every value of the reachable
    /// blocks of the method whose dominance is verified. Phi values have the
    /// position -1, as they are defined at the entry of their block.
    /// </summary>
    private readonly Dictionary<BasicBlockValue, (BasicBlock Block, int Position)>
        _definitions = new();

    /// <summary>
    /// The reachable blocks of the method whose dominance is verified.
    /// </summary>
    private readonly HashSet<BasicBlock> _reachable = new();

    /// <summary>
    /// The basic-block values that each visited pure value reads, directly or
    /// through nested pure values.
    /// </summary>
    private readonly Dictionary<PureValue, HashSet<BasicBlockValue>> _pureReads =
        new();

    /// <summary>
    /// Initializes a new verification context for a single pass.
    /// </summary>
    /// <param name="generation">
    /// The IR generation that every verified value must belong to.
    /// </param>
    /// <param name="transformName">
    /// Optional name of the transformation that produced the IR, used in
    /// error messages.
    /// </param>
    public VerificationContext(Generation generation, string? transformName)
    {
        _gen = generation;
        _transformName = transformName;
    }

    #endregion

    #region Methods

    /// <summary>
    /// Throws an <see cref="IRVerificationException"/> listing all recorded
    /// errors if any errors were collected during the pass; otherwise returns
    /// without side-effects.
    /// </summary>
    public void ThrowIfErrors()
    {
        if (_errors.Count == 0)
            return;

        var prefix = _transformName is not null
            ? $"[IRVerifier after {_transformName}]"
            : "[IRVerifier]";

        var sb = new StringBuilder();
        sb.AppendLine($"{prefix} {_errors.Count} verification error(s):");
        for (int i = 0; i < _errors.Count; i++)
            sb.AppendLine($"  ({i + 1}) {_errors[i]}");

        throw new IRVerificationException(sb.ToString());
    }

    /// <summary>
    /// Verifies module-level types, globals, and all methods with
    /// implementations, recording any violations found.
    /// </summary>
    /// <param name="module">The module to verify.</param>
    public void VerifyModule(Module module)
    {
        // Verify module-level types
        foreach (var type in module.Types)
            VerifyGeneration(type, "module type");

        // Verify module-level globals
        foreach (var global in module.Globals)
        {
            VerifyGeneration(global, "module global");
            if (global.Type is not null)
                VerifyGeneration(
                    global.Type, $"global {global.ToReferenceString()} type");
        }

        // Verify all methods
        foreach (var method in module.Methods)
        {
            VerifyGeneration(method, "module method");
            if (method.HasImplementation)
                VerifySingleMethod(method);
        }
    }

    /// <summary>
    /// Verifies a single method in isolation: checks its generation, return
    /// type, parameters, and all basic blocks.
    /// </summary>
    /// <param name="method">The method to verify.</param>
    public void VerifySingleMethod(Method method)
    {
        VerifyGeneration(method, "method");
        if (method.HasImplementation)
            VerifyMethodInternal(method);
    }

    /// <summary>
    /// Verifies the return type, parameters, and all basic blocks of a method
    /// that is known to have an implementation.
    /// </summary>
    /// <param name="method">The method whose internals to verify.</param>
    private void VerifyMethodInternal(Method method)
    {
        var methodRef = new LazyReference(method);

        // Verify return type
        if (method.Type is not null)
            VerifyGeneration(method.Type, $"method {methodRef} return type");

        // Verify parameters
        foreach (var param in method.Parameters)
        {
            VerifyGeneration(param, $"method {methodRef} parameter");
            if (param.Type is not null)
                VerifyGeneration(
                    param.Type, $"parameter {param.ToReferenceString()} type");
        }

        // Verify all blocks
        int numErrors = _errors.Count;
        foreach (var block in method.Blocks)
        {
            VerifyGeneration(block, $"method {methodRef} block");
            VerifyBasicBlock(block, method);
        }

        // The dominator analysis relies on consistent blocks
        if (_errors.Count == numErrors)
            VerifyDominance(method);
    }

    /// <summary>
    /// Verifies the phi chain, value chain, terminator, and
    /// predecessor/successor symmetry of a single basic block.
    /// </summary>
    /// <param name="block">The block to verify.</param>
    /// <param name="method">The method that owns the block.</param>
    private void VerifyBasicBlock(BasicBlock block, Method method)
    {
        // 1. Verify phi value chain
        VerifyPhiChain(block, method);

        // 2. Verify non-phi value chain
        VerifyValueChain(block, method);

        // 3. Verify termination
        VerifyTermination(block, method);

        // 4. Verify predecessor/successor symmetry
        VerifyPredSuccSymmetry(block);
    }

    /// <summary>
    /// Verifies the generation, block ownership, and source-predecessor
    /// consistency of every phi value in <paramref name="block"/>.
    /// </summary>
    /// <param name="block">The block whose phi values to verify.</param>
    /// <param name="method">The method that owns the block.</param>
    private void VerifyPhiChain(BasicBlock block, Method method)
    {
        var blockRef = new LazyReference(block);

        foreach (var phi in block.PhiValues)
        {
            VerifyGeneration(phi, $"phi in {blockRef}");

            if (phi.BasicBlock != block)
            {
                AddError(
                    $"Phi {phi.ToReferenceString()} in {blockRef} has " +
                    $"BasicBlock={phi.BasicBlock.ToReferenceString()} " +
                    $"(expected {blockRef})");
            }

            for (int i = 0; i < phi.NumArguments; i++)
            {
                var arg = phi.Arguments[i];
                VerifyGeneration(arg, $"phi {phi.ToReferenceString()} arg[{i}]");
            }

            foreach (var source in phi.Sources)
            {
                VerifyGeneration(source, $"phi {phi.ToReferenceString()} source");

                bool isPred = false;
                foreach (var pred in block.Predecessors)
                {
                    if (pred == source)
                    {
                        isPred = true;
                        break;
                    }
                }
                if (!isPred)
                {
                    AddError(
                        $"Phi {phi.ToReferenceString()} in {blockRef} has " +
                        $"source {source.ToReferenceString()} which is not a " +
                        $"predecessor of the block");
                }
            }

            if (phi.Type is not null)
                VerifyGeneration(phi.Type, $"phi {phi.ToReferenceString()} type");
        }
    }

    /// <summary>
    /// Walks the linked list of non-phi values in <paramref name="block"/>,
    /// verifying generation, block/method ownership, Previous-pointer
    /// consistency, types, and operands.
    /// </summary>
    /// <param name="block">The block whose value chain to verify.</param>
    /// <param name="method">The method that owns the block.</param>
    private void VerifyValueChain(BasicBlock block, Method method)
    {
        var blockRef = new LazyReference(block);
        var methodRef = new LazyReference(method);
        BasicBlockValue? prev = null;
        var visited = new HashSet<ValueId>();

        var current = block.FirstValue;
        while (current is not null)
        {
            // Cycle detection
            if (!visited.Add(current.Id))
            {
                AddError(
                    $"Cycle in value chain of {blockRef}: " +
                    $"{current.ToReferenceString()} visited twice");
                break;
            }

            VerifyGeneration(current, $"value in {blockRef}");

            if (current.BasicBlock != block)
            {
                AddError(
                    $"Value {current.ToReferenceString()} in {blockRef} has " +
                    $"BasicBlock={current.BasicBlock.ToReferenceString()} " +
                    $"(expected {blockRef})");
            }

            if (current.BasicBlock.Method != method)
            {
                AddError(
                    $"Value {current.ToReferenceString()} in {blockRef} " +
                    $"belongs to method " +
                    $"{current.BasicBlock.Method.ToReferenceString()} " +
                    $"(expected {methodRef})");
            }

            if (current.Previous != prev)
            {
                AddError(
                    $"Value {current.ToReferenceString()} in {blockRef} has " +
                    $"Previous={current.Previous?.ToReferenceString() ?? "null"} " +
                    $"(expected {prev?.ToReferenceString() ?? "null"})");
            }

            if (current.Type is not null)
                VerifyGeneration(
                    current.Type, $"value {current.ToReferenceString()} type");

            VerifyOperands(current, method);
            if (current is MethodCall call)
                VerifyMethodCall(call, blockRef);

            prev = current;
            current = current.Next;
        }

        if (block.LastValue != prev)
        {
            AddError(
                $"Block {blockRef} LastValue=" +
                $"{block.LastValue?.ToReferenceString() ?? "null"} " +
                $"but chain tail is {prev?.ToReferenceString() ?? "null"}");
        }
    }

    /// <summary>
    /// Verifies that a call passes exactly one argument per parameter of its
    /// target. Passes and backends map call arguments to target parameters by
    /// position. External and intrinsic targets are declarations without a
    /// parameter list and are skipped.
    /// </summary>
    /// <param name="call">The call to verify.</param>
    /// <param name="blockRef">The reference string of the call's block.</param>
    private void VerifyMethodCall(MethodCall call, LazyReference blockRef)
    {
        var target = call.Target;
        if (target.HasImplementation &&
            call.Arguments.Length != target.NumParameters)
        {
            AddError(
                $"Call {call.ToReferenceString()} in {blockRef} passes " +
                $"{call.Arguments.Length} arguments to " +
                $"{target.ToReferenceString()}, which has " +
                $"{target.NumParameters} parameters");
        }
    }

    /// <summary>
    /// Verifies that every value is defined where it is used: an operand must be
    /// defined earlier in the block of its use or in a block that dominates it,
    /// and a phi argument must be defined at the end of its source block. Values
    /// that pure values read are checked where the pure value is used. A used
    /// value of the method must be in the value chain of one of its blocks: a
    /// value outside every chain has no place in the order of its block, so
    /// where it runs, if at all, depends on how a backend places it.
    /// </summary>
    /// <param name="method">The method whose values to verify.</param>
    private void VerifyDominance(Method method)
    {
        var blocks = method.Blocks;
        _reachable.Clear();
        _definitions.Clear();
        foreach (var block in blocks)
        {
            _reachable.Add(block);
            foreach (var phi in block.PhiValues)
                _definitions[phi] = (block, -1);
            int position = 0;
            for (var value = block.FirstValue; value is not null; value = value.Next)
            {
                if (!_definitions.TryAdd(value, (block, position++)))
                    break;
            }
        }

        // The dominator analysis requires every predecessor to be reachable,
        // which sealing ensures, as it links only the blocks it reaches
        foreach (var block in blocks)
        {
            foreach (var pred in block.Predecessors)
            {
                if (!_reachable.Contains(pred))
                    return;
            }
        }

        // All values of a method with a single block are in that block
        var dominators = blocks.Count > 1 ? blocks.CreateDominators() : null;

        foreach (var block in blocks)
        {
            foreach (var phi in block.PhiValues)
            {
                var sources = phi.Sources;
                for (int i = 0; i < phi.NumArguments; i++)
                {
                    if (!_reachable.Contains(sources[i]))
                        continue;
                    VerifyDefinedAt(
                        phi.Arguments[i],
                        sources[i],
                        int.MaxValue,
                        phi,
                        dominators);
                }
            }

            int position = 0;
            for (var value = block.FirstValue; value is not null; value = value.Next)
            {
                if (_definitions[value] != (block, position))
                    break;
                foreach (var operand in value.Values)
                    VerifyDefinedAt(operand, block, position, value, dominators);
                position++;
            }

            if (block.HasSeparateTerminationValue &&
                block.TerminationValue is { } termValue)
            {
                VerifyDefinedAt(termValue, block, int.MaxValue, block, dominators);
            }
        }
    }

    /// <summary>
    /// Verifies that <paramref name="operand"/>, or every basic-block value it
    /// reads if it is a pure value, is defined before the given position.
    /// </summary>
    /// <param name="operand">The used value.</param>
    /// <param name="block">The block of the use.</param>
    /// <param name="position">
    /// The position of the use in its block, or <see cref="int.MaxValue"/> for
    /// the end of the block.
    /// </param>
    /// <param name="user">The value or block that uses the operand.</param>
    /// <param name="dominators">
    /// The dominators of the method, or <see langword="null"/> if the method has
    /// a single block.
    /// </param>
    private void VerifyDefinedAt(
        Value operand,
        BasicBlock block,
        int position,
        Value user,
        Dominators<Forwards>? dominators)
    {
        if (operand is PureValue pureValue)
        {
            foreach (var read in GetPureReads(pureValue))
                VerifyDefinedAt(read, block, position, user, dominators);
            return;
        }

        if (operand is not BasicBlockValue value)
            return;
        if (!_definitions.TryGetValue(value, out var definition))
        {
            // Values of other methods are reported by the operand checks
            if (value.BasicBlock.Method == block.Method)
            {
                AddError(
                    $"{user.ToReferenceString()} uses {value.ToReferenceString()}, " +
                    "which is in no value chain of a block of the method");
            }
            return;
        }

        bool isDefined = definition.Block == block
            ? definition.Position < position
            : dominators!.Dominates(definition.Block, block);
        if (!isDefined)
        {
            AddError(
                $"{user.ToReferenceString()} uses {value.ToReferenceString()} " +
                $"of {definition.Block.ToReferenceString()} in " +
                $"{block.ToReferenceString()}, where it is not defined");
        }
    }

    /// <summary>
    /// Returns the basic-block values that <paramref name="pureValue"/> reads,
    /// directly or through nested pure values. Pure values that read nothing, such
    /// as constants, share one empty set. The nested pure values are visited with
    /// an explicit stack, as chains of pure values can be deep.
    /// </summary>
    /// <param name="pureValue">The pure value.</param>
    /// <returns>The read basic-block values.</returns>
    private HashSet<BasicBlockValue> GetPureReads(PureValue pureValue)
    {
        if (_pureReads.TryGetValue(pureValue, out var cached))
            return cached;

        // Values whose operands are being visited, which breaks cycles
        var visiting = new HashSet<PureValue>();
        var stack = new Stack<(PureValue Value, bool Expanded)>();
        stack.Push((pureValue, false));
        while (stack.TryPop(out var entry))
        {
            var (value, expanded) = entry;
            if (_pureReads.ContainsKey(value))
                continue;
            if (!expanded)
            {
                if (!visiting.Add(value))
                    continue;
                stack.Push((value, true));
                foreach (var operand in value.Values)
                {
                    if (operand is PureValue nested &&
                        !_pureReads.ContainsKey(nested) &&
                        !visiting.Contains(nested))
                    {
                        stack.Push((nested, false));
                    }
                }
                continue;
            }

            HashSet<BasicBlockValue>? reads = null;
            foreach (var operand in value.Values)
            {
                if (operand is BasicBlockValue read)
                {
                    (reads ??= []).Add(read);
                }
                else if (operand is PureValue nested &&
                    _pureReads.TryGetValue(nested, out var nestedReads) &&
                    nestedReads.Count > 0)
                {
                    (reads ??= []).UnionWith(nestedReads);
                }
            }
            _pureReads[value] = reads ?? NoPureReads;
            visiting.Remove(value);
        }
        return _pureReads[pureValue];
    }

    /// <summary>
    /// The reads of pure values that read no basic-block values. It is never
    /// modified.
    /// </summary>
    private static readonly HashSet<BasicBlockValue> NoPureReads = [];

    /// <summary>
    /// Verifies the termination value, termination condition, successor count
    /// consistency with the termination kind, and the generation of each
    /// successor of <paramref name="block"/>.
    /// </summary>
    /// <param name="block">The block whose termination to verify.</param>
    /// <param name="method">The method that owns the block.</param>
    private void VerifyTermination(BasicBlock block, Method method)
    {
        var blockRef = new LazyReference(block);

        if (block.TerminationValue is { } termValue)
        {
            VerifyGeneration(termValue, $"termination of {blockRef}");
            if (termValue is PureValue pureTermValue)
                VerifyPureValueTree(pureTermValue, method, blockRef);
            else
                VerifyOperands(termValue, method);
        }

        if (block.TerminationCondition is { } termCond &&
            termCond != block.TerminationValue)
        {
            VerifyGeneration(termCond, $"termination condition of {blockRef}");
            if (termCond is PureValue pureCond)
                VerifyPureValueTree(pureCond, method, blockRef);
            else
                VerifyOperands(termCond, method);
        }

        int numSuccessors = block.Successors.Length;
        switch (block.TerminationKind)
        {
            case BlockTerminationKind.Unconditional:
                if (numSuccessors != 1)
                {
                    AddError(
                        $"Block {blockRef} has unconditional termination but " +
                        $"{numSuccessors} successors (expected 1)");
                }
                break;
            case BlockTerminationKind.Conditional:
                if (numSuccessors != 2)
                {
                    AddError(
                        $"Block {blockRef} has conditional termination but " +
                        $"{numSuccessors} successors (expected 2)");
                }
                break;
            case BlockTerminationKind.Return:
                if (numSuccessors != 0)
                {
                    AddError(
                        $"Block {blockRef} has return termination but " +
                        $"{numSuccessors} successors (expected 0)");
                }
                break;
            case BlockTerminationKind.Switch:
                if (numSuccessors < 2)
                {
                    AddError(
                        $"Block {blockRef} has switch termination but " +
                        $"{numSuccessors} successors (expected ≥2)");
                }
                break;
        }

        foreach (var succ in block.Successors)
            VerifyGeneration(succ, $"successor of {blockRef}");
    }

    /// <summary>
    /// Verifies that every successor of <paramref name="block"/> lists it as a
    /// predecessor, and that every predecessor lists it as a successor.
    /// </summary>
    /// <param name="block">The block whose pred/succ symmetry to verify.</param>
    private void VerifyPredSuccSymmetry(BasicBlock block)
    {
        var blockRef = new LazyReference(block);

        foreach (var succ in block.Successors)
        {
            bool found = false;
            foreach (var pred in succ.Predecessors)
            {
                if (pred == block)
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                AddError(
                    $"Block {blockRef} lists {succ.ToReferenceString()} as " +
                    $"successor, but it does not list {blockRef} as predecessor");
            }
        }

        foreach (var pred in block.Predecessors)
        {
            bool found = false;
            foreach (var succ in pred.Successors)
            {
                if (succ == block)
                {
                    found = true;
                    break;
                }
            }
            if (!found)
            {
                AddError(
                    $"Block {blockRef} lists {pred.ToReferenceString()} as " +
                    $"predecessor, but it does not list {blockRef} as successor");
            }
        }
    }

    /// <summary>
    /// Verifies the generation of every operand of <paramref name="value"/>,
    /// checks that any <see cref="BasicBlockValue"/> operands belong to
    /// <paramref name="method"/>, and recursively verifies pure-value sub-trees.
    /// </summary>
    /// <param name="value">The value whose operands to verify.</param>
    /// <param name="method">The method that owns the value.</param>
    private void VerifyOperands(Value value, Method method)
    {
        var valueRef = new LazyReference(value);
        foreach (var operand in value.Values)
        {
            VerifyGeneration(operand, $"operand of {valueRef}");

            if (operand is BasicBlockValue bbOperand &&
                bbOperand.BasicBlock.Method != method)
            {
                AddError(
                    $"Value {valueRef} in method {method.ToReferenceString()} " +
                    $"references {bbOperand.ToReferenceString()} from method " +
                    $"{bbOperand.BasicBlock.Method.ToReferenceString()}");
            }

            if (operand is PureValue pureOperand)
                VerifyPureValueTree(pureOperand, method, valueRef);
        }
    }

    /// <summary>
    /// Recursively verifies the sub-tree rooted at <paramref name="pureValue"/>,
    /// skipping nodes already visited in this pass to handle DAG sharing.
    /// Checks generation, type, operands, and cross-method references.
    /// </summary>
    /// <param name="pureValue">The pure value whose sub-tree to verify.</param>
    /// <param name="method">The method that transitively owns this pure value.</param>
    /// <param name="parentRef">
    /// Reference string of the value that introduced this pure value, used in
    /// error messages.
    /// </param>
    private void VerifyPureValueTree(
        PureValue pureValue,
        Method method,
        LazyReference parentRef)
    {
        if (!_visitedPureValues.Add(pureValue.Id))
            return;
        StackGuard.EnsureSufficientStack(pureValue, method);

        var pureRef = new LazyReference(pureValue);

        if (pureValue.Type is not null)
            VerifyGeneration(pureValue.Type, $"pure value {pureRef} type");

        foreach (var operand in pureValue.Values)
        {
            VerifyGeneration(
                operand,
                $"sub-operand of pure value {pureRef} (parent: {parentRef})");

            if (operand is BasicBlockValue bbOperand &&
                bbOperand.BasicBlock.Method != method)
            {
                AddError(
                    $"Pure value {pureRef} (reachable from {parentRef} " +
                    $"in method {method.ToReferenceString()}) references " +
                    $"{bbOperand.ToReferenceString()} from method " +
                    $"{bbOperand.BasicBlock.Method.ToReferenceString()}");
            }

            if (operand is PureValue nestedPure)
                VerifyPureValueTree(nestedPure, method, parentRef);
        }
    }

    /// <summary>
    /// Records an error if <paramref name="value"/>'s generation does not match
    /// the expected generation for this pass.
    /// </summary>
    /// <param name="value">The value whose generation to check.</param>
    /// <param name="context">
    /// Human-readable description of where this value appears, used in the
    /// error message.
    /// </param>
    private void VerifyGeneration(Value value, string context)
    {
        if (value.Generation != _gen)
        {
            AddError(
                $"Generation mismatch for {value.GetType().Name}:" +
                $"{value.ToReferenceString()} " +
                $"(gen={value.Generation}, expected={_gen}) " +
                $"in context: {context}");
        }
    }

    /// <summary>
    /// Verifies the generation of a value, building the context of an error
    /// message only if the generation does not match.
    /// </summary>
    /// <param name="value">The value to check.</param>
    /// <param name="context">The lazily built context of an error message.</param>
    private void VerifyGeneration(
        Value value,
        [InterpolatedStringHandlerArgument("", nameof(value))]
        ref GenerationContextHandler context)
    {
        if (context.IsEnabled)
            VerifyGeneration(value, context.ToStringAndClear());
    }

    /// <summary>Appends an error message to the collection for this pass.</summary>
    /// <param name="message">The error message to record.</param>
    private void AddError(string message) => _errors.Add(message);

    #endregion
}

/// <summary>
/// The reference string of a value, which is only built when it is formatted
/// into an error message.
/// </summary>
/// <param name="value">The value to reference.</param>
readonly struct LazyReference(Value value)
{
    /// <summary>
    /// Returns the reference string of the value.
    /// </summary>
    public override string ToString() => value.ToReferenceString();
}

/// <summary>
/// An interpolated string handler that formats the context of a generation
/// check only if the generation of the value does not match, as a check that
/// passes is by far the most common case.
/// </summary>
[InterpolatedStringHandler]
ref struct GenerationContextHandler
{
    private DefaultInterpolatedStringHandler _handler;

    /// <summary>
    /// Creates a handler that formats only if the generation does not match.
    /// </summary>
    public GenerationContextHandler(
        int literalLength,
        int formattedCount,
        VerificationContext context,
        Value value,
        out bool isEnabled)
    {
        IsEnabled = isEnabled = value.Generation != context.Generation;
        _handler = isEnabled
            ? new DefaultInterpolatedStringHandler(literalLength, formattedCount)
            : default;
    }

    /// <summary>
    /// Returns true if the context is formatted.
    /// </summary>
    public bool IsEnabled { get; }

    /// <summary>Appends a literal.</summary>
    public void AppendLiteral(string value) => _handler.AppendLiteral(value);

    /// <summary>Appends a formatted value.</summary>
    public void AppendFormatted<T>(T value) => _handler.AppendFormatted(value);

    /// <summary>Returns the context and clears the handler.</summary>
    public string ToStringAndClear() => _handler.ToStringAndClear();
}

/// <summary>
/// Exception thrown when IR verification fails.
/// </summary>
sealed class IRVerificationException : Exception
{
    /// <summary>
    /// Constructs a new IR verification exception with a detail message.
    /// </summary>
    /// <param name="message">The verification failure details.</param>
    public IRVerificationException(string message) : base(message) { }

    /// <summary>
    /// Constructs a new IR verification exception with no message.
    /// </summary>
    public IRVerificationException() { }

    /// <summary>
    /// Constructs a new IR verification exception wrapping an inner exception.
    /// </summary>
    /// <param name="message">The verification failure details.</param>
    /// <param name="innerException">The exception that caused this failure.</param>
    public IRVerificationException(string message, Exception innerException)
        : base(message, innerException)
    { }
}

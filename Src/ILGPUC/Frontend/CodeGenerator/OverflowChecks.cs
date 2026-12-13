// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: OverflowChecks.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Collections.Generic;

namespace ILGPUC.Frontend;

partial class CodeGenerator
{
    /// <summary>
    /// The instruction indices by offset, created on first use.
    /// </summary>
    private Dictionary<int, int>? _instructionIndices;

    /// <summary>
    /// Returns true if the instruction at the given index is a checked operation
    /// of the source code. C# also checks the operations it inserts itself, in
    /// unchecked code as well: the conversions of <c>long</c> and <c>ulong</c>
    /// array indices and lengths to native integers (<c>conv.ovf.i</c>) and the
    /// multiplications of <c>stackalloc</c> sizes (<c>mul.ovf.un</c>).
    /// </summary>
    /// <param name="index">The instruction index.</param>
    /// <returns>True if the instruction is a checked operation of the source.</returns>
    private bool IsSourceOverflowCheck(int index)
    {
        var instruction = DisassembledMethod[index];
        if (!instruction.HasFlags(ILInstructionFlags.Overflow))
            return false;

        bool isIndexConversion =
            instruction.InstructionType == ILInstructionType.Conv &&
            Equals(instruction.Argument, Disassembler.NativePtrType);
        bool isSizeMultiplication =
            instruction.InstructionType == ILInstructionType.Mul &&
            instruction.HasFlags(ILInstructionFlags.Unsigned);
        if (!isIndexConversion && !isSizeMultiplication)
            return true;

        // The index is the second operand of an element access, the stored value
        // the third one, and the length the only operand of an allocation
        return FindConsumer(index, out int position) switch
        {
            ILInstructionType.Ldelem or ILInstructionType.Ldelema =>
                !isIndexConversion || position != 0,
            ILInstructionType.Stelem => !isIndexConversion || position != 1,
            ILInstructionType.Newarr => !isIndexConversion || position != 0,
            ILInstructionType.Localloc => position != 0,
            _ => true,
        };
    }

    /// <summary>
    /// Finds the instruction that takes the value which the instruction at the
    /// given index pushes onto the stack. Conditional branches are followed to
    /// their next instruction, as the values on the stack are the same on all
    /// paths, and unconditional branches to their targets.
    /// </summary>
    /// <param name="index">The index of the instruction pushing the value.</param>
    /// <param name="position">
    /// The position of the value on the stack when it is taken, 0 for the top.
    /// </param>
    /// <returns>The type of the instruction taking the value, if found.</returns>
    /// <remarks>
    /// The search is not limited to a fixed number of instructions, as the value
    /// of a store can be arbitrarily long. As the path is followed without
    /// branching, it ends after at most one visit of each instruction, unless
    /// unconditional branches form a cycle.
    /// </remarks>
    private ILInstructionType? FindConsumer(int index, out int position)
    {
        position = 0;
        int above = 0;
        int current = index + 1;
        for (int i = 0, e = DisassembledMethod.Count; i < e; ++i)
        {
            if (current >= DisassembledMethod.Count)
                return null;
            var instruction = DisassembledMethod[current];
            var (popCount, pushCount) = instruction.GetPushPopBehavior();
            if (popCount > above)
            {
                position = above;
                return instruction.InstructionType;
            }
            above += pushCount - popCount;

            if (instruction.InstructionType == ILInstructionType.Br)
            {
                var targets = (ILInstructionBranchTargets)instruction.Argument!;
                current = GetInstructionIndex(targets.GetTargetOffsets()[0]);
            }
            else if (
                instruction.IsTerminator &&
                instruction.Argument is not ILInstructionBranchTargets)
            {
                return null;
            }
            else
            {
                ++current;
            }
        }
        return null;
    }

    /// <summary>
    /// Returns the index of the instruction at the given offset.
    /// </summary>
    /// <param name="offset">The instruction offset.</param>
    /// <returns>The instruction index.</returns>
    private int GetInstructionIndex(int offset)
    {
        if (_instructionIndices is null)
        {
            _instructionIndices = new Dictionary<int, int>(DisassembledMethod.Count);
            for (int i = 0, e = DisassembledMethod.Count; i < e; ++i)
                _instructionIndices[DisassembledMethod[i].Offset] = i;
        }
        return _instructionIndices.TryGetValue(offset, out int index)
            ? index
            : DisassembledMethod.Count;
    }
}

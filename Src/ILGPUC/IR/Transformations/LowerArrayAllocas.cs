// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LowerArrayAllocas.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Roslyn.Analysis;
using System.Globalization;

namespace ILGPUC.IR.Transformations;

/// <summary>
/// Turns every stack allocation of several elements into a per-thread
/// <see cref="Global"/> in local memory, which every backend allocates.
/// </summary>
/// <remarks>
/// The frontend allocates local memory per thread on the stack when its length
/// is not a constant yet, like the length computed from the extent of a 2D or
/// 3D allocation, which inlining and constant folding make a constant. This
/// pass runs after the inlining of the backend pipeline and rejects an
/// allocation whose length is still not a compile-time constant.
/// </remarks>
sealed class LowerArrayAllocas(TransformationArgs args) : Transformation(args)
{
    /// <inheritdoc/>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        MapBasicBlockValue<Alloca>(Lower);
    }

    /// <summary>
    /// Resolves the lengths that inlining and constant folding make constants,
    /// which the O0 pipeline does not inline far enough for, like the other
    /// optimization levels, before the allocations are lowered.
    /// </summary>
    protected override Module TransformInternal(Module module)
    {
        var current = module;
        if (HasUnresolvedLengths(current))
        {
            // One length that is not constant yet runs the inliner over the whole
            // module, not only over the path to its allocation, so that every
            // inlinable helper of the kernel is inlined at O0 as well, which
            // affects debugging and the identity of the buffers of helpers (see
            // Group.GetLocalMemoryPerThread).
            //
            // This is safe at O0 although its pipeline inlines the least: the
            // passes below are the ones the O1 and O2 pipelines already ran
            // before the backend pipeline (see AddBasicOptimizations), are
            // idempotent, and keep the module in the same SSA form that the
            // later SSAConstruction and SSACleanup of the backend pipeline
            // expect. They only run for the rare module with a length that is
            // not constant yet, so the O0 pipeline is unchanged otherwise.
            // Scheduling the iterative inliner for every module before this
            // pass would inline far more at O0 than the O0 pipeline intends.
            current = Transformer.Create(
                a => new IterativeInliner(a),
                a => new SSAConstruction(a),
                a => new SSACleanup(a),
                a => new SimplifyControlFlow(a))
                .Apply(Properties, TypeInformationManager, current);
        }
        return base.TransformInternal(current);
    }

    /// <summary>
    /// Returns true if the given module has a stack allocation whose length is
    /// not a constant yet.
    /// </summary>
    private static bool HasUnresolvedLengths(Module module)
    {
        bool result = false;
        foreach (var method in module.Methods)
        {
            method.ForEachValue<Alloca>(alloca =>
                result |= !alloca.IsStaticAllocation(out _) &&
                    GetLengthKind(alloca.ArrayLengthValue.AsNotNull(), out _) ==
                        LengthKind.NotConstant);
        }
        return result;
    }

    /// <summary>
    /// Lowers an allocation of several elements to a global.
    /// </summary>
    private static Value? Lower(BasicBlockTransform transform, Alloca alloca)
    {
        int arrayLength;
        if (alloca.IsStaticAllocation(out var staticLength))
        {
            if (staticLength.Int32Value <= 1)
                return alloca;
            arrayLength = staticLength.Int32Value;
        }
        else
        {
            var kind = GetLengthKind(
                alloca.ArrayLengthValue.AsNotNull(),
                out arrayLength);
            if (kind != LengthKind.Positive)
            {
                throw new KernelCompilationException(
                    KernelDiagnostic.UnsupportedConstructId,
                    kind == LengthKind.NotPositive
                        ? string.Format(
                            CultureInfo.InvariantCulture,
                            ErrorMessages
                                .KernelDiagnosticLocalMemoryPerThreadLengthNotPositive,
                            arrayLength)
                        : ErrorMessages.KernelDiagnosticLocalMemoryPerThreadLength,
                    alloca.Location);
            }
        }

        return transform.ModuleBuilder.CreateGlobal(
            alloca.Location,
            transform.Rewrite(alloca.AllocType),
            MemoryAddressSpace.Local,
            transform.CreatePrimitiveValue(alloca.Location, arrayLength));
    }

    /// <summary>
    /// What is known about the length of an allocation.
    /// </summary>
    private enum LengthKind
    {
        /// <summary>The length is not a constant (yet).</summary>
        NotConstant,

        /// <summary>The length is a constant above zero.</summary>
        Positive,

        /// <summary>The length is a constant of zero or below.</summary>
        NotPositive,
    }

    /// <summary>
    /// Determines a constant length, also through phi values whose arguments are
    /// all the same constant.
    /// </summary>
    private static LengthKind GetLengthKind(Value value, out int length)
    {
        length = 0;
        switch (value)
        {
            case PrimitiveValue primitive:
                length = primitive.Int32Value;
                return GetKind(length);
            case PhiValue phi:
                bool found = false;
                for (int i = 0; i < phi.NumArguments; ++i)
                {
                    var argument = phi.Arguments[i];
                    if (argument == phi)
                        continue;
                    if (argument is not PrimitiveValue primitiveArgument ||
                        found && primitiveArgument.Int32Value != length)
                    {
                        return LengthKind.NotConstant;
                    }
                    length = primitiveArgument.Int32Value;
                    found = true;
                }
                return found ? GetKind(length) : LengthKind.NotConstant;
            default:
                return LengthKind.NotConstant;
        }

        static LengthKind GetKind(int length) =>
            length > 0 ? LengthKind.Positive : LengthKind.NotPositive;
    }
}

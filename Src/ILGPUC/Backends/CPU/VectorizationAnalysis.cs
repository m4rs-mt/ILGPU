// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: VectorizationAnalysis.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ILGPUC.Backends.CPU;

/// <summary>
/// Analyzes IR to determine vectorization requirements.
/// </summary>
/// <remarks>
/// Performs analysis to identify:
/// - Which values need vectorization (most values)
/// - Control flow divergence points
/// - Values that remain scalar (constants, thread indices)
/// </remarks>
sealed class VectorizationAnalysis
{
    private readonly Method _method;
    private readonly bool _vectorizeFirstParam;
    private readonly HashSet<Value> _scalarValues = [];
    private readonly HashSet<Value> _phiVisiting = [];
    private readonly HashSet<BasicBlock> _incomingScanned = [];
    private readonly Dictionary<BasicBlock, bool> _divergenceResults = [];

    /// <summary>
    /// Set when the cycle guard fired during the current nested IsScalar
    /// consultation. IsScalar collapses the guard's answer to a bool, so the
    /// walk needs this side channel to tell a genuine divergence apart from a
    /// cycle artefact reached through a branch condition.
    /// </summary>
    private bool _consultHitCycleGuard;

    /// <summary>
    /// Creates a new vectorization analysis for a method.
    /// </summary>
    /// <param name="method">The method to analyze.</param>
    /// <param name="vectorizeFirstParam">
    /// When true, the first parameter (thread index) is treated as
    /// per-lane vectorized rather than scalar. Set this for entry-point
    /// methods where the first parameter maps to <c>laneIdx</c>.
    /// </param>
    public VectorizationAnalysis(
        Method method,
        bool vectorizeFirstParam = false)
    {
        _method = method;
        _vectorizeFirstParam = vectorizeFirstParam;
        PerformAnalysis();
    }

    /// <summary>
    /// Returns true if the value should remain scalar (not vectorized).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool IsScalar(Value value)
    {
        if (_scalarValues.Contains(value) || IsIntrinsicallyScalar(value))
            return true;

        // Propagate scalarity through operations whose outputs are scalar
        // when all their inputs are scalar
        return value switch
        {
            ConvertValue conv => IsScalar(conv.Value),
            BinaryArithmeticValue bin => IsScalar(bin.Left) && IsScalar(bin.Right),
            UnaryArithmeticValue un => IsScalar(un.Value),
            CompareValue cmp => IsScalar(cmp.Left) && IsScalar(cmp.Right),
            GetField gf => IsScalar(gf.Source),
            StructureValue sv => AreAllScalar(sv),
            Predicate pred => IsScalar(pred.Condition)
                && IsScalar(pred.TrueValue)
                && IsScalar(pred.FalseValue),
            // A phi is scalar when all its incoming values are scalar
            // (guard against infinite recursion for loop-carried phis)
            PhiValue phi => AreAllPhiArgsScalar(phi) && !SelectsPerLane(phi),
            // A view load is scalar when its LEA offset is scalar
            Load load when load.Source is LoadElementAddress lea
                && lea.IsViewAccess => IsScalar(lea.Offset),
            // View property reads (Length) are always scalar — view metadata
            // is uniform across all SIMD lanes. This makes SubView length
            // computations (viewLength - offset) propagate as scalar.
            ViewPropertyValue => true,
            _ => false
        };
    }

    /// <summary>
    /// True when a phi picks between several incoming values and the pick itself
    /// is per-lane, so the merged value cannot live in a single scalar local.
    /// </summary>
    /// <remarks>
    /// Uniformity of the incoming values says nothing about uniformity of the
    /// choice between them. What decides the choice is the branch condition that
    /// guards the merge: a condition that evaluates the same in every lane sends
    /// every lane down the same arm, so the merged value is lane-independent and
    /// a scalar local holds it. A condition that varies per lane sends different
    /// lanes down different arms, and the arms execute unconditionally in the
    /// emitted code, so the last arm to run would win for every lane and flatten
    /// the selection. Only such a phi has to be carried in a vector and blended
    /// with Select.
    /// <para>
    /// Known gap: the primitive gate admits a composite-typed phi (struct, tuple)
    /// as scalar even when its condition diverges, so that merge is never blended
    /// per lane. Widening the predicate alone would not settle it — the blending
    /// path addresses elements by primitive type — so composite phis under a
    /// divergent condition need their own representation before they can be
    /// selected safely.
    /// </para>
    /// </remarks>
    private bool SelectsPerLane(PhiValue phi) =>
        phi.NumArguments > 1 &&
        phi.Type is PrimitiveType &&
        ArmConditionsDiverge(phi.BasicBlock);

    /// <summary>
    /// True when some branch condition on the path from the method entry into
    /// <paramref name="block"/> varies per lane, making the arms of that branch —
    /// and with them the incoming values the block's phis select between —
    /// lane-dependent.
    /// </summary>
    /// <remarks>
    /// Mirrors the emitter's own gate on <see cref="IsScalar"/> for an
    /// if-statement's condition, so the analysis and the emitter can never
    /// disagree about which arm a lane took.
    /// </remarks>
    private bool ArmConditionsDiverge(BasicBlock block) =>
        ArmConditionsDiverge(block, out _);

    /// <summary>
    /// Walks the incoming edges of <paramref name="block"/> looking for a lane-varying
    /// branch condition, reporting alongside the answer whether that answer rests on an
    /// incomplete walk.
    /// </summary>
    /// <param name="block">The block whose predecessors are inspected.</param>
    /// <param name="indeterminate">
    /// Set when the result came from — or inherited from — a cycle-guard hit rather
    /// than from a walk that reached the entry point. Such a result must not enter
    /// <see cref="_divergenceResults"/>: the guard firing is an artefact of the order
    /// blocks happen to be visited in, and a cached "yes" would outlive the cycle that
    /// provoked it and stick to blocks whose own walks terminated cleanly.
    /// </param>
    /// <remarks>
    /// Withholding indeterminate results matters because <see cref="IsScalar"/> is not
    /// memoised and is consulted again throughout emission — once when a variable is
    /// declared, again when the merge phi is assigned, and again on the masked-if fast
    /// path. A phi classified differently at those sites than at its declaration is
    /// precisely the scalar-declared/vector-consumed split that fails to compile.
    /// </remarks>
    private bool ArmConditionsDiverge(BasicBlock block, out bool indeterminate)
    {
        // Divergence is a property of the control-flow graph, not of the query,
        // so completed results are reusable across phi visits. Without the cache
        // a diamond-heavy CFG re-walks shared prefixes once per path (exponential
        // in nesting depth).
        if (_divergenceResults.TryGetValue(block, out var cached))
        {
            indeterminate = false;
            return cached;
        }

        // An irreducible cycle means the walk cannot terminate. Assume divergence
        // so the phi stays in a vector rather than risking a flattened selection.
        if (!_incomingScanned.Add(block))
        {
            _consultHitCycleGuard = true;
            indeterminate = true;
            return true;
        }

        bool diverges = false;
        bool inheritedGuess = false;
        try
        {
            foreach (var pred in block.Predecessors)
            {
                var condition = pred.TerminationCondition;
                if (condition is not null)
                {
                    // Sample the guard flag around the nested consultation: a phi
                    // inside the condition can re-enter this walk and hit the cycle
                    // guard, and that hit must count as a guess here too.
                    _consultHitCycleGuard = false;
                    if (!IsScalar(condition))
                    {
                        diverges = true;
                        inheritedGuess |= _consultHitCycleGuard;
                        break;
                    }
                }

                if (ArmConditionsDiverge(pred, out var predGuessed))
                {
                    diverges = true;
                    inheritedGuess |= predGuessed;
                    break;
                }
            }
        }
        finally
        {
            _incomingScanned.Remove(block);
        }

        // Cache only conclusions drawn from a complete walk. Anything downstream of
        // a cycle guard is a guess, and guessing must stay provisional all the way
        // up the chain rather than crystallising into a permanent answer.
        if (!inheritedGuess)
            _divergenceResults[block] = diverges;

        indeterminate = inheritedGuess;
        return diverges;
    }

    /// <summary>
    /// Checks if all phi arguments are scalar. Uses a guard set to prevent
    /// infinite recursion for loop-carried phis that reference themselves.
    /// </summary>
    private bool AreAllPhiArgsScalar(PhiValue phi)
    {
        // Guard against cycles: if we're already checking this phi,
        // conservatively say it's not scalar for primitive types.
        // For struct-typed phis (like loop-invariant view parameters),
        // optimistically assume scalar — a struct phi that only
        // self-references through field extract/reconstruct IS scalar
        // if its initial value is scalar.
        if (!_phiVisiting.Add(phi))
            return phi.Type is StructureType;

        try
        {
            for (int i = 0; i < phi.NumArguments; i++)
            {
                if (!IsScalar(phi.Arguments[i]))
                    return false;
            }
            return true;
        }
        finally
        {
            _phiVisiting.Remove(phi);
        }
    }

    /// <summary>
    /// Analyzes the given structure value and determined whether all values are scalar.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool AreAllScalar(StructureValue sv)
    {
        foreach (var v in sv.Values)
        {
            if (!IsScalar(v))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Returns true for values that are always scalar regardless of analysis.
    /// This catches PureValues that may not be visited by block-based analysis.
    /// In CPU vectorized mode, per-lane values (GroupIndex,
    /// SubGroupLaneIndex) are NOT scalar — they vary per lane.
    /// SubGroupIndex (warp index) IS scalar — the CPU model uses a single warp.
    /// Parameters are handled in <see cref="PerformAnalysis"/> — the first
    /// entry-point parameter (thread index) may be vectorized.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsIntrinsicallyScalar(Value value) => value is
        GridIndexValue or
        GridDimensionValue or
        GroupDimensionValue or
        SubGroupDimensionValue or
        SubGroupIndexValue or
        PrimitiveValue or
        NullValue;

    /// <summary>
    /// Performs the vectorization analysis.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void PerformAnalysis()
    {
        // Mark parameters as scalar. When vectorizeFirstParam is set,
        // the first parameter (the thread index) is vectorized — it maps
        // to the per-lane laneIdx array rather than the scalar baseIndex.
        //
        // For non-entry methods with callers in this module, propagate
        // scalarity from the call site: if the caller passes a per-lane
        // (vectorized) argument, the parameter must also be vectorized.
        // This handles MetalKernelLowering-added parameters like groupIdx
        // (Group.Index → per-lane) vs gridIdx (Grid.Index → scalar).
        var vectorizedParams = _vectorizeFirstParam
            ? null
            : FindVectorizedParamsFromCallSites();

        foreach (var param in _method.Parameters)
        {
            if (_vectorizeFirstParam && param.Index == 0)
                continue;
            if (vectorizedParams is not null && vectorizedParams.Contains(param.Index))
                continue;
            _scalarValues.Add(param);
        }

        foreach (var block in _method)
        {
            foreach (var value in block.Values)
                AnalyzeValue(value);
        }
    }

    /// <summary>
    /// Finds parameter indices that receive per-lane (vectorized) arguments
    /// at any call site within the module. A parameter is vectorized if any
    /// caller passes a non-scalar value (e.g., GroupIndexValue) for it.
    /// </summary>
    private HashSet<int>? FindVectorizedParamsFromCallSites()
    {
        HashSet<int>? result = null;
        var module = _method.Module;
        foreach (var caller in module.Methods)
        {
            caller.ForEachValue<MethodCall>(call =>
            {
                if (call.Target != _method)
                    return;
                for (int i = 0; i < call.Arguments.Length; i++)
                {
                    var arg = call.Arguments[i];
                    // Per-lane device constants are NOT intrinsically scalar
                    if (!IsIntrinsicallyScalar(arg))
                    {
                        result ??= [];
                        result.Add(i);
                    }
                }
            });
        }
        return result;
    }

    /// <summary>
    /// Analyzes a single value to determine its vectorization status.
    /// </summary>
    private void AnalyzeValue(Value value)
    {
        switch (value)
        {
            case GridIndexValue:
            case GridDimensionValue:
            case GroupDimensionValue:
            case SubGroupDimensionValue:
            case SubGroupIndexValue:
                _scalarValues.Add(value);
                break;

            case PrimitiveValue primitive:
                _scalarValues.Add(primitive);
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Gets the C# type name for a value (scalar or vectorized).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public string GetTypeName(Value value, CPULanguageConfiguration config)
    {
        var baseType = value.Type;

        // Scalar values use their natural type
        if (IsScalar(value))
            return GetScalarTypeName(baseType, config);

        // Vectorized pointer values → nint[] (per-lane addresses)
        if (baseType is PointerType)
            return "nint[]";

        // Vectorized view values → CPURuntimeView<elementType>
        if (baseType is ViewType view)
            return $"CPURuntimeView<{GetScalarTypeName(view.ElementType, config)}>";

        // Vectorized primitive values use Tensor<T>
        if (baseType is PrimitiveType primitive)
            return config.GetVectorTypeName(primitive.BasicValueType);

        // For non-primitive types, use scalar type for now
        return GetScalarTypeName(baseType, config);
    }

    /// <summary>
    /// Gets the scalar type name for a type value.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static string GetScalarTypeName(
        TypeValue type,
        CPULanguageConfiguration config)
    {
        if (type is PrimitiveType primitive)
            return config.GetPrimitiveTypeName(primitive.BasicValueType);
        else if (type is PointerType pointer)
            return GetScalarTypeName(pointer.ElementType, config) + "*";
        else if (type is VoidType)
            return "void";
        else if (type is ViewType view)
            return $"CPURuntimeView<{GetScalarTypeName(view.ElementType, config)}>";
        else if (type is StructureType structure)
            return $"struct_{structure.Id}";
        else if (type is StringType)
            return "string";
        else if (type is ArrayType arrayType)
            return GetScalarTypeName(arrayType.ElementType, config) + "[]";
        else if (type is HandleType)
            return "nint";
        else if (type is PaddingType paddingType)
            return config.GetPrimitiveTypeName(paddingType.BasicValueType);
        else
            throw new System.NotSupportedException(
                $"Unsupported type in CPU backend: {type.GetType().Name}");
    }
}

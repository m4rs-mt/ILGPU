// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CPUMethodEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPUC.IR;
using ILGPUC.IR.Analyses;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Buffers;
using System.Collections.Generic;

namespace ILGPUC.Backends.CPU;

/// <summary>
/// Method emitter for CPU backend with Tensor&lt;T&gt;-based vectorization support.
/// </summary>
/// <remarks>
/// Emits vectorized methods using Tensor&lt;T&gt; and masked execution semantics.
/// Every block is emitted once in the order of a <see cref="CPUBlockSchedule"/>
/// with predicated (masked) execution: the lanes taking each branch run the
/// target block under an activeMask Tensor&lt;bool&gt;.
/// </remarks>
sealed partial class CPUMethodEmitter(
    GenerationContext context,
    bool emitDebugSymbols,
    bool poolBuffers = false)
{
    /// <summary>
    /// The parameter of a helper method holding the caller's active mask.
    /// </summary>
    private const string CallerMaskName = "_callerMask";

    /// <summary>
    /// The parameter of a helper method holding the caller's lane indices.
    /// </summary>
    private const string CallerLanesName = "_callerLanes";

    /// <summary>
    /// The parameter of a helper method holding the indices of the caller's
    /// lanes within their group.
    /// </summary>
    private const string CallerGroupLanesName = "_callerGroupLanes";

    /// <summary>
    /// The parameter of a helper method holding the indices of the caller's
    /// lanes within their warp.
    /// </summary>
    private const string CallerWarpLanesName = "_callerWarpLanes";

    private readonly Dictionary<Method, VectorizationAnalysis> _analyses = [];
    private readonly HashSet<Method> _pendingAnalyses = [];
    private CPUExpressionEmitter? _expressionEmitter;
    private int _layoutCounter;

    /// <summary>
    /// Gets the buffer pool metadata computed during code generation.
    /// Only available after <see cref="EmitMethodImplementations"/> has run.
    /// </summary>
    public BufferPoolMetadata? BufferPool { get; private set; }

    /// <summary>
    /// Emits method implementations with vectorization support.
    /// </summary>
    public void EmitMethodImplementations()
    {
        foreach (var method in context.Module.MethodsInReversePostOrder)
        {
            if (!method.HasImplementation)
                continue;

            EmitVectorizedMethod(method);
        }
    }

    /// <summary>
    /// Emits a single vectorized method implementation.
    /// </summary>
    private void EmitVectorizedMethod(Method method)
    {
        bool isEntryPoint = method == context.Module.EntryPoint;
        var analysis = GetAnalysis(method)
            ?? throw new System.NotSupportedException(
                $"Recursive calls of '{method.Name}' are not supported by the " +
                "CPU backend.");

        // Schedule the blocks for masked execution
        var schedule = new CPUBlockSchedule(method);
        _schedule = schedule;

        // For entry point in pooled mode, compute buffer pool metadata
        // before emitting the signature (the signature needs the pool slots).
        if (poolBuffers && isEntryPoint)
        {
            var codePlacement = method.CreateCodePlacement();
            var config = (CPULanguageConfiguration)context.LanguageConfig;
            var allocator = new VectorBufferAllocator(
                method, codePlacement, analysis, config, schedule);
            var meta = allocator.Allocate();
            // Only use the pool when there are actual buffer slots or masks to
            // pool; otherwise fall through to non-pooled behavior.
            if (meta.Slots.Count > 0 ||
                schedule.LinearOrder.Exists(b => !schedule.HasElidedMask(b)))
            {
                BufferPool = meta;
            }
        }

        // Emit BufferPool class before the entry point method
        if (poolBuffers && BufferPool != null && isEntryPoint)
        {
            EmitBufferPoolClass();
            context.WriteLine();
        }

        // Add kernel attribute for entry point
        if (isEntryPoint)
            context.Write(context.LanguageConfig.KernelAttribute + " ");

        // Emit method signature (uses original parameter names)
        EmitMethodSignature(method, analysis);
        context.WriteLine();
        context.OpenScope();

        // The generated code is compiled with the project that launches the
        // kernel, which may check arithmetic for overflow, while the integer
        // operations of the kernel wrap around
        context.WriteLine("unchecked");
        context.OpenScope();

        // Emit vectorization setup (lane indices, active mask)
        EmitVectorizationSetup(isEntryPoint, method);

        // Emit global backing storage (local arrays, shared memory)
        if (isEntryPoint)
            EmitGlobalDeclarations();

        // Redirect the entry point's first parameter to laneIdx — but ONLY
        // when the launch passes it as the thread index: the Index1D/2D/3D
        // of auto-sized launches and the KernelIndex of grouped launches.
        // Grouped kernels without an index parameter read the grid and group
        // indices internally, so their first parameter is a real kernel
        // parameter, even if it has the type of an index, and must NOT be
        // aliased.
        if (HasEntryPointIndex(method))
        {
            var param0 = method.Parameters[0];
            if (param0.Type is StructureType indexStruct
                && IsIndexStructType(indexStruct))
            {
                // Multi-dim index: decompose laneIdx into X, Y (, Z) arrays
                EmitIndexDecomposition(indexStruct, param0, analysis);
            }
            else if (param0.Type is StructureType kernelIndex
                && IsKernelIndexStructType(kernelIndex))
            {
                // Grouped launch: the group index differs per lane
                EmitKernelIndexDecomposition(param0);
            }
            else if (param0.Type is PrimitiveType { BasicValueType: BasicValueType.Int32 })
            {
                // 1D index (Index1D → int): alias to laneIdx
                context.SetValueName(param0, "laneIdx");
            }
            else if (param0.Type is PrimitiveType
                { BasicValueType: BasicValueType.Int64 })
            {
                // 1D long index (LongIndex1D → long): alias to the lane
                // indices widened to long
                EmitLongLaneIndices(param0);
            }
            // else: a first parameter that is not an index type is left alone.
            // This is not an error: code that is generated without the launch of
            // its kernel assumes the default launch, which passes an index, for
            // kernels whose first parameter is a view, and the launcher of a real
            // launch always matches the parameter to the index of the kernel.
        }

        // Emit method body with vectorized control flow
        EmitVectorizedMethodBody(method, analysis);

        // Non-entry methods with return values: emit the return statement.
        // The exit block's TerminationValue holds the merged return value
        // (a phi/select after EnsureUniqueExitBlock).
        if (!isEntryPoint && method.Type is not VoidType)
        {
            var retVal = method.ExitBlock.TerminationValue;
            var returnType = GetLaneElementType(method.Type) ?? "int";
            if (retVal is not null && analysis.IsScalar(retVal))
            {
                // Uniform return values are broadcast to all lanes
                var elemType = GetVectorElementType(retVal) ?? "int";
                var expr = new ExpressionEmitter(context, new TypeEmitter(context))
                    .EmitExpression(retVal);
                expr = ConvertLayout(expr, elemType, returnType);
                context.WriteLine(
                    $"return CPUVectorIntrinsics.Broadcast<{returnType}>(" +
                    $"{CPUExpressionEmitter.ToLaneElement(expr, returnType)}, " +
                    "SIMDWidth);");
            }
            else if (retVal is not null)
            {
                var retName = GetLaneOperand(retVal, analysis);
                retName = ConvertLaneLayout(
                    retName, GetVectorElementType(retVal), returnType);
                context.WriteLine($"return {retName};");
            }
        }

        context.CloseScope(); // unchecked
        context.CloseScope();

        // Map the code after the method to the generated file again
        if (emitDebugSymbols)
            context.WriteLine("#line default");
        context.WriteLine();
    }

    /// <summary>
    /// Emits a method signature. When pooling is enabled and this is the entry
    /// point, appends pool buffer parameters and a laneIdx parameter.
    /// </summary>
    private void EmitMethodSignature(
        Method method,
        VectorizationAnalysis analysis)
    {
        bool isEntryPoint = method == context.Module.EntryPoint;
        var typeEmitter = new TypeEmitter(context);

        // Non-entry methods are vectorized helpers emitted in the
        // same static class — return type must be T[] for non-void.
        var returnType = !isEntryPoint && method.Type is not VoidType
            ? GetLaneArrayTypeName(method.Type, typeEmitter)
            : typeEmitter.GetTypeName(method.Type);
        var methodName = isEntryPoint
            ? "KernelEntryPoint"
            : context.GetValueName(method);

        // All methods in the static class must be static; helpers may take
        // and return uniform pointers
        if (!isEntryPoint)
            context.Write("static unsafe ");
        context.Write($"{returnType} {methodName}(");

        // Emit parameters — vectorized params become T[] arrays
        bool first = true;
        foreach (var param in method.Parameters)
        {
            if (!first)
                context.Write(", ");
            first = false;

            var typeName = typeEmitter.GetTypeName(param.Type);
            // Entry point's first param: for multi-dim kernels (Index2D/3D)
            // and long indices, emit the linear base index of the launcher
            // instead of the index type: an int base of the lane indices, or
            // a long base that long, 2D and 3D launches add to the lane
            // numbers. The
            // decomposition into X/Y/Z happens in EmitIndexDecomposition, the
            // widening of long indices in EmitLongLaneIndices.
            if (IsEntryPointIndex(param)
                && (param.Type is StructureType pSt && IsIndexStructType(pSt)
                    || param.Type is PrimitiveType
                        { BasicValueType: BasicValueType.Int64 }))
            {
                typeName = context.Launch.HasLongLinearIds ? "long" : "int";
            }
            // Non-entry methods: vectorized params become T[] arrays.
            // Entry point params keep their IR types — the first param
            // is aliased to laneIdx in EmitVectorizationSetup.
            else if (!isEntryPoint && !analysis.IsScalar(param))
            {
                typeName = GetLaneArrayTypeName(param.Type, typeEmitter);
            }
            var paramName = context.GetValueName(param);
            context.Write($"{typeName} {paramName}");
        }

        // Helpers run for the active lanes of their caller
        if (method != context.Module.EntryPoint)
        {
            if (!first)
                context.Write(", ");
            context.Write(
                $"bool[] {CallerMaskName}, int[] {CallerLanesName}, " +
                $"int[] {CallerGroupLanesName}, int[] {CallerWarpLanesName}");

            // The local and shared memory of the entry point it uses
            foreach (var global in context.GetHelperScopeGlobals(method))
            {
                context.Write(
                    $", CPURuntimeView<{GetGlobalElementType(global)}> " +
                    context.GetValueName(global));
            }
        }

        // Append pool or activeLanes parameter for entry point
        if (method == context.Module.EntryPoint)
        {
            if (!first)
                context.Write(", ");
            if (poolBuffers && BufferPool != null)
                context.Write("BufferPool pool");
            else
                context.Write("int _activeLanes");

            // Dimension parameters for multi-dim index reconstruction.
            // Only add dim params when the first parameter is a pure
            // numeric struct (Index2D/Index3D). Structs with pointer/view
            // dependencies (e.g. ArrayView) are user parameters from
            // grouped kernels and must not be treated as multi-dim indices.
            if (HasEntryPointIndex(method)
                && method.Parameters[0].Type is StructureType idxSt
                && IsIndexStructType(idxSt))
            {
                var dimType = context.Launch.IsLong ? "long" : "int";
                if (idxSt.NumFields >= 2)
                    context.Write($", {dimType} _dimX, {dimType} _dimY");
                if (idxSt.NumFields >= 3)
                    context.Write($", {dimType} _dimZ");
            }
        }

        context.Write(")");
    }

    /// <summary>
    /// Returns the type of the per-lane array holding values of the given
    /// type. Per-lane pointers are stored as addresses (<c>nint[]</c>).
    /// </summary>
    private static string GetLaneArrayTypeName(
        TypeValue type,
        TypeEmitter typeEmitter) =>
        type is PointerType ? "nint[]" : typeEmitter.GetTypeName(type) + "[]";

    /// <summary>
    /// Emits the vectorization setup code (lane indices tensor, active mask).
    /// In pooled mode, laneIdx comes as a parameter so only activeMask is created.
    /// For non-pooled entry points, laneIdx is initialized from the scalar
    /// baseIndex parameter so that per-lane indices are correct.
    /// </summary>
    private void EmitVectorizationSetup(bool isEntryPoint, Method? method = null)
    {
        if (poolBuffers && BufferPool != null && isEntryPoint)
        {
            // Pooled mode: alias pool arrays as locals.
            // pool.Clear(baseIndex, activeLanes) initializes laneIdx and
            // activeMask with per-lane offsets and bounds masking.
            context.WriteLine("var laneIdx = pool.laneIdx;");
            context.WriteLine(
                $"var {CPUIntrinsicEmitter.GroupLanesName} = pool.groupLanes;");
            context.WriteLine(
                $"var {CPUIntrinsicEmitter.WarpLanesName} = pool.warpLanes;");
            EmitLaneNumbering();
            context.WriteLine(
                $"var {CPUExpressionEmitter.ActiveMaskName} = pool.activeMask;");
            context.WriteLine();
        }
        else if (!isEntryPoint)
        {
            // Helpers use the lanes of their caller and copy its active mask,
            // which their own control flow modifies.
            context.WriteLine($"var laneIdx = {CallerLanesName};");
            context.WriteLine(
                $"var {CPUIntrinsicEmitter.GroupLanesName} = " +
                $"{CallerGroupLanesName};");
            context.WriteLine(
                $"var {CPUIntrinsicEmitter.WarpLanesName} = " +
                $"{CallerWarpLanesName};");
            context.WriteLine(
                $"var {CPUExpressionEmitter.ActiveMaskName} = " +
                $"CPUVectorIntrinsics.CopyMask({CallerMaskName});");
            context.WriteLine();
        }
        else
        {
            // Non-pooled entry point: create laneIdx locally
            context.WriteLine("// Lane indices for vectorized execution");
            context.WriteLine(
                "var laneIdx = CPUVectorIntrinsics.CreateLaneIndices(SIMDWidth);");
            context.WriteLine(
                $"var {CPUIntrinsicEmitter.GroupLanesName} = " +
                "CPUVectorIntrinsics.CreateLaneIndices(SIMDWidth);");
            context.WriteLine(
                $"var {CPUIntrinsicEmitter.WarpLanesName} = " +
                "CPUVectorIntrinsics.CreateLaneIndices(SIMDWidth);");
            EmitLaneNumbering();

            // For non-pooled entry points, initialize laneIdx with the
            // baseIndex offset so per-lane indices are [base, base+1, ...].
            // Grouped kernels take no linear base index, and long, 2D and 3D
            // launches add their long base to the lane numbers.
            if (isEntryPoint && method != null && method.Parameters.Count > 0
                && !context.Launch.IsGrouped && !context.Launch.HasLongLinearIds)
            {
                var paramName = context.GetValueName(method.Parameters[0]);
                context.WriteLine(
                    $"CPUVectorIntrinsics.InitLaneIndices(laneIdx, {paramName});");
            }

            context.WriteLine();

            // Initialize active mask with proper bounds masking.
            context.WriteLine("// Active mask for predicated execution");
            context.WriteLine(
                $"var {CPUExpressionEmitter.ActiveMaskName} = " +
                $"CPUVectorIntrinsics.CreateAllTrueMask(SIMDWidth);");
            if (isEntryPoint)
            {
                context.WriteLine(
                    $"CPUVectorIntrinsics.InitActiveMask(" +
                    $"{CPUExpressionEmitter.ActiveMaskName}, _activeLanes);");
            }
            context.WriteLine();
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="st"/> is a pure
    /// numeric struct suitable for multi-dim index decomposition (e.g.
    /// Index2D, Index3D). Structs that carry pointer or view dependencies
    /// (e.g. ArrayView, user structs with pointers) are user parameters
    /// from grouped kernels and must not be treated as index types.
    /// </summary>
    internal static bool IsIndexStructType(StructureType st)
    {
        if (st.HasFlags(TypeFlags.PointerDependent | TypeFlags.ViewDependent))
            return false;
        // Index structs (Index2D, Index3D) have homogeneous primitive fields
        // (all i32 or all i64). This distinguishes them from KernelIndex
        // {i64 GridIndex, i32 GroupIndex} which has mixed field types and
        // should NOT be treated as a multi-dimensional index.
        if (st.NumFields < 2)
            return false;
        var first = st.Fields[0];
        if (first is not PrimitiveType)
            return false;
        for (int i = 1; i < st.NumFields; i++)
        {
            if (st.Fields[i] != first)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Numbers the lanes of an entry point call within their warp and within
    /// their group. A group runs in one call, so the group offset that the
    /// launcher sets is always 0.
    /// </summary>
    private void EmitLaneNumbering()
    {
        context.WriteLine(
            $"CPUVectorIntrinsics.InitLaneIndices(" +
            $"{CPUIntrinsicEmitter.GroupLanesName}, " +
            $"{CPUIntrinsicEmitter.GroupOffsetName});");
        context.WriteLine(
            $"CPUVectorIntrinsics.InitLaneIndices(" +
            $"{CPUIntrinsicEmitter.WarpLanesName}, 0);");
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="method"/> is the
    /// entry point and the launch passes the thread index as its first
    /// parameter. The launch decides this, since the first parameter of a
    /// grouped kernel without an index parameter may have the type of an
    /// index.
    /// </summary>
    private bool HasEntryPointIndex(Method method) =>
        method == context.Module.EntryPoint
        && method.Parameters.Count > 0
        && context.Launch.HasIndexParameter;

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="param"/> is the
    /// thread index of the entry point (see <see cref="HasEntryPointIndex"/>).
    /// </summary>
    private bool IsEntryPointIndex(Parameter param) =>
        param.Index == 0 && HasEntryPointIndex(param.Scope);

    /// <summary>
    /// Returns <see langword="true"/> when the entry point's first parameter of
    /// type <paramref name="st"/> is decomposed into per-lane field arrays: a
    /// multi-dim index or a <c>KernelIndex</c>.
    /// </summary>
    private static bool IsDecomposedIndexType(StructureType st) =>
        IsIndexStructType(st) || IsKernelIndexStructType(st);

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="st"/> has the
    /// exact shape of <c>ILGPU.KernelIndex</c> — two primitive fields
    /// <c>{i64 GridIndex, i32 GroupIndex}</c>. Unlike
    /// <see cref="IsIndexStructType"/>, which only recognises homogeneous
    /// multi-dim index structs, this check identifies the <c>KernelIndex</c>
    /// of grouped launches. It only applies to a first parameter that the
    /// launch passes as the index (see <see cref="HasEntryPointIndex"/>): a
    /// user structure of the same shape may be the first parameter of a
    /// grouped kernel without an index.
    /// </summary>
    internal static bool IsKernelIndexStructType(StructureType st)
    {
        if (st.NumFields != 2)
            return false;
        if (st.HasFlags(TypeFlags.PointerDependent | TypeFlags.ViewDependent))
            return false;
        return st.Fields[0] is PrimitiveType
                { BasicValueType: BasicValueType.Int64 }
            && st.Fields[1] is PrimitiveType
                { BasicValueType: BasicValueType.Int32 };
    }

    /// <summary>
    /// Returns true if any field of the StructureValue is vectorized.
    /// </summary>
    private static bool HasVectorizedField(
        StructureValue sv,
        VectorizationAnalysis analysis)
    {
        for (int i = 0; i < sv.Count; i++)
        {
            if (!analysis.IsScalar(sv.Values[i]))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Decomposes linear laneIdx into per-field arrays for multi-dim index
    /// parameters (Index2D/3D). Registers GetField results so that
    /// <c>extractvalue %struct param_0, 0</c> resolves to the X array, etc.
    /// </summary>
    private void EmitIndexDecomposition(
        StructureType indexStruct,
        Parameter param0,
        VectorizationAnalysis analysis)
    {
        int numFields = indexStruct.NumFields;
        var config = (CPULanguageConfiguration)context.LanguageConfig;

        context.WriteLine("// Decompose linear index into multi-dim components");
        // Declare per-field arrays of the field type: int for Index2D/3D and
        // long for LongIndex2D/3D
        var fieldType = new TypeEmitter(context).GetTypeName(indexStruct.Fields[0]);
        var fieldNames = new string[numFields];
        for (int f = 0; f < numFields; f++)
        {
            var fieldName = $"_idx_{StructureType.GetFieldName(f)}";
            fieldNames[f] = fieldName;
            context.WriteLine($"var {fieldName} = new {fieldType}[SIMDWidth];");
        }

        // Decompose linear index into multi-dim components.
        // Row-major (X-fastest): X = linear % dimX, Y = linear / dimX
        context.WriteLine("for (int _d = 0; _d < SIMDWidth; _d++)");
        context.OpenScope();
        context.WriteLine(context.Launch.HasLongLinearIds
            ? $"long _li = {context.GetValueName(param0)} + laneIdx[_d];"
            : "int _li = laneIdx[_d];");
        // The fields of int indices lie within their int dimensions
        var cast = context.Launch.HasLongLinearIds && !context.Launch.IsLong
            ? $"({fieldType})"
            : string.Empty;
        // The product of the dimensions of an int launch of more than
        // int.MaxValue threads exceeds int, so it is widened before multiplying
        var area = context.Launch.HasLongLinearIds
            ? "((long)_dimX * _dimY)"
            : "(_dimX * _dimY)";
        if (numFields == 2)
        {
            context.WriteLine($"{fieldNames[0]}[_d] = {cast}(_li % _dimX);");
            context.WriteLine($"{fieldNames[1]}[_d] = {cast}(_li / _dimX);");
        }
        else if (numFields >= 3)
        {
            context.WriteLine($"{fieldNames[0]}[_d] = {cast}(_li % _dimX);");
            context.WriteLine($"{fieldNames[1]}[_d] = {cast}((_li / _dimX) % _dimY);");
            context.WriteLine($"{fieldNames[2]}[_d] = {cast}(_li / {area});");
        }
        context.CloseScope();
        context.WriteLine();

        // Register the decomposed fields. When the code accesses
        // GetField(param_0, fieldIndex), it should resolve to the
        // per-field array name instead of emitting source.FieldN.
        param0.Scope.Blocks.ForEachValue<GetField>(gf =>
        {
            if (gf.Source == param0 && gf.FieldSpan.Index < numFields)
            {
                context.SetValueName(gf, fieldNames[gf.FieldSpan.Index]);
                context.MarkNeedsVariable(gf);
            }
        });
    }

    /// <summary>
    /// Aliases the long index parameter of a <c>LongIndex1D</c> launch to the
    /// lane indices widened to long, which long launches add to their long
    /// base index.
    /// </summary>
    private void EmitLongLaneIndices(Parameter param0)
    {
        const string lanes = "_idx_long";
        var baseIndex = context.Launch.IsLong
            ? $"{context.GetValueName(param0)} + "
            : string.Empty;
        context.WriteLine("// Widen the lane indices to the long index");
        context.WriteLine($"var {lanes} = new long[SIMDWidth];");
        context.WriteLine("for (int _d = 0; _d < SIMDWidth; _d++)");
        context.WriteLine($"    {lanes}[_d] = {baseIndex}laneIdx[_d];");
        context.WriteLine();
        context.SetValueName(param0, lanes);
    }

    /// <summary>
    /// Decomposes the <c>KernelIndex</c> parameter of a grouped launch into
    /// per-lane field arrays: the grid index of the group, which the launcher
    /// passes, and the index of each lane within the group.
    /// </summary>
    private void EmitKernelIndexDecomposition(Parameter param0)
    {
        var paramName = context.GetValueName(param0);
        var gridIndex = $"_idx_{StructureType.GetFieldName(0)}";
        var groupIndex = $"_idx_{StructureType.GetFieldName(1)}";
        context.WriteLine("// Decompose the kernel index into per-lane components");
        context.WriteLine($"var {gridIndex} = new long[SIMDWidth];");
        context.WriteLine(
            $"CPUVectorIntrinsics.Broadcast<long>({gridIndex}, " +
            $"{paramName}.{StructureType.GetFieldName(0)});");
        context.WriteLine($"var {groupIndex} = new int[SIMDWidth];");
        context.WriteLine(
            $"{CPUIntrinsicEmitter.GroupLanesName}.CopyTo({groupIndex}, 0);");

        // Other uses of the whole index, such as helper calls, take the index
        // of every lane
        var lanes = $"_idx_{paramName}";
        var typeName = new TypeEmitter(context).GetTypeName(param0.Type);
        context.WriteLine($"var {lanes} = new {typeName}[SIMDWidth];");
        context.WriteLine("for (int _d = 0; _d < SIMDWidth; _d++)");
        context.OpenScope();
        context.WriteLine($"{lanes}[_d] = {paramName};");
        context.WriteLine(
            $"{lanes}[_d].{StructureType.GetFieldName(1)} = {groupIndex}[_d];");
        context.CloseScope();
        context.WriteLine();
        context.SetValueName(param0, lanes);

        string[] fieldNames = [gridIndex, groupIndex];
        param0.Scope.Blocks.ForEachValue<GetField>(gf =>
        {
            if (gf.Source == param0 && gf.FieldSpan.Index < fieldNames.Length)
            {
                context.SetValueName(gf, fieldNames[gf.FieldSpan.Index]);
                context.MarkNeedsVariable(gf);
            }
        });
    }

    /// <summary>
    /// Emits local storage for Global values in Local or Shared address
    /// spaces. These are backing stores for local arrays and shared memory.
    /// Each global is allocated as stackalloc and wrapped in a
    /// <c>CPURuntimeView&lt;T&gt;</c> so that view operations (GatherLoad,
    /// ScatterStore, indexer) work correctly.
    /// </summary>
    private void EmitGlobalDeclarations()
    {
        bool hasGlobals = false;

        foreach (var global in context.Module.Globals)
        {
            var arrayLen = global.ArrayLength?.Int32Value ?? 1;
            var name = context.GetValueName(global);
            var elemType = GetGlobalElementType(global);

            if (!hasGlobals)
            {
                context.WriteLine("// Local/shared memory backing storage");
                hasGlobals = true;
            }

            // Read-only tables in memory shared by all lanes are views over their
            // pinned static arrays
            if (global.IsTable && global.AddressSpace != MemoryAddressSpace.Local)
            {
                context.WriteLine($"CPURuntimeView<{elemType}> {name};");
                context.WriteLine(
                    $"fixed ({elemType}* _gptr_{global.Id} = " +
                    $"{GetTableName(global)})");
                context.WriteLine(
                    $"    {name} = new CPURuntimeView<{elemType}>(" +
                    $"_gptr_{global.Id}, {arrayLen});");
                continue;
            }

            var elemSize = global.AllocType.Size;
            var totalSize = arrayLen * elemSize;
            // Local arrays are private to each lane: allocate one copy per
            // lane (shared memory stays a single copy for all lanes).
            var storageSize = global.AddressSpace == MemoryAddressSpace.Local
                ? $"SIMDWidth * {totalSize}"
                : $"{totalSize}";
            var storageName = $"_gstorage_{global.Id}";

            if (UsesHeapCopies(global))
            {
                // The copies of a large table do not fit the stack: every thread
                // keeps a pinned buffer of the copies, which all launches of the
                // thread reuse
                var copies = GetTableCopiesName(global);
                context.WriteLine(
                    $"if ({copies} is null || {copies}.Length < {storageSize})");
                context.WriteLine(
                    $"    {copies} = GC.AllocateUninitializedArray<byte>(" +
                    $"{storageSize}, pinned: true);");
                context.WriteLine(
                    $"Span<byte> {storageName} = " +
                    $"new Span<byte>({copies}, 0, {storageSize});");
            }
            else
            {
                // Allocate raw storage on the stack
                context.WriteLine(
                    $"Span<byte> {storageName} = stackalloc byte[{storageSize}];");
            }
            // Wrap in CPURuntimeView<T> via fixed pointer
            context.WriteLine(
                $"CPURuntimeView<{elemType}> {name};");
            context.WriteLine(
                $"fixed ({elemType}* _gptr_{global.Id} = " +
                $"MemoryMarshal.Cast<byte, {elemType}>({storageName}))");
            context.WriteLine(
                $"    {name} = new CPURuntimeView<{elemType}>(" +
                $"_gptr_{global.Id}, {arrayLen});");

            // Every lane starts with its own copy of the contents of a table
            if (global.IsTable)
            {
                context.WriteLine(
                    "for (int _lane = 0; _lane < SIMDWidth; ++_lane)");
                context.WriteLine(
                    $"    {GetTableName(global)}.AsSpan().CopyTo(" +
                    $"new Span<{elemType}>(({elemType}*){name}.Ptr + " +
                    $"_lane * {arrayLen}, {arrayLen}));");
            }
        }
        if (hasGlobals)
            context.WriteLine();
    }

    /// <summary>
    /// Returns the name of the static array that holds the contents of a table.
    /// </summary>
    internal static string GetTableName(Global global) => $"_table_{global.Id}";

    /// <summary>
    /// The size in bytes above which the per-lane copy of a table of a lane does
    /// not live on the stack, which the copies of all lanes would overflow: a
    /// table of up to 16 KiB is copied to the stack for every lane.
    /// </summary>
    internal const int MaxStackTableBytesPerLane = 16 * 1024;

    /// <summary>
    /// Returns true if the per-lane copies of the given table live in a buffer
    /// on the heap, since a copy of the table for every lane is too large for the
    /// stack.
    /// </summary>
    internal static bool UsesHeapCopies(Global global) =>
        global.IsTable &&
        global.AddressSpace == MemoryAddressSpace.Local &&
        (long)(global.ArrayLength?.Int32Value ?? 1) * global.AllocType.Size >
        MaxStackTableBytesPerLane;

    /// <summary>
    /// Returns the name of the thread static buffer that holds the per-lane
    /// copies of a large table.
    /// </summary>
    internal static string GetTableCopiesName(Global global) =>
        $"_tablecopies_{global.Id}";

    /// <summary>
    /// Returns the element type of the view over the backing storage of a
    /// global.
    /// </summary>
    private string GetGlobalElementType(Global global) =>
        GetGlobalElementType(context, global);

    /// <summary>
    /// Returns the element type of the view over the backing storage of a
    /// global.
    /// </summary>
    internal static string GetGlobalElementType(
        GenerationContext context,
        Global global) =>
        global.AllocType switch
        {
            PrimitiveType pt => ((CPULanguageConfiguration)context.LanguageConfig)
                .GetPrimitiveTypeName(pt.BasicValueType),
            StructureType st => $"struct_{st.Id}",
            PointerType => ((CPULanguageConfiguration)context.LanguageConfig)
                .PointerStorageTypeName,
            _ => "byte",
        };

    /// <summary>
    /// Emits the <c>BufferPool</c> sealed class inside the kernel static class.
    /// Contains readonly array fields for each pool slot plus laneIdx,
    /// a constructor that allocates all arrays, and a <c>Clear(int baseIndex)</c>
    /// method that resets them each iteration.
    /// </summary>
    private void EmitBufferPoolClass()
    {
        var pool = BufferPool!;

        context.WriteLine("public sealed class BufferPool");
        context.OpenScope();

        // Fields
        foreach (var (elemType, slotIndex) in pool.Slots)
        {
            var poolName = BufferPoolMetadata.GetSlotName(elemType, slotIndex);
            context.WriteLine($"public {elemType}[] {poolName};");
        }
        context.WriteLine("public int[] laneIdx;");
        context.WriteLine("public int[] groupLanes;");
        context.WriteLine("public int[] warpLanes;");
        context.WriteLine("public bool[] activeMask;");
        context.WriteLine("private readonly int _simdWidth;");
        context.WriteLine("private bool[][] _masks = [];");
        context.WriteLine("private Array[] _scratch = [];");
        context.WriteLine();

        // Constructor
        context.WriteLine("public BufferPool(int simdWidth)");
        context.OpenScope();
        context.WriteLine("_simdWidth = simdWidth;");
        foreach (var (elemType, slotIndex) in pool.Slots)
        {
            var poolName = BufferPoolMetadata.GetSlotName(elemType, slotIndex);
            context.WriteLine($"{poolName} = new {elemType}[simdWidth];");
        }
        context.WriteLine(
            "laneIdx = CPUVectorIntrinsics.CreateLaneIndices(simdWidth);");
        context.WriteLine(
            "groupLanes = CPUVectorIntrinsics.CreateLaneIndices(simdWidth);");
        context.WriteLine(
            "warpLanes = CPUVectorIntrinsics.CreateLaneIndices(simdWidth);");
        context.WriteLine(
            "activeMask = CPUVectorIntrinsics.CreateAllTrueMask(simdWidth);");
        context.CloseScope();
        context.WriteLine();

        // Clear method — resets buffers, lane indices, and active mask
        context.WriteLine("public void Clear(int baseIndex, int activeLanes)");
        context.OpenScope();
        foreach (var (elemType, slotIndex) in pool.Slots)
        {
            var poolName = BufferPoolMetadata.GetSlotName(elemType, slotIndex);
            context.WriteLine($"Array.Clear({poolName});");
        }
        context.WriteLine(
            "CPUVectorIntrinsics.InitLaneIndices(laneIdx, baseIndex);");
        context.WriteLine(
            "CPUVectorIntrinsics.InitActiveMask(activeMask, activeLanes);");
        context.WriteLine("foreach (var mask in _masks)");
        context.WriteLine("    Array.Clear(mask);");
        context.WriteLine("foreach (var scratch in _scratch)");
        context.WriteLine("    Array.Clear(scratch);");
        context.CloseScope();
        context.WriteLine();

        // Masks and scratch buffers of the scheduled control flow
        context.WriteLine("public bool[] GetMask(int index)");
        context.OpenScope();
        context.WriteLine("if (index >= _masks.Length)");
        context.OpenScope();
        context.WriteLine("int old = _masks.Length;");
        context.WriteLine("Array.Resize(ref _masks, index + 1);");
        context.WriteLine("for (int i = old; i < _masks.Length; i += 1)");
        context.WriteLine("    _masks[i] = new bool[_simdWidth];");
        context.CloseScope();
        context.WriteLine("return _masks[index];");
        context.CloseScope();
        context.WriteLine();
        context.WriteLine("public T[] GetScratch<T>(int index)");
        context.OpenScope();
        context.WriteLine("if (index >= _scratch.Length)");
        context.OpenScope();
        context.WriteLine("int old = _scratch.Length;");
        context.WriteLine("Array.Resize(ref _scratch, index + 1);");
        context.WriteLine("for (int i = old; i < _scratch.Length; i += 1)");
        context.WriteLine("    _scratch[i] = new T[_simdWidth];");
        context.CloseScope();
        context.WriteLine("return (T[])_scratch[index];");
        context.CloseScope();

        context.CloseScope(); // class BufferPool
    }

    /// <summary>
    /// Emits the vectorized method body with proper control flow.
    /// </summary>
    /// <param name="method">The method to emit.</param>
    /// <param name="analysis">The vectorization analysis.</param>
    private void EmitVectorizedMethodBody(
        Method method,
        VectorizationAnalysis analysis)
    {
        // Create expression emitter
        var expressionEmitter = new CPUExpressionEmitter(context, analysis);
        _expressionEmitter = expressionEmitter;

        // Set up broadcast name overrides for pooled mode. The emitter
        // constructs broadcast names as "_bcast_tmp_{value.Id}"; the
        // allocator stores assignments under the same key, so we pass
        // the map through directly. (Previous revisions keyed overrides
        // by the result's pool name, which collided when many compares
        // shared a single pool_bool_* slot — only the last assignment
        // won, leaving later broadcasts pointing at a stale pool slot
        // that overlapped their own operands.)
        if (poolBuffers && BufferPool != null
            && method == context.Module.EntryPoint
            && BufferPool.BroadcastAssignments.Count > 0)
        {
            var overrides = new Dictionary<string, string>(
                BufferPool.BroadcastAssignments.Count);
            foreach (var (origBcastName, bcastPoolName) in
                BufferPool.BroadcastAssignments)
            {
                overrides[origBcastName] = $"pool.{bcastPoolName}";
            }
            expressionEmitter.BroadcastNameOverrides = overrides;
        }

        // Create code placement analysis for value ordering
        var codePlacement = method.CreateCodePlacement();

        // Allocate SSA variables (using vectorized types)
        EmitVariableDeclarations(method, codePlacement, analysis);

        // Emit all blocks in schedule order under their entry masks
        var schedule = _schedule!;
        EmitScheduleDeclarations(schedule, codePlacement, analysis);
        EmitScheduledBody(schedule, codePlacement, analysis, expressionEmitter);
    }

    /// <summary>
    /// Emits variable declarations for vectorized values.
    /// Pre-allocates vector buffers as <c>new T[SIMDWidth]</c> and tracks
    /// broadcast temporaries needed for mixed scalar/vector operations.
    /// In pooled mode for the entry point, vector buffers are passed as
    /// parameters and values are redirected via
    /// <see cref="GenerationContext.SetValueName"/>.
    /// </summary>
    private void EmitVariableDeclarations(
        Method method,
        CodePlacement codePlacement,
        VectorizationAnalysis analysis)
    {
        var config = (CPULanguageConfiguration)context.LanguageConfig;
        bool hasDeclarations = false;
        bool isPooledEntryPoint = poolBuffers && BufferPool != null
            && method == context.Module.EntryPoint;

        foreach (var block in method.Blocks)
        {
            if (!codePlacement.TryGetPlacedBlock(block, out var placedBlock))
                continue;

            foreach (var value in placedBlock)
            {
                // Skip values that don't need variable declarations
                if (value.Type is VoidType or KindType)
                    continue;
                if (value is Parameter)
                    continue;

                // PrimitiveValue constants are inlined by the expression emitter
                if (value is PrimitiveValue)
                    continue;

                // LoadElementAddress values consumed only by Load/Store
                // are fused into those operations — no variable needed
                if (value is LoadElementAddress lea && IsLeaFusable(lea))
                    continue;

                // Per-lane index values map directly to laneIdx — no variable
                if (value is GroupIndexValue or SubGroupIndexValue
                    or SubGroupLaneIndexValue)
                    continue;

                // NewView from a Global resolves to the global's nint[] —
                // no separate variable needed
                if (value is NewView nv && nv.Pointer is Global)
                    continue;

                // Store is void — never needs a variable
                if (value is Store)
                    continue;

                // Single-use scalar PureValues are inlined by their consumers
                if (IsInlinedScalar(value, analysis))
                    continue;

                // GetField from decomposed multi-dim index: already declared
                // as _idx_FieldN in EmitIndexDecomposition — skip pool redirect
                // and variable declaration entirely.
                if (value is GetField gf2 && gf2.Source is Parameter p2
                    && p2.Type is StructureType gf2St
                    && IsDecomposedIndexType(gf2St)
                    && IsEntryPointIndex(p2))
                {
                    // Name was already set by EmitIndexDecomposition
                    continue;
                }

                var varName = context.GetValueName(value);

                // In pooled mode, redirect pooled values to their pool names
                if (isPooledEntryPoint
                    && BufferPool!.ValueAssignments.TryGetValue(
                        value, out var poolName))
                {
                    // Redirect this value to use the pool field
                    context.SetValueName(value, "pool." + poolName);
                    context.MarkNeedsVariable(value);

                    // Handle broadcast temporary redirection. The allocator
                    // keys broadcasts by _bcast_tmp_{value.Id}; the emitter
                    // will route through the override map to the pool slot
                    // so no local declaration is needed here.

                    hasDeclarations = true;
                    continue;
                }

                if (!analysis.IsScalar(value) && value.Type is PrimitiveType pt)
                {
                    // Pre-allocate vector buffer
                    var elemType = config.GetPrimitiveTypeName(pt.BasicValueType);
                    context.WriteLine(
                        $"var {varName} = new {elemType}[SIMDWidth];");
                }
                else if (!analysis.IsScalar(value) && value is CompareValue)
                {
                    // CompareValue produces bool[]
                    context.WriteLine(
                        $"var {varName} = new bool[SIMDWidth];");
                }
                else if (!analysis.IsScalar(value) && value.Type is PointerType)
                {
                    // Pointer vectors are nint[]
                    context.WriteLine(
                        $"var {varName} = new nint[SIMDWidth];");
                }
                else if (analysis.IsPerLaneView(value))
                {
                    // Views that differ per lane hold one view per lane
                    context.WriteLine(
                        $"var {varName} = new {GetVectorElementType(value)}" +
                        "[SIMDWidth];");
                }
                else if (!analysis.IsScalar(value) && value.Type is StructureType st2)
                {
                    // Vectorized struct values
                    context.WriteLine(
                        $"var {varName} = new struct_{st2.Id}[SIMDWidth];");
                }
                else
                {
                    // Fallback: typed declaration with default initializer
                    // (required for C# definite assignment when assigned
                    // inside control flow blocks)
                    var typeName = analysis.GetTypeName(value, config);
                    context.WriteLine($"{typeName} {varName} = default;");
                    // Statement emitters must assign, not redeclare
                    context.DeclarePrefix(varName);
                }

                context.MarkNeedsVariable(value);
                hasDeclarations = true;

                // Emit broadcast temporaries for mixed scalar/vector operands.
                // Name by value.Id — that's the key the VectorBufferAllocator
                // uses for BroadcastAssignments, and the key the expression
                // emitter's GetBroadcastName produces (so in pooled mode the
                // override substitutes and in non-pooled mode the declared
                // variable is referenced). context.GetValueName generates
                // a method-local _nextTempId counter that doesn't match
                // value.Id for helper methods.
                if (value is BinaryArithmeticValue bin && !analysis.IsScalar(bin))
                {
                    bool lScalar = analysis.IsScalar(bin.Left);
                    bool rScalar = analysis.IsScalar(bin.Right);
                    if (lScalar != rScalar)
                    {
                        var bcastType = config.GetPrimitiveTypeName(
                            ((PrimitiveType)bin.Type).BasicValueType);
                        context.WriteLine(
                            $"var _bcast_tmp_{value.Id} = " +
                            $"new {bcastType}[SIMDWidth];");
                    }
                }
                else if (value is CompareValue cmp && !analysis.IsScalar(cmp))
                {
                    bool lScalar = analysis.IsScalar(cmp.Left);
                    bool rScalar = analysis.IsScalar(cmp.Right);
                    if (lScalar != rScalar)
                    {
                        // Broadcast temp uses the operand type, not bool
                        var operandType = cmp.Left.Type switch
                        {
                            PrimitiveType cpt =>
                                config.GetPrimitiveTypeName(cpt.BasicValueType),
                            PointerType => "nint",
                            _ => "int",
                        };
                        context.WriteLine(
                            $"var _bcast_tmp_{value.Id} = " +
                            $"new {operandType}[SIMDWidth];");
                    }
                }
            }
        }

        if (hasDeclarations)
            context.WriteLine();
    }

    /// <summary>
    /// Returns true if a single-use scalar pure value is inlined into the
    /// expression of its consumer. Scalar arithmetic, comparisons and
    /// conversions are always assigned to variables: their C# expressions
    /// need casts for small and unsigned integer types that the shared
    /// expression emitter does not produce. Field insertions need a
    /// variable to assign the field to.
    /// </summary>
    private static bool IsInlinedScalar(
        Value value,
        VectorizationAnalysis analysis) =>
        value is PureValue
        && value is not (BinaryArithmeticValue or UnaryArithmeticValue
            or CompareValue or ConvertValue or SetField)
        && value.Uses.HasExactlyOne
        && analysis.IsScalar(value);

    /// <summary>
    /// Returns true if a LoadElementAddress is only consumed by Load/Store
    /// as their address and can be fused into those operations.
    /// </summary>
    private static bool IsLeaFusable(LoadElementAddress lea)
    {
        foreach (var use in lea.Uses)
        {
            // Storing the address itself needs the address
            if (use.Target is not (Load or Store) ||
                use.Target is Store && use.Index != 0)
            {
                return false;
            }
        }
        return true;
    }

    #region Value Emission

    /// <summary>
    /// Returns the text to reference a branch/loop condition. Scalar pure
    /// conditions with exactly one use have no variable allocated (the
    /// SSAVariableAllocator inlines them), so asking the context for a name
    /// would mint an undeclared temporary; inline the expression instead.
    /// </summary>
    private string EmitConditionExpression(
        Value condition,
        VectorizationAnalysis analysis,
        CPUExpressionEmitter expressionEmitter) =>
        analysis.IsScalar(condition) && !context.NeedsVariable(condition)
            ? expressionEmitter.ResolveOperand(condition)
            : context.GetValueName(condition);

    /// <summary>
    /// Emits a single value (BasicBlockValue or PureValue).
    /// </summary>
    private void EmitValue(
        Value<Method> value,
        VectorizationAnalysis analysis,
        CPUExpressionEmitter expressionEmitter)
    {
        // Single-use scalar PureValues are inlined into their consumer's expression
        if (IsInlinedScalar(value, analysis))
            return;

        // Per-lane index values map to laneIdx — no emission needed
        if (value is GroupIndexValue or SubGroupIndexValue
            or SubGroupLaneIndexValue)
            return;

        // Map the statements of the value to its source line
        bool mapped = MapLines(value.Location);

        switch (value)
        {
            case Load load:
                expressionEmitter.EmitLoad(load);
                break;

            case MethodCall call when call.Target.HasImplementation:
                EmitHelperCall(call, analysis, expressionEmitter);
                break;

            case Store store:
                expressionEmitter.EmitStore(store);
                break;

            case BinaryArithmeticValue binary:
                expressionEmitter.EmitBinaryOp(binary);
                break;

            case UnaryArithmeticValue unary:
                expressionEmitter.EmitUnaryOp(unary);
                break;

            case TernaryArithmeticValue ternary when !analysis.IsScalar(ternary):
                expressionEmitter.EmitTernaryOp(ternary);
                break;

            case CompareValue compare:
                expressionEmitter.EmitCompare(compare);
                break;

            case GenericAtomic atomic:
                expressionEmitter.EmitAtomic(atomic);
                break;

            case AtomicCAS cas:
                expressionEmitter.EmitAtomicCAS(cas);
                break;

            case WriteToOutput:
                // The CPU backend does not write device output yet
                break;

            case ConvertValue convert:
                expressionEmitter.EmitConvert(convert);
                break;

            case FloatAsIntCast fai:
                expressionEmitter.EmitFloatAsIntCast(fai);
                break;

            case IntAsFloatCast iaf:
                expressionEmitter.EmitIntAsFloatCast(iaf);
                break;

            case WarpReduce reduce:
                expressionEmitter.EmitWarpReduce(reduce);
                break;

            case WarpScan scan:
                expressionEmitter.EmitWarpScan(scan);
                break;

            case Shuffle shuffle:
                expressionEmitter.EmitShuffle(shuffle);
                break;

            case Broadcast broadcast:
                expressionEmitter.EmitBroadcast(broadcast);
                break;

            case PredicateBarrier barrier:
                expressionEmitter.EmitPredicateBarrier(barrier);
                break;

            case Predicate predicate
                when !analysis.IsScalar(predicate.Condition) ||
                    !analysis.IsScalar(predicate):
                expressionEmitter.EmitPredicate(predicate);
                break;

            case LoadElementAddress lea when IsLeaFusable(lea):
                // Fused into Load/Store — skip emission
                break;

            case LoadElementAddress lea
                when lea.IsViewAccess && !analysis.IsScalar(lea):
                // Non-fusable vectorized LEA on a view: compute per-lane
                // addresses into the nint[] buffer for use by atomics.
                expressionEmitter.EmitViewLEA(lea);
                break;

            case LoadElementAddress lea when !analysis.IsScalar(lea):
                // Non-fusable vectorized LEA on a pointer: offset the
                // per-lane addresses
                expressionEmitter.EmitPointerAddresses(
                    lea, context.GetValueName(lea));
                break;

            case BaseAddressSpaceCast cast
                when cast.Type is PointerType && !analysis.IsScalar(cast):
                // Per-lane pointer casts keep the addresses of their source.
                // They are copied, as the buffers of both values may be
                // reused independently.
                expressionEmitter.EmitPointerCopy(
                    context.GetValueName(cast), cast.Source);
                break;

            case Alloca alloca when !analysis.IsScalar(alloca):
                // Vectorized alloca: use stackalloc for per-lane local
                // memory and initialize the nint[] pointer array.
                {
                    var allocVar = context.GetValueName(alloca);
                    var elemSize = alloca.AllocType.Size;
                    var storageVar = $"_alloca_{alloca.Id}";
                    context.WriteLine(
                        $"Span<byte> {storageVar} = stackalloc byte" +
                        $"[SIMDWidth * {elemSize}];");
                    context.WriteLine(
                        $"CPUVectorIntrinsics.InitAllocaPointers(" +
                        $"{allocVar}, {storageVar}, {elemSize});");
                }
                break;

            case LoadFieldAddress lfa when !analysis.IsScalar(lfa):
                // Vectorized LFA: offset each lane's pointer in the
                // nint[] by the field's byte offset within the struct.
                {
                    var lfaVar = context.GetValueName(lfa);
                    var srcVar = expressionEmitter.ResolvePointers(
                        lfa.Source, lfa);
                    var fieldOffset = lfa.FieldSpan.Index;
                    if (fieldOffset == 0)
                    {
                        // Field 0: just copy the pointer array
                        context.WriteLine(
                            $"CPUVectorIntrinsics.CopyPointers(" +
                            $"{lfaVar}, {srcVar});");
                    }
                    else
                    {
                        // The byte offset of the field includes the padding
                        // that aligns the fields in front of it
                        int byteOffset = lfa.StructureType.GetOffset(
                            new FieldAccess(fieldOffset));
                        context.WriteLine(
                            $"CPUVectorIntrinsics.OffsetPointers(" +
                            $"{lfaVar}, {srcVar}, {byteOffset});");
                    }
                }
                break;

            case GetViewLength viewLen when !analysis.IsScalar(viewLen):
                // The length of a view that differs per lane: read the length
                // of every lane's view
                {
                    var vlResult = context.GetValueName(viewLen);
                    var views = expressionEmitter.ResolveViews(viewLen.Source);
                    var lenField = context.LanguageConfig.ViewLengthFieldName;
                    var cfg = (CPULanguageConfiguration)
                        context.LanguageConfig;
                    var lenType = cfg.GetPrimitiveTypeName(
                        viewLen.BasicValueType);
                    context.WriteLine(
                        "for (int _si = 0; _si < SIMDWidth; _si++)");
                    context.WriteLine(
                        $"    {vlResult}[_si] = ({lenType})" +
                        $"{views}[_si].{lenField};");
                }
                break;

            case SubView subView when analysis.IsPerLaneView(subView):
                EmitPerLaneSubView(subView, analysis, expressionEmitter);
                break;

            case NewView newView when analysis.IsPerLaneView(newView):
                EmitPerLaneNewView(newView, analysis, expressionEmitter);
                break;

            case BaseAddressSpaceCast cast when analysis.IsPerLaneView(cast):
                EmitPerLaneViewCast(cast, expressionEmitter);
                break;

            case PointerAsIntCast ptrCast:
                // Pointer-to-int: resolve the source pointer and cast.
                {
                    var castResult = context.GetValueName(ptrCast);
                    var typeEmitter2 = new TypeEmitter(context);
                    var exprEmitter2 = new ExpressionEmitter(
                        context, typeEmitter2);
                    var sourceExpr = exprEmitter2.EmitExpression(
                        ptrCast.Source);
                    var config2 = (CPULanguageConfiguration)
                        context.LanguageConfig;
                    var castType = config2.GetPrimitiveTypeName(
                        ptrCast.BasicValueType);
                    // Addresses such as view + 3 bind more loosely than casts
                    if (analysis.IsScalar(ptrCast))
                    {
                        context.WriteLine(
                            $"{castResult} = ({castType})(nint)" +
                            $"({sourceExpr});");
                    }
                    else if (analysis.IsScalar(ptrCast.Source))
                    {
                        // Vectorized: broadcast the scalar pointer to
                        // all lanes (the view pointer is shared).
                        context.WriteLine(
                            $"CPUVectorIntrinsics.Broadcast<{castType}>(" +
                            $"{castResult}, ({castType})(nint)" +
                            $"({sourceExpr}));");
                    }
                    else
                    {
                        // Every lane converts its own address
                        var addresses = expressionEmitter.ResolvePointers(
                            ptrCast.Source,
                            ptrCast);
                        context.WriteLine(
                            $"CPUMathIntrinsics.Convert<nint, {castType}>(" +
                            $"{castResult}, {addresses});");
                    }
                }
                break;

            case IntAsPointerCast intCast when !analysis.IsScalar(intCast):
                // Every lane converts its own integer to an address
                {
                    var config = (CPULanguageConfiguration)context.LanguageConfig;
                    var sourceType = config.GetPrimitiveTypeName(
                        intCast.Source.BasicValueType);
                    context.WriteLine(
                        $"CPUMathIntrinsics.Convert<{sourceType}, nint>(" +
                        $"{context.GetValueName(intCast)}, " +
                        $"{GetLaneOperand(intCast.Source, analysis)});");
                }
                break;

            case PureValue pureValue:
                EmitPureValue(pureValue, analysis);
                break;

            case BasicBlockValue bbValue:
                EmitBasicBlockValue(bbValue, analysis);
                break;
        }

        // Hide the generated code between the statements of two values
        if (mapped)
        {
            context.LineDirective = null;
            context.WriteLine("#line hidden");
        }
    }

    /// <summary>
    /// Emits a pure value as a variable assignment if needed.
    /// </summary>
    private void EmitPureValue(PureValue value, VectorizationAnalysis analysis)
    {
        if (!context.NeedsVariable(value))
            return;

        var varName = context.GetValueName(value);

        // GetField values from decomposed multi-dim index parameters:
        // the decomposed array is already computed, just assign it to
        // the pool variable (or whatever varName was set to).
        if (value is GetField gf && gf.Source is Parameter p
            && p.Type is StructureType gfSt
            && IsDecomposedIndexType(gfSt)
            && IsEntryPointIndex(p))
        {
            // The field's decomposed name was registered via SetValueName
            // in EmitIndexDecomposition. Read it back from the original
            // field name pattern.
            var fieldName = $"_idx_{StructureType.GetFieldName(gf.FieldSpan.Index)}";
            context.WriteLine($"{varName} = {fieldName};");
            return;
        }

        // Vectorized struct construction: when a StructureValue has any
        // vectorized (non-scalar) field, emit per-lane construction.
        if (value is StructureValue sv
            && HasVectorizedField(sv, analysis))
        {
            var structType = (StructureType)sv.Type;
            var typeName = new TypeEmitter(context).GetTypeName(structType);
            var fieldValues = new string[sv.Count];
            for (int i = 0; i < sv.Count; i++)
                fieldValues[i] = GetLaneOperand(sv.Values[i], analysis);

            context.WriteLine(
                "for (int _si = 0; _si < SIMDWidth; _si++)");
            context.OpenScope();
            var sb = new System.Text.StringBuilder();
            sb.Append($"{varName}[_si] = new {typeName} {{ ");
            for (int i = 0; i < sv.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var fieldName = StructureType.GetFieldName(i);
                var fieldVal = fieldValues[i];
                if (analysis.IsScalar(sv.Values[i]))
                    sb.Append($"{fieldName} = {fieldVal}");
                else
                {
                    sb.Append(
                        $"{fieldName} = " +
                        ToFieldElement(sv.Values[i], $"{fieldVal}[_si]"));
                }
            }
            sb.Append(" };");
            context.WriteLine(sb.ToString());
            context.CloseScope();
            return;
        }

        // Field extraction from a vectorized struct: read the field of every
        // lane's struct (a multi-field span forms a sub-struct)
        if (value is GetField getField && !analysis.IsScalar(getField.Source))
        {
            var source = context.GetValueName(getField.Source);
            var span = getField.FieldSpan;
            context.WriteLine("for (int _si = 0; _si < SIMDWidth; _si++)");
            context.OpenScope();
            if (span.Span == 1)
            {
                // Pointer fields become the addresses of per-lane pointers
                var fieldName = StructureType.GetFieldName(span.Index);
                var field = $"{source}[_si].{fieldName}";
                if (getField.Type is PointerType)
                    field = $"(nint){field}";
                context.WriteLine($"{varName}[_si] = {field};");
            }
            else
            {
                var typeName = new TypeEmitter(context).GetTypeName(getField.Type);
                var fields = new System.Text.StringBuilder();
                for (int i = 0; i < span.Span; i++)
                {
                    if (i > 0)
                        fields.Append(", ");
                    fields.Append(
                        $"{StructureType.GetFieldName(i)} = {source}[_si]." +
                        StructureType.GetFieldName(span.Index + i));
                }
                context.WriteLine(
                    $"{varName}[_si] = new {typeName} {{ {fields} }};");
            }
            context.CloseScope();
            return;
        }

        // Views that differ per lane are only formed by the operations above
        if (analysis.IsPerLaneView(value))
            throw UnsupportedPerLaneView(value);

        // Field insertion: copy the source struct and overwrite the field
        if (value is SetField setField)
        {
            EmitSetField(setField, varName, analysis);
            return;
        }

        // Use the shared expression infrastructure for scalar pure values
        var typeEmitter = new TypeEmitter(context);
        var exprEmitter = new ExpressionEmitter(context, typeEmitter);
        var expr = exprEmitter.EmitDefinition(value);
        context.WriteLine($"{varName} = {expr};");
    }

    /// <summary>
    /// Returns the vectorization analysis of a method, or null if the
    /// analysis of the method is being computed (a recursive call).
    /// </summary>
    private VectorizationAnalysis? GetAnalysis(Method method)
    {
        if (_analyses.TryGetValue(method, out var analysis))
            return analysis;
        if (!_pendingAnalyses.Add(method))
            return null;

        // The entry point's first parameter (the thread index) is vectorized,
        // mapping to per-lane laneIdx. For grouped kernels without an index
        // parameter, param0 is a real parameter and must NOT be vectorized.
        bool hasIndexParam = HasEntryPointIndex(method)
            && (method.Parameters[0].Type is PrimitiveType
                    { BasicValueType: BasicValueType.Int32 or BasicValueType.Int64 }
                || (method.Parameters[0].Type is StructureType st
                    && IsDecomposedIndexType(st)));
        analysis = new VectorizationAnalysis(
            method, vectorizeFirstParam: hasIndexParam, GetAnalysis);
        _pendingAnalyses.Remove(method);
        _analyses[method] = analysis;
        return analysis;
    }

    /// <summary>
    /// Returns the text of an operand of a per-lane operation: the expression
    /// of a uniform operand, or the per-lane buffer of an operand that differs
    /// per lane. Views of local arrays become the views of the private arrays
    /// of all lanes.
    /// </summary>
    private string GetLaneOperand(Value operand, VectorizationAnalysis analysis)
    {
        if (analysis.IsScalar(operand))
        {
            return new ExpressionEmitter(context, new TypeEmitter(context))
                .EmitExpression(operand);
        }
        return operand.Type is ViewType
            ? _expressionEmitter!.ResolveViews(operand)
            : context.GetValueName(operand);
    }

    /// <summary>
    /// Returns true if values of the given C# types are structures or views
    /// that only differ in the address spaces of their views and pointers,
    /// which have the same representation on the CPU.
    /// </summary>
    private static bool IsLayoutConversion(string? from, string? to) =>
        from is not null && to is not null && from != to &&
        (from.StartsWith("struct_", System.StringComparison.Ordinal) &&
            to.StartsWith("struct_", System.StringComparison.Ordinal) ||
        from.StartsWith("CPURuntimeView<", System.StringComparison.Ordinal) &&
            to.StartsWith("CPURuntimeView<", System.StringComparison.Ordinal));

    /// <summary>
    /// Converts a uniform structure or view to another type of the same
    /// layout. Helper methods may take or return values whose types only
    /// differ in address spaces from the values at their call sites.
    /// </summary>
    private static string ConvertLayout(string expr, string? from, string? to) =>
        IsLayoutConversion(from, to)
            ? $"Unsafe.BitCast<{from}, {to}>({expr})"
            : expr;

    /// <summary>
    /// Converts a per-lane buffer of structures or views to a buffer of
    /// another type of the same layout (see <see cref="ConvertLayout"/>).
    /// </summary>
    private string ConvertLaneLayout(string buffer, string? from, string? to)
    {
        if (!IsLayoutConversion(from, to))
            return buffer;
        var converted = $"_layout_{_layoutCounter++}";
        context.WriteLine($"var {converted} = new {to}[SIMDWidth];");
        context.WriteLine("for (int _si = 0; _si < SIMDWidth; _si++)");
        context.WriteLine(
            $"    {converted}[_si] = Unsafe.BitCast<{from}, {to}>({buffer}[_si]);");
        return converted;
    }

    /// <summary>
    /// Returns the exception reporting a view that differs per lane, which
    /// the CPU backend cannot represent for the given value.
    /// </summary>
    private System.NotSupportedException UnsupportedPerLaneView(Value value) =>
        new($"The kernel '{context.Module.EntryPoint.Name}' uses a view that " +
            $"differs per lane in a '{value.GetType().Name}' operation, " +
            "which the CPU backend does not support.");

    /// <summary>
    /// Emits a sub-view of a view that differs per lane, or with an offset or
    /// length that differs per lane.
    /// </summary>
    private void EmitPerLaneSubView(
        SubView subView,
        VectorizationAnalysis analysis,
        CPUExpressionEmitter expressionEmitter)
    {
        var result = context.GetValueName(subView);
        var source = expressionEmitter.ResolveViews(subView.Source);
        var offset = GetLaneOperand(subView.Offset, analysis);
        var length = GetLaneOperand(subView.Length, analysis);
        string Lane(Value operand, string text) =>
            analysis.IsScalar(operand) ? $"({text})" : $"{text}[_si]";
        context.WriteLine("for (int _si = 0; _si < SIMDWidth; _si++)");
        context.WriteLine(
            $"    {result}[_si] = {source}[_si].SubView(" +
            $"{Lane(subView.Offset, offset)}, {Lane(subView.Length, length)});");
    }

    /// <summary>
    /// Emits a view of per-lane pointers or lengths.
    /// </summary>
    private void EmitPerLaneNewView(
        NewView newView,
        VectorizationAnalysis analysis,
        CPUExpressionEmitter expressionEmitter)
    {
        if (newView.Pointer.Type is not PointerType)
            throw UnsupportedPerLaneView(newView);
        var result = context.GetValueName(newView);
        var pointers = expressionEmitter.ResolvePointers(newView.Pointer, newView);
        var length = GetLaneOperand(newView.Length, analysis);
        if (!analysis.IsScalar(newView.Length))
            length += "[_si]";
        var elemType = VectorizationAnalysis.GetElementTypeName(
            newView.ViewElementType,
            (CPULanguageConfiguration)context.LanguageConfig);
        context.WriteLine("for (int _si = 0; _si < SIMDWidth; _si++)");
        context.WriteLine(
            $"    {result}[_si] = new CPURuntimeView<{elemType}>(" +
            $"({elemType}*){pointers}[_si], {length});");
    }

    /// <summary>
    /// Emits an address space or element type cast of a view that differs per
    /// lane. The views are copied, as the buffers of both values may be
    /// reused independently. An element type cast rescales the length of each
    /// view by <c>sizeof(source) / sizeof(target)</c>.
    /// </summary>
    private void EmitPerLaneViewCast(
        BaseAddressSpaceCast cast,
        CPUExpressionEmitter expressionEmitter)
    {
        var result = context.GetValueName(cast);
        var source = expressionEmitter.ResolveViews(cast.Source);
        var sourceType = GetVectorElementType(cast.Source);
        var targetType = GetVectorElementType(cast);
        context.WriteLine("for (int _si = 0; _si < SIMDWidth; _si++)");
        if (sourceType == targetType)
        {
            context.WriteLine($"    {result}[_si] = {source}[_si];");
        }
        else if (cast is ViewCast viewCast)
        {
            var targetElement = VectorizationAnalysis.GetScalarTypeName(
                viewCast.TargetElementType,
                (CPULanguageConfiguration)context.LanguageConfig);
            context.WriteLine(
                $"    {result}[_si] = {source}[_si].Cast<{targetElement}>();");
        }
        else
        {
            context.WriteLine(
                $"    {result}[_si] = Unsafe.BitCast<{sourceType}, {targetType}>(" +
                $"{source}[_si]);");
        }
    }

    /// <summary>
    /// Emits a call of a vectorized helper method. Uniform arguments of
    /// per-lane parameters are broadcast, and the helper runs for the active
    /// lanes of the caller.
    /// </summary>
    private void EmitHelperCall(
        MethodCall call,
        VectorizationAnalysis analysis,
        CPUExpressionEmitter expressionEmitter)
    {
        var target = call.Target;
        var targetAnalysis = GetAnalysis(target)
            ?? throw new System.NotSupportedException(
                $"Recursive calls of '{target.Name}' are not supported by the " +
                "CPU backend.");
        var exprEmitter = new ExpressionEmitter(context, new TypeEmitter(context));
        var arguments = new List<string>();
        for (int i = 0; i < call.Arguments.Length; i++)
        {
            var arg = call.Arguments[i];
            var param = target.Parameters[i];
            bool perLaneParam = !targetAnalysis.IsScalar(param);
            var paramType = GetVectorElementType(param);
            if (!analysis.IsScalar(arg))
            {
                var buffer = arg.Type is ViewType
                    ? expressionEmitter.ResolveViews(arg)
                    : expressionEmitter.ResolveOperand(arg);
                arguments.Add(ConvertLaneLayout(
                    buffer, GetVectorElementType(arg), paramType));
                continue;
            }
            var expr = ConvertLayout(
                exprEmitter.EmitExpression(arg),
                GetVectorElementType(arg),
                paramType);
            if (perLaneParam)
            {
                var elemType = paramType ?? "int";
                expr = $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                    $"{CPUExpressionEmitter.ToLaneElement(expr, elemType)}, SIMDWidth)";
            }
            arguments.Add(expr);
        }
        arguments.Add(CPUExpressionEmitter.ActiveMaskName);
        arguments.Add("laneIdx");
        arguments.Add(CPUIntrinsicEmitter.GroupLanesName);
        arguments.Add(CPUIntrinsicEmitter.WarpLanesName);
        foreach (var global in context.GetHelperScopeGlobals(target))
            arguments.Add(context.GetValueName(global));

        var callText =
            $"{context.GetValueName(target)}({string.Join(", ", arguments)})";
        if (call.Type is VoidType || !context.NeedsVariable(call))
        {
            context.WriteLine($"{callText};");
            return;
        }
        // Copy the per-lane results instead of rebinding the buffer
        var result = context.GetValueName(call);
        context.WriteLine($"{callText}.CopyTo({result}, 0);");
    }

    /// <summary>
    /// Converts the element of a per-lane buffer into a field value of a
    /// structure. Per-lane pointers are stored as addresses, whereas the
    /// pointer fields of structures are typed pointers.
    /// </summary>
    private string ToFieldElement(Value value, string element) =>
        value.Type is PointerType pointer
            ? $"({new TypeEmitter(context).GetTypeName(pointer)}){element}"
            : element;

    /// <summary>
    /// Emits a field insertion into a (possibly vectorized) struct value.
    /// </summary>
    private void EmitSetField(
        SetField setField,
        string varName,
        VectorizationAnalysis analysis)
    {
        bool vectorized = !analysis.IsScalar(setField);
        var lane = vectorized ? "[_si]" : "";
        string Operand(Value operand)
        {
            var text = GetLaneOperand(operand, analysis);
            return analysis.IsScalar(operand)
                ? text
                : ToFieldElement(operand, text + lane);
        }
        var source = Operand(setField.Source);
        var fieldValue = Operand(setField.Value);

        if (vectorized)
        {
            context.WriteLine("for (int _si = 0; _si < SIMDWidth; _si++)");
            context.OpenScope();
        }
        var target = $"{varName}{lane}";
        context.WriteLine($"{target} = {source};");
        var span = setField.FieldSpan;
        if (span.Span == 1)
        {
            context.WriteLine(
                $"{target}.{StructureType.GetFieldName(span.Index)} = " +
                $"{fieldValue};");
        }
        else
        {
            for (int i = 0; i < span.Span; i++)
            {
                context.WriteLine(
                    $"{target}.{StructureType.GetFieldName(span.Index + i)} = " +
                    $"({fieldValue}).{StructureType.GetFieldName(i)};");
            }
        }
        if (vectorized)
            context.CloseScope();
    }

    /// <summary>
    /// Emits a basic block value (instruction) as a statement.
    /// </summary>
    private void EmitBasicBlockValue(
        BasicBlockValue value,
        VectorizationAnalysis analysis)
    {
        if (value.Type is not VoidType && context.NeedsVariable(value))
        {
            var varName = context.GetValueName(value);
            var typeEmitter = new TypeEmitter(context);
            var exprEmitter = new ExpressionEmitter(context, typeEmitter);
            var expr = exprEmitter.EmitDefinition(value);
            context.WriteLine($"{varName} = {expr};");
        }
        else
        {
            var typeEmitter = new TypeEmitter(context);
            var exprEmitter = new ExpressionEmitter(context, typeEmitter);
            var stmt = exprEmitter.EmitStatement(value);
            if (!string.IsNullOrEmpty(stmt))
                context.WriteLine(stmt);
        }
    }

    #endregion

    /// <summary>
    /// The characters that end the file name of a #line directive: the quote
    /// and the line breaks of C#.
    /// </summary>
    private static readonly SearchValues<char> UnmappablePathChars =
        SearchValues.Create("\"\r\n\u0085\u2028\u2029");

    /// <summary>
    /// Maps every line written next to the given source location with a #line
    /// directive in front of it for debugging support.
    /// </summary>
    /// <returns>True, if the lines are mapped.</returns>
    /// <remarks>
    /// A #line directive takes its file name as it is, without escapes, up to
    /// the next quote or line break: the lines of a file whose path contains one,
    /// which no directive can name, are not mapped.
    /// </remarks>
    private bool MapLines(Location location)
    {
        if (!emitDebugSymbols ||
            location is not FileLocation fileLocation ||
            fileLocation.FileName.AsSpan().ContainsAny(UnmappablePathChars))
        {
            return false;
        }

        context.LineDirective =
            $"#line {fileLocation.StartLine} \"{fileLocation.FileName}\"";
        return true;
    }
}

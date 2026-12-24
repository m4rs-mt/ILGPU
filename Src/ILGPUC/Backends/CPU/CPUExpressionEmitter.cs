// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CPUExpressionEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Util;

namespace ILGPUC.Backends.CPU;

/// <summary>
/// Expression emitter for array-based vectorized C# code generation.
/// </summary>
/// <remarks>
/// All values are vectorized (T[] arrays). Binary arithmetic calls
/// CPUMathIntrinsics methods, comparisons call CPUMathIntrinsics comparison
/// methods, and masked loads/stores use CPUVectorIntrinsics.
/// </remarks>
sealed class CPUExpressionEmitter(
    GenerationContext context,
    VectorizationAnalysis analysis)
{
    private readonly ExpressionEmitter _sharedEmitter =
        new(context, new TypeEmitter(context));

    /// <summary>
    /// Optional overrides for broadcast temp variable names.
    /// Maps the default name (e.g., <c>"_bcast_pool_long_1"</c>) to the
    /// actual pool parameter name (e.g., <c>"pool_long_2"</c>).
    /// </summary>
    public System.Collections.Generic.Dictionary<string, string>?
        BroadcastNameOverrides
    { get; set; }

    /// <summary>
    /// Returns the broadcast temp name for the given value, applying
    /// overrides if available. Keying by the IR value's ID (not the
    /// result's pool slot name) ensures each call site gets a unique
    /// name even when many values share the same pool slot (which
    /// happens for short-lived compares/predicates).
    /// </summary>
    private string GetBroadcastName(Value value)
    {
        var name = $"_bcast_tmp_{value.Id}";
        if (BroadcastNameOverrides != null &&
            BroadcastNameOverrides.TryGetValue(name, out var overrideName))
            return overrideName;
        return name;
    }

    /// <summary>
    /// Resolves an operand: scalar values and non-scalar values without a
    /// pre-allocated variable (e.g. GroupIndexValue → laneIdx) are inlined
    /// via the shared expression emitter; others use the variable name.
    /// </summary>
    private string ResolveOperand(Value operand) =>
        analysis.IsScalar(operand) || !context.NeedsVariable(operand)
            ? _sharedEmitter.EmitExpression(operand)
            : context.GetValueName(operand);
    /// <summary>
    /// The name of the active mask variable managed by the method emitter.
    /// </summary>
    public const string ActiveMaskName = "activeMask";

    /// <summary>
    /// Returns the C# type name for an IR type, handling both primitives
    /// and structs. Used for generic type parameters in PointerLoad/Store.
    /// </summary>
    private string GetTypeNameForCodegen(TypeValue type)
    {
        if (type is PrimitiveType pt)
            return ((CPULanguageConfiguration)context.LanguageConfig)
                .GetPrimitiveTypeName(pt.BasicValueType);
        if (type is StructureType st)
            return $"struct_{st.Id}";
        return "int";
    }

    /// <summary>
    /// Returns true for operators whose behavior differs between signed and
    /// unsigned interpretations of the operand bits.
    /// </summary>
    private static bool IsSignSensitiveOperator(BinaryArithmeticKind kind) => kind switch
    {
        BinaryArithmeticKind.Shr => true,  // Arithmetic vs logical shift
        BinaryArithmeticKind.Div => true,  // Signed vs unsigned division
        BinaryArithmeticKind.Rem => true,  // Signed vs unsigned remainder
        BinaryArithmeticKind.Max => true,  // Signed vs unsigned ordering
        BinaryArithmeticKind.Min => true,
        _ => false
    };

    /// <summary>
    /// Returns true for comparison operators whose result depends on
    /// interpreting the operand bits as unsigned.
    /// </summary>
    private static bool IsOrderingCompare(CompareKind kind) => kind switch
    {
        CompareKind.LessThan or CompareKind.LessEqual or
        CompareKind.GreaterThan or CompareKind.GreaterEqual => true,
        _ => false
    };

    /// <summary>
    /// Returns the C# type name for an unsigned arithmetic type
    /// (e.g., UInt64 → "ulong", UInt32 → "uint").
    /// </summary>
    private string GetUnsignedTypeName(ArithmeticBasicValueType type) =>
        ((CPULanguageConfiguration)context.LanguageConfig)
            .GetPrimitiveTypeName(type);

    /// <summary>
    /// Returns the C# type name for the wider of two operand types, used when
    /// both operands must share one unsigned interpretation.
    /// </summary>
    /// <remarks>
    /// <c>CompareValue.CompareType</c> and
    /// <c>BinaryArithmeticValue.ArithmeticBasicValueType</c> each describe
    /// only the left operand, so casting both operands to that single type
    /// silently discards the high bits of a wider right operand. Taking the
    /// wider of the two preserves the operator's semantics. Operands of equal
    /// width take the left operand's type, reproducing the previous behavior.
    /// <para>
    /// Shifts are the exception: their right operand is a shift <c>count</c>,
    /// whose width carries no information about how the dividend's bits should
    /// be interpreted. Widening on the count would reinterpret a narrow
    /// dividend in a wide unsigned type and fill the vacated high bits with the
    /// dividend's sign-extended junk. Pass <c>shiftCount: true</c> to derive the
    /// type from the dividend alone.
    /// </para>
    /// </remarks>
    private string GetWiderUnsignedTypeName(TypeValue left, TypeValue right,
                                            ArithmeticBasicValueType preferred,
                                            bool shiftCount = false)
    {
        var leftType = left as PrimitiveType;
        var rightType = right as PrimitiveType;
        if (leftType == null || rightType == null)
            return GetUnsignedTypeName(preferred);

        // A shift count's width is irrelevant; only the dividend's width
        // decides how the bits are to be read.
        bool rightWider = !shiftCount && rightType.Size > leftType.Size;
        var operandType = rightWider ? rightType.BasicValueType : leftType.BasicValueType;
        return GetUnsignedTypeName(operandType.GetArithmeticBasicValueType(true));
    }

    /// <summary>
    /// Renders an operand cast to the unsigned type, e.g. <c>(ulong)x</c>.
    /// The cast is emitted inside an unchecked context so that constant
    /// operands whose value is not representable in the unsigned type
    /// (e.g., a negative long constant cast to ulong) wrap instead of
    /// raising CS0221. For non-constant operands the context is a no-op,
    /// since runtime conversions always truncate.
    /// </summary>
    private static string UnsignedCastText(string typeName, string operand) =>
        $"unchecked(({typeName})({operand}))";

    /// <summary>
    /// Emits a load operation. When the source is a LoadElementAddress on a
    /// view, fuses the LEA into an indexed view access; otherwise falls back
    /// to a masked pointer load.
    /// </summary>
    public void EmitLoad(Load load)
    {
        var result = context.GetValueName(load);

        if (load.Source is LoadElementAddress lea && lea.IsViewAccess)
        {
            var view = ResolveOperand(lea.Source);
            var index = ResolveOperand(lea.Offset);

            if (analysis.IsScalar(lea.Offset))
            {
                // Use 'var' only for inline declarations; pre-declared
                // variables (e.g., pool redirects) must not re-declare.
                if (context.NeedsVariable(load))
                    context.WriteLine($"{result} = {view}[{index}];");
                else
                    context.WriteLine($"var {result} = {view}[{index}];");
            }
            else
            {
                context.WriteLine(
                    $"{view}.GatherLoad(" +
                    $"{result}, {index}, {ActiveMaskName});");
            }
            return;
        }

        // For pointer LEAs with per-lane base pointers and scalar offsets,
        // compute per-lane offset pointers (same as in EmitStore).
        string source;
        if (load.Source is LoadElementAddress ptrLeaLoad
            && !ptrLeaLoad.IsViewAccess
            && ptrLeaLoad.Source.Type is PointerType
            && !analysis.IsScalar(ptrLeaLoad.Source)
            && analysis.IsScalar(ptrLeaLoad.Offset))
        {
            var ptrSrc = ResolveOperand(ptrLeaLoad.Source);
            var offset = _sharedEmitter.EmitExpression(ptrLeaLoad.Offset);
            var elemSize = ptrLeaLoad.Source.GetTypeAs<PointerType>()
                .ElementType.Size;
            var tmpPtrs = $"_ptroff_{ptrLeaLoad.Id}";
            context.WriteLine($"var {tmpPtrs} = new nint[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.PointerOffset(" +
                $"{tmpPtrs}, {ptrSrc}, {offset} * {elemSize});");
            source = tmpPtrs;
        }
        else
        {
            source = ResolveOperand(load.Source);
        }

        // Pointer-type sources (nint[]) use PointerLoad intrinsics
        // instead of MaskedLoad (which is a CPURuntimeView method).
        if (load.Source.Type is PointerType ptrLoad)
        {
            var elemType = GetTypeNameForCodegen(ptrLoad.ElementType);
            context.WriteLine(
                $"CPUVectorIntrinsics.PointerLoad<{elemType}>(" +
                $"{result}, {source}, {ActiveMaskName});");
        }
        else
        {
            context.WriteLine(
                $"{source}.MaskedLoad(" +
                $"{result}, {ActiveMaskName});");
        }
    }

    /// <summary>
    /// Emits a store operation. When the target is a LoadElementAddress on a
    /// view, fuses the LEA into an indexed view access; otherwise falls back
    /// to a masked pointer store.
    /// </summary>
    public void EmitStore(Store store)
    {
        var value = ResolveOperand(store.Value);

        if (store.Target is LoadElementAddress lea && lea.IsViewAccess)
        {
            var view = ResolveOperand(lea.Source);
            var index = ResolveOperand(lea.Offset);

            if (analysis.IsScalar(lea.Offset))
            {
                // For scalar index into a view, extract lane 0 if value is vectorized
                if (!analysis.IsScalar(store.Value))
                    context.WriteLine($"{view}[{index}] = {value}[0];");
                else
                    context.WriteLine($"{view}[{index}] = {value};");
            }
            else
            {
                // Vectorized index — use scatter. When the value is scalar
                // (e.g., a constant), use ScatterFill to avoid broadcasting.
                if (analysis.IsScalar(store.Value))
                {
                    context.WriteLine(
                        $"{view}.ScatterFill(" +
                        $"{index}, {value}, {ActiveMaskName});");
                }
                else
                {
                    context.WriteLine(
                        $"{view}.ScatterStore(" +
                        $"{index}, {value}, {ActiveMaskName});");
                }
            }
            return;
        }

        // For pointer LEAs with per-lane base pointers and scalar offsets,
        // compute per-lane offset pointers via PointerOffset instead of
        // invalid inline arithmetic (nint[] + int).
        string target;
        if (store.Target is LoadElementAddress ptrLea
            && !ptrLea.IsViewAccess
            && ptrLea.Source.Type is PointerType
            && !analysis.IsScalar(ptrLea.Source)
            && analysis.IsScalar(ptrLea.Offset))
        {
            var ptrSource = ResolveOperand(ptrLea.Source);
            var offset = _sharedEmitter.EmitExpression(ptrLea.Offset);
            var elemSize = ptrLea.Source.GetTypeAs<PointerType>().ElementType.Size;
            var tmpPtrs = $"_ptroff_{ptrLea.Id}";
            context.WriteLine($"var {tmpPtrs} = new nint[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.PointerOffset(" +
                $"{tmpPtrs}, {ptrSource}, {offset} * {elemSize});");
            target = tmpPtrs;
        }
        else
        {
            target = ResolveOperand(store.Target);
        }

        // Pointer-type targets (nint[]) use PointerStore intrinsics.
        if (store.Target.Type is PointerType ptrStore)
        {
            var storeValType = GetTypeNameForCodegen(ptrStore.ElementType);
            if (analysis.IsScalar(store.Value))
            {
                context.WriteLine(
                    $"CPUVectorIntrinsics.PointerStoreFill<{storeValType}>(" +
                    $"{target}, {value}, {ActiveMaskName});");
            }
            else
            {
                context.WriteLine(
                    $"CPUVectorIntrinsics.PointerStore<{storeValType}>(" +
                    $"{target}, {value}, {ActiveMaskName});");
            }
        }
        else
        {
            context.WriteLine(
                $"{target}.MaskedStore(" +
                $"{value}, {ActiveMaskName});");
        }
    }

    /// <summary>
    /// Emits a binary arithmetic operation using CPUMathIntrinsics or a plain
    /// C# operator when both operands are scalar.
    /// </summary>
    public void EmitBinaryOp(BinaryArithmeticValue binary)
    {
        var left = ResolveOperand(binary.Left);
        var right = ResolveOperand(binary.Right);
        var result = context.GetValueName(binary);

        bool lScalar = analysis.IsScalar(binary.Left);
        bool rScalar = analysis.IsScalar(binary.Right);

        if (lScalar && rScalar)
        {
            // Operations that map to a C# operator
            string? op = binary.Kind switch
            {
                BinaryArithmeticKind.Add => "+",
                BinaryArithmeticKind.Sub => "-",
                BinaryArithmeticKind.Mul => "*",
                BinaryArithmeticKind.Div => "/",
                BinaryArithmeticKind.Rem => "%",
                BinaryArithmeticKind.And => "&",
                BinaryArithmeticKind.Or => "|",
                BinaryArithmeticKind.Xor => "^",
                BinaryArithmeticKind.Shl => "<<",
                BinaryArithmeticKind.Shr => ">>",
                _ => null
            };
            if (op is not null)
            {
                // C# has no unsigned right-shift operator — the GLSL/Java
                // spelling ">>>" does not exist here and Roslyn rejects it
                // outright. Emulate shr.un by viewing the dividend as its
                // unsigned counterpart, where ">>" shifts in zeros; left on
                // the signed type, ">>" sign-extends and corrupts the high bit.
                if (binary.IsUnsigned
                    && binary.Kind is BinaryArithmeticKind.Shr)
                {
                    var shCfg = (CPULanguageConfiguration)context.LanguageConfig;
                    var shStorage = shCfg.GetPrimitiveTypeName(
                        ((PrimitiveType)binary.Type).BasicValueType);
                    var shType = GetWiderUnsignedTypeName(
                        binary.Left.Type, binary.Right.Type,
                        binary.ArithmeticBasicValueType, shiftCount: true);
                    context.WriteLine(
                        $"var {result} = ({shStorage})" +
                        $"({UnsignedCastText(shType, left)} >> {right});");
                    return;
                }
                if (binary.IsUnsigned &&
                    binary.Kind is BinaryArithmeticKind.Div
                        or BinaryArithmeticKind.Rem)
                {
                    // Unsigned division/remainder: cast operands to the
                    // unsigned type, apply the operator, and cast the
                    // result back to the signed storage type so downstream
                    // consumers (views, broadcasts, pool slots) keep seeing
                    // the lattice type.
                    var cfg = (CPULanguageConfiguration)context.LanguageConfig;
                    var storageType = cfg.GetPrimitiveTypeName(
                        ((PrimitiveType)binary.Type).BasicValueType);
                    var uType = GetWiderUnsignedTypeName(
                        binary.Left.Type, binary.Right.Type,
                        binary.ArithmeticBasicValueType);
                    context.WriteLine(
                        $"var {result} = ({storageType})" +
                        $"({UnsignedCastText(uType, left)} {op} " +
                        $"{UnsignedCastText(uType, right)});");
                }
                else
                {
                    context.WriteLine(
                        $"var {result} = {left} {op} {right};");
                }
                return;
            }

            // Operations that require a method call (scalar path)
            string? scalarMethod = binary.Kind switch
            {
                BinaryArithmeticKind.Max => "System.Math.Max",
                BinaryArithmeticKind.Min => "System.Math.Min",
                _ => null
            };
            if (scalarMethod is not null)
            {
                if (binary.IsUnsigned)
                {
                    // Unsigned min/max: cast operands to the unsigned type
                    // so Math.Max/Min compare with unsigned semantics, then
                    // cast the result back to the signed storage type.
                    var cfg = (CPULanguageConfiguration)context.LanguageConfig;
                    var storageType = cfg.GetPrimitiveTypeName(
                        ((PrimitiveType)binary.Type).BasicValueType);
                    var uType = GetWiderUnsignedTypeName(
                        binary.Left.Type, binary.Right.Type,
                        binary.ArithmeticBasicValueType);
                    context.WriteLine(
                        $"var {result} = ({storageType}){scalarMethod}(" +
                        $"{UnsignedCastText(uType, left)}, " +
                        $"{UnsignedCastText(uType, right)});");
                }
                else
                {
                    context.WriteLine(
                        $"var {result} = {scalarMethod}({left}, {right});");
                }
                return;
            }

            throw new System.NotSupportedException(
                $"Binary op {binary.Kind} not supported");
        }

        string method = binary.Kind switch
        {
            BinaryArithmeticKind.Add => "Add",
            BinaryArithmeticKind.Sub => "Subtract",
            BinaryArithmeticKind.Mul => "Multiply",
            BinaryArithmeticKind.Div => "Divide",
            BinaryArithmeticKind.Rem => "Remainder",
            BinaryArithmeticKind.And => "BitwiseAnd",
            BinaryArithmeticKind.Or => "BitwiseOr",
            BinaryArithmeticKind.Xor => "Xor",
            BinaryArithmeticKind.Shl => "ShiftLeft",
            BinaryArithmeticKind.Shr => "ShiftRight",
            BinaryArithmeticKind.Max => "Max",
            BinaryArithmeticKind.Min => "Min",
            _ => throw new System.NotSupportedException(
                $"Binary op {binary.Kind} not supported")
        };

        // Bool bitwise ops: bool doesn't implement IBitwiseOperators,
        // so use CPUVectorIntrinsics mask helpers instead of
        // CPUMathIntrinsics.BitwiseAnd/Or/Xor.
        if (binary.Type is PrimitiveType pt
            && pt.BasicValueType == BasicValueType.Int1)
        {
            var boolMethod = binary.Kind switch
            {
                BinaryArithmeticKind.And => "AndMask",
                BinaryArithmeticKind.Or => "OrMask",
                _ => null
            };
            if (boolMethod is not null)
            {
                if (lScalar)
                {
                    var bcast = GetBroadcastName(binary);
                    context.WriteLine(
                        $"CPUVectorIntrinsics.Broadcast<bool>({bcast}, {left});");
                    context.WriteLine(
                        $"CPUVectorIntrinsics.{boolMethod}({result}, " +
                        $"{bcast}, {right});");
                }
                else if (rScalar)
                {
                    var bcast = GetBroadcastName(binary);
                    context.WriteLine(
                        $"CPUVectorIntrinsics.Broadcast<bool>({bcast}, {right});");
                    context.WriteLine(
                        $"CPUVectorIntrinsics.{boolMethod}({result}, " +
                        $"{left}, {bcast});");
                }
                else
                {
                    context.WriteLine(
                        $"CPUVectorIntrinsics.{boolMethod}({result}, " +
                        $"{left}, {right});");
                }
                return;
            }
        }

        // Ops whose semantics depend on unsigned interpretation (>>, /, %,
        // and the ordering min/max) have no unsigned overloads in
        // CPUMathIntrinsics (shifts are signed-only; arithmetic intrinsics
        // take the lattice type). Emit per-lane loops instead: >>> and
        // explicit casts reinterpret the operand bits as unsigned per lane,
        // and the result is assigned back to the signed storage type.
        if (binary.IsUnsigned && IsSignSensitiveOperator(binary.Kind))
        {
            var ucfg = (CPULanguageConfiguration)context.LanguageConfig;
            var storageType = ucfg.GetPrimitiveTypeName(
                ((PrimitiveType)binary.Type).BasicValueType);
            var uType = GetWiderUnsignedTypeName(
                binary.Left.Type, binary.Right.Type,
                binary.ArithmeticBasicValueType,
                shiftCount: binary.Kind == BinaryArithmeticKind.Shr);

            if (binary.Kind == BinaryArithmeticKind.Shr)
            {
                // C# has no unsigned right-shift operator, so emulate shr.un by
                // viewing the dividend as its unsigned counterpart: ">>" then
                // shifts in zeros instead of replicating the sign bit. Left on
                // the signed storage type, ">>" sign-extends and corrupts the
                // high bit.
                string lAcc = lScalar ? left : $"{left}[_ui]";
                string rAcc = rScalar ? right : $"{right}[_ui]";
                context.WriteLine(
                    $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                    $"{result}[_ui] = ({storageType})" +
                    $"({UnsignedCastText(uType, lAcc)} >> {rAcc});");
            }
            else if (binary.Kind is BinaryArithmeticKind.Div
                     or BinaryArithmeticKind.Rem)
            {
                // Unsigned division/remainder: guard inactive lanes of the
                // divisor array, then cast operands per lane.
                if (!rScalar)
                {
                    // The guard's scratch copy is stamped in the divisor's own
                    // element type. Handing it the result's storage type emits
                    // an ill-typed assignment (CS0029) whenever the two
                    // operands differ in width.
                    // Operands are VALUES, not type nodes, so the operand's own
                    // type is reached through .Type — casting the operand itself
                    // to PrimitiveType is always null and silently fell back to
                    // the result type, defeating the guard this line exists for.
                    var divisorElem = (binary.Right.Type as PrimitiveType)?.BasicValueType
                                      ?? ((PrimitiveType)binary.Type).BasicValueType;
                    right = EmitDivGuard(
                        binary.Right, right,
                        ucfg.GetPrimitiveTypeName(divisorElem));
                }

                string opChar = binary.Kind == BinaryArithmeticKind.Div
                    ? "/" : "%";
                if (lScalar)
                {
                    context.WriteLine(
                        $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                        $"{result}[_ui] = ({storageType})" +
                        $"({UnsignedCastText(uType, left)} {opChar} " +
                        $"({uType})({right}[_ui]));");
                }
                else if (rScalar)
                {
                    context.WriteLine(
                        $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                        $"{result}[_ui] = ({storageType})" +
                        $"(({uType})({left}[_ui]) {opChar} " +
                        $"{UnsignedCastText(uType, right)});");
                }
                else
                {
                    context.WriteLine(
                        $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                        $"{result}[_ui] = ({storageType})" +
                        $"(({uType})({left}[_ui]) {opChar} " +
                        $"({uType})({right}[_ui]));");
                }
            }
            else
            {
                // Min/Max: per-lane Math.Max/Min on the unsigned type.
                var methodName = binary.Kind == BinaryArithmeticKind.Max
                    ? "System.Math.Max" : "System.Math.Min";
                if (lScalar)
                {
                    // Route the lane operand through UnsignedCastText so the
                    // unchecked(...) suppression covers it exactly as it does
                    // the scalar side; a folded constant wider than uType would
                    // otherwise trip CS0221 in the generated source.
                    var laneRhs = UnsignedCastText(uType, $"{right}[_ui]");
                    context.WriteLine(
                        $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                        $"{result}[_ui] = ({storageType}){methodName}(" +
                        $"{UnsignedCastText(uType, left)}, {laneRhs});");
                }
                else if (rScalar)
                {
                    var laneLhs = UnsignedCastText(uType, $"{left}[_ui]");
                    context.WriteLine(
                        $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                        $"{result}[_ui] = ({storageType}){methodName}(" +
                        $"{laneLhs}, {UnsignedCastText(uType, right)});");
                }
                else
                {
                    context.WriteLine(
                        $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                        $"{result}[_ui] = ({storageType}){methodName}(" +
                        $"({uType})({left}[_ui]), ({uType})({right}[_ui]));");
                }
            }
            return;
        }

        // Heterogeneous operand types: CPUMathIntrinsics requires all
        // operands to share one element type (e.g., a long[] data array
        // shifted by an int[] amount array). Fall back to per-lane loops
        // with native operators; C# promotion widens the narrower operand
        // and the result is cast back to the storage type.
        var lPrimHet = binary.Left.Type as PrimitiveType;
        var rPrimHet = binary.Right.Type as PrimitiveType;
        if (lPrimHet != null && rPrimHet != null
            && lPrimHet.BasicValueType != rPrimHet.BasicValueType)
        {
            var hcfg = (CPULanguageConfiguration)context.LanguageConfig;
            var hetStorage = hcfg.GetPrimitiveTypeName(
                ((PrimitiveType)binary.Type).BasicValueType);

            // Min/Max have no native operator, so they cannot join the operator
            // table below. They also need each side converted explicitly: the
            // generic path further down supplies ONE element type for both
            // operand arrays, which CPUMathIntrinsics.Min/Max cannot bind when
            // the two arrays differ in width (CS1503). Widening both operands
            // to the wider of the two evaluates the comparison at a width that
            // represents either, then narrows back to the storage type.
            if (binary.Kind is BinaryArithmeticKind.Min or BinaryArithmeticKind.Max)
            {
                var widerHet = lPrimHet.Size >= rPrimHet.Size ? lPrimHet : rPrimHet;
                var wideName = hcfg.GetPrimitiveTypeName(widerHet.BasicValueType);
                var minMax = binary.Kind == BinaryArithmeticKind.Max
                    ? "System.Math.Max" : "System.Math.Min";
                string lAccMinMax = lScalar ? left : $"{left}[_ui]";
                string rAccMinMax = rScalar ? right : $"{right}[_ui]";
                context.WriteLine(
                    $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                    $"{result}[_ui] = ({hetStorage}){minMax}(" +
                    $"({wideName})({lAccMinMax}), ({wideName})({rAccMinMax}));");
                return;
            }

            string? hetOp = binary.Kind switch
            {
                BinaryArithmeticKind.Add => "+",
                BinaryArithmeticKind.Sub => "-",
                BinaryArithmeticKind.Mul => "*",
                BinaryArithmeticKind.Div => "/",
                BinaryArithmeticKind.Rem => "%",
                BinaryArithmeticKind.And => "&",
                BinaryArithmeticKind.Or => "|",
                BinaryArithmeticKind.Xor => "^",
                BinaryArithmeticKind.Shl => "<<",
                BinaryArithmeticKind.Shr => ">>",
                _ => null
            };
            if (hetOp != null)
            {
                // An unsigned shift never lands here: the sign-sensitive block
                // above already claimed every IsUnsigned Shr and returned.

                // A vector divisor can hold zero in a lane the branch never
                // activated, and the per-lane loop visits every lane regardless
                // of the mask — DivideByZeroException follows. The homogeneous
                // paths guard the same way; a scalar divisor is already safe
                // because the broadcast fills all of its lanes.
                if (hetOp is "/" or "%" && !rScalar)
                    right = EmitDivGuard(
                        binary.Right,
                        right,
                        hcfg.GetPrimitiveTypeName(rPrimHet.BasicValueType));

                string lAcc = lScalar ? left : $"{left}[_ui]";
                string rAcc = rScalar ? right : $"{right}[_ui]";

                context.WriteLine(
                    $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                    $"{result}[_ui] = ({hetStorage})({lAcc} {hetOp} {rAcc});");
                return;
            }
        }

        // Derive the element type for explicit generic arguments to
        // avoid type inference failures with mixed scalar/vector operands.
        // Shift operations (ShiftLeft/ShiftRight) are non-generic — they
        // have concrete int/long overloads, so skip the <T> suffix.
        var config = (CPULanguageConfiguration)context.LanguageConfig;
        var elemType = config.GetPrimitiveTypeName(
            ((PrimitiveType)binary.Type).BasicValueType);
        bool isShift = binary.Kind is BinaryArithmeticKind.Shl
            or BinaryArithmeticKind.Shr;
        var typeArg = isShift ? "" : $"<{elemType}>";

        // For division/remainder, guard inactive lanes in the divisor
        // with 1 to prevent DivideByZeroException on masked-out lanes
        bool isDivRem = binary.Kind is BinaryArithmeticKind.Div
            or BinaryArithmeticKind.Rem;

        if (lScalar)
        {
            var bcast = GetBroadcastName(binary);
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{bcast}, {left});");
            if (isDivRem)
                right = EmitDivGuard(binary.Right, right, elemType);
            context.WriteLine(
                $"CPUMathIntrinsics.{method}{typeArg}(" +
                $"{result}, {bcast}, {right});");
        }
        else if (rScalar)
        {
            var bcast = GetBroadcastName(binary);
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{bcast}, {right});");
            // Scalar divisor is safe (broadcast fills all lanes)
            context.WriteLine(
                $"CPUMathIntrinsics.{method}{typeArg}(" +
                $"{result}, {left}, {bcast});");
        }
        else
        {
            if (isDivRem)
                right = EmitDivGuard(binary.Right, right, elemType);
            context.WriteLine(
                $"CPUMathIntrinsics.{method}{typeArg}(" +
                $"{result}, {left}, {right});");
        }
    }

    /// <summary>
    /// Monotonic counter giving every divisor-guard scratch buffer a unique
    /// name, so guarding the same divisor value twice in one method cannot
    /// collide (CS0136).
    /// </summary>
    /// <remarks>
    /// The name must stay unique PER SITE, not per divisor: a scratch declared
    /// inside one branch scope is not visible in a sibling branch, so sharing a
    /// buffer between two guard sites would emit a reference to a variable that
    /// is out of scope. Sharing is only safe once the declaration is hoisted to
    /// method scope, which the emitter has no prologue pass for.
    /// </remarks>
    private int _divGuardCounter;

    /// <summary>
    /// Copies a divisor array into a per-emission scratch buffer whose
    /// inactive lanes hold 1, preventing DivideByZeroException on masked-out
    /// SIMD lanes. The guard must NOT stamp into the shared divisor array:
    /// aliased operands survive CSE, so a later read of the same SSA value
    /// would observe the injected ones and silently corrupt the result.
    /// Returns the scratch name the caller must divide by.
    /// </summary>
    private string EmitDivGuard(
        Value divisorValue, string divisor, string elemType)
    {
        var scratch = $"_div_safe_{divisorValue.Id}_{_divGuardCounter++}";
        context.WriteLine($"var {scratch} = new {elemType}[SIMDWidth];");
        // One loop copies the live lanes and stamps the inactive ones with 1.
        context.WriteLine(
            $"for (int _g = 0; _g < SIMDWidth; _g++) " +
            $"if (!{ActiveMaskName}[_g]) " +
            $"{scratch}[_g] = ({elemType})1; " +
            $"else {scratch}[_g] = ({elemType}){divisor}[_g];");
        return scratch;
    }

    /// <summary>
    /// Emits a unary arithmetic operation using CPUMathIntrinsics or a plain
    /// C# operator when the operand is scalar.
    /// </summary>
    public void EmitUnaryOp(UnaryArithmeticValue unary)
    {
        var operand = ResolveOperand(unary.Value);
        var result = context.GetValueName(unary);

        if (analysis.IsScalar(unary.Value))
        {
            // Scalar unary operations use plain C# operators or Math calls
            var expr = unary.Kind switch
            {
                UnaryArithmeticKind.Neg => $"-{operand}",
                // Not is overloaded: bitwise complement for integers, logical
                // negation for booleans. Emitting '~' on a bool is not a
                // cosmetic slip — C# rejects it outright (CS0023), and if the
                // predicate were carried as an int the complement would be
                // nonzero for both 0 and 1, taking the guarded branch
                // unconditionally. Matches ExpressionEmitter.GetUnaryOperator.
                UnaryArithmeticKind.Not =>
                    unary.ArithmeticBasicValueType == ArithmeticBasicValueType.UInt1
                        ? $"!{operand}"
                        : $"~{operand}",
                UnaryArithmeticKind.Abs => $"Math.Abs({operand})",
                UnaryArithmeticKind.Sqrt => $"Math.Sqrt({operand})",
                UnaryArithmeticKind.Sin => $"Math.Sin({operand})",
                UnaryArithmeticKind.Cos => $"Math.Cos({operand})",
                UnaryArithmeticKind.Tan => $"Math.Tan({operand})",
                UnaryArithmeticKind.Asin => $"Math.Asin({operand})",
                UnaryArithmeticKind.Acos => $"Math.Acos({operand})",
                UnaryArithmeticKind.Atan => $"Math.Atan({operand})",
                UnaryArithmeticKind.Sinh => $"Math.Sinh({operand})",
                UnaryArithmeticKind.Cosh => $"Math.Cosh({operand})",
                UnaryArithmeticKind.Tanh => $"Math.Tanh({operand})",
                UnaryArithmeticKind.Asinh => $"Math.Asinh({operand})",
                UnaryArithmeticKind.Acosh => $"Math.Acosh({operand})",
                UnaryArithmeticKind.Atanh => $"Math.Atanh({operand})",
                UnaryArithmeticKind.Exp => $"Math.Exp({operand})",
                UnaryArithmeticKind.Exp2 => $"Math.Pow(2.0, {operand})",
                UnaryArithmeticKind.Log => $"Math.Log({operand})",
                UnaryArithmeticKind.Log2 => $"Math.Log2({operand})",
                UnaryArithmeticKind.Log10 => $"Math.Log10({operand})",
                UnaryArithmeticKind.Floor => $"Math.Floor({operand})",
                UnaryArithmeticKind.Ceiling => $"Math.Ceiling({operand})",
                UnaryArithmeticKind.Rcp => $"(1.0 / {operand})",
                _ => null
            };
            if (expr != null)
            {
                context.WriteLine($"var {result} = {expr};");
                return;
            }
            // Unknown kind — fall through to shared emitter via return false
        }

        // Vectorized unary operations use CPUMathIntrinsics
        var config = (CPULanguageConfiguration)context.LanguageConfig;
        var elemType = (unary.Type is PrimitiveType pt)
            ? config.GetPrimitiveTypeName(pt.BasicValueType) : "int";

        string? method = unary.Kind switch
        {
            UnaryArithmeticKind.Neg => "Negate",
            UnaryArithmeticKind.Not => "OnesComplement",
            UnaryArithmeticKind.Abs => "Abs",
            UnaryArithmeticKind.Sqrt => "Sqrt",
            UnaryArithmeticKind.Sin => "Sin",
            UnaryArithmeticKind.Cos => "Cos",
            UnaryArithmeticKind.Tan => "Tan",
            UnaryArithmeticKind.Asin => "Asin",
            UnaryArithmeticKind.Acos => "Acos",
            UnaryArithmeticKind.Atan => "Atan",
            UnaryArithmeticKind.Sinh => "Sinh",
            UnaryArithmeticKind.Cosh => "Cosh",
            UnaryArithmeticKind.Tanh => "Tanh",
            UnaryArithmeticKind.Asinh => "Asinh",
            UnaryArithmeticKind.Acosh => "Acosh",
            UnaryArithmeticKind.Atanh => "Atanh",
            UnaryArithmeticKind.Exp => "Exp",
            UnaryArithmeticKind.Exp2 => "Exp2",
            UnaryArithmeticKind.Log => "Log",
            UnaryArithmeticKind.Log2 => "Log2",
            UnaryArithmeticKind.Log10 => "Log10",
            UnaryArithmeticKind.Floor => "Floor",
            UnaryArithmeticKind.Ceiling => "Ceiling",
            _ => null
        };

        // Logical negation of a boolean lane cannot go through
        // CPUMathIntrinsics.OnesComplement<T>: T is constrained to
        // IBitwiseOperators<T, T, T>, which bool does not implement, so the
        // instantiated call is rejected with CS0315. Spell it as a per-lane
        // '!', mirroring the bool special case in EmitCompare.
        if (unary.Kind == UnaryArithmeticKind.Not &&
            unary.ArithmeticBasicValueType == ArithmeticBasicValueType.UInt1)
        {
            // A scalar Not returned earlier (the scalar switch arm above is
            // unconditional and non-null), so only the vectorized lane path
            // reaches here.
            string acc = $"{operand}[_ui]";
            context.WriteLine(
                $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                $"{result}[_ui] = !{acc};");
            return;
        }

        if (method != null)
        {
            context.WriteLine(
                $"CPUMathIntrinsics.{method}<{elemType}>(" +
                $"{result}, {operand});");
            return;
        }

        // Fallback to shared expression emitter for unhandled kinds
        var typeEmitter = new TypeEmitter(context);
        var exprEmitter = new ExpressionEmitter(context, typeEmitter);
        var expr2 = exprEmitter.EmitDefinition(unary);
        context.WriteLine($"{result} = {expr2};");
    }

    /// <summary>
    /// Emits a comparison operation producing a bool[] mask using CPUMathIntrinsics,
    /// or a plain C# operator when both operands are scalar.
    /// </summary>
    public void EmitCompare(CompareValue compare)
    {
        var left = ResolveOperand(compare.Left);
        var right = ResolveOperand(compare.Right);
        var result = context.GetValueName(compare);

        bool lScalar = analysis.IsScalar(compare.Left);
        bool rScalar = analysis.IsScalar(compare.Right);

        if (lScalar && rScalar)
        {
            string op = compare.Kind switch
            {
                CompareKind.Equal => "==",
                CompareKind.NotEqual => "!=",
                CompareKind.LessThan => "<",
                CompareKind.LessEqual => "<=",
                CompareKind.GreaterThan => ">",
                CompareKind.GreaterEqual => ">=",
                _ => throw new System.NotSupportedException(
                    $"Compare {compare.Kind} not supported")
            };
            if (compare.IsUnsignedOrUnordered && IsOrderingCompare(compare.Kind))
            {
                // Operand bits must be interpreted as unsigned: cast both
                // operands to the unsigned type before comparing.
                var uType = GetWiderUnsignedTypeName(
                    compare.Left.Type, compare.Right.Type, compare.CompareType);
                context.WriteLine(
                    $"var {result} = {UnsignedCastText(uType, left)} " +
                    $"{op} {UnsignedCastText(uType, right)};");
            }
            else
            {
                context.WriteLine(
                    $"var {result} = {left} {op} {right};");
            }
            return;
        }

        string method = compare.Kind switch
        {
            CompareKind.Equal => "Equal",
            CompareKind.NotEqual => "NotEqual",
            CompareKind.LessThan => "LessThan",
            CompareKind.LessEqual => "LessEqual",
            CompareKind.GreaterThan => "GreaterThan",
            CompareKind.GreaterEqual => "GreaterEqual",
            _ => throw new System.NotSupportedException(
                $"Compare {compare.Kind} not supported")
        };

        // Ordering comparisons on unsigned bits have no unsigned overloads
        // in CPUMathIntrinsics. Emit per-lane loops with explicit casts
        // instead: the operand bits are reinterpreted as unsigned per lane.
        if (compare.IsUnsignedOrUnordered && IsOrderingCompare(compare.Kind))
        {
            var uType = GetWiderUnsignedTypeName(
                compare.Left.Type, compare.Right.Type, compare.CompareType);
            string uOp = compare.Kind switch
            {
                CompareKind.LessThan => "<",
                CompareKind.LessEqual => "<=",
                CompareKind.GreaterThan => ">",
                CompareKind.GreaterEqual => ">=",
                _ => throw new System.NotSupportedException(
                    $"Compare {compare.Kind} not supported")
            };

            if (lScalar)
            {
                context.WriteLine(
                    $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                    $"{result}[_ui] = {UnsignedCastText(uType, left)} " +
                    $"{uOp} ({uType})({right}[_ui]);");
            }
            else if (rScalar)
            {
                context.WriteLine(
                    $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                    $"{result}[_ui] = ({uType})({left}[_ui]) " +
                    $"{uOp} {UnsignedCastText(uType, right)};");
            }
            else
            {
                context.WriteLine(
                    $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                    $"{result}[_ui] = ({uType})({left}[_ui]) " +
                    $"{uOp} ({uType})({right}[_ui]);");
            }
            return;
        }

        // Bool operands: bool doesn't implement the numeric operator
        // interfaces, so CPUMathIntrinsics comparison methods reject
        // T=bool (CS0315). Emit per-lane loops with native comparison
        // operators instead, mirroring the bool bitwise special case.
        var lbc = compare.Left.Type as PrimitiveType;
        var rbc = compare.Right.Type as PrimitiveType;
        if (lbc != null && rbc != null
            && lbc.BasicValueType == BasicValueType.Int1
            && rbc.BasicValueType == BasicValueType.Int1)
        {
            string bcOp = compare.Kind switch
            {
                CompareKind.Equal => "==",
                CompareKind.NotEqual => "!=",
                // Ordering comparisons on bool operands have no defined
                // semantics and would emit code the C# compiler rejects
                // (operator '<' cannot be applied to bool operands, CS0023).
                // Surface the gap loudly instead of generating uncompilable
                // source.
                _ => throw new System.NotSupportedException(
                    $"Compare {compare.Kind} on bool operands is not supported")
            };
            string lAcc = lScalar ? left : $"{left}[_ui]";
            string rAcc = rScalar ? right : $"{right}[_ui]";
            context.WriteLine(
                $"for (int _ui = 0; _ui < SIMDWidth; _ui++) " +
                $"{result}[_ui] = {lAcc} {bcOp} {rAcc};");
            return;
        }

        // Detect type mismatch (e.g., int vs long in bounds checks).
        // CPUMathIntrinsics comparison methods require both operands to
        // be the same type T. When they differ, widen the narrower operand.
        var leftPrim = compare.Left.Type as PrimitiveType;
        var rightPrim = compare.Right.Type as PrimitiveType;
        if (leftPrim != null && rightPrim != null
            && leftPrim.BasicValueType != rightPrim.BasicValueType)
        {
            EmitMismatchedCompare(
                left, right, result, lScalar, rScalar,
                method, leftPrim, rightPrim);
            return;
        }

        // Derive the element type for explicit generic arguments
        var cmpConfig = (CPULanguageConfiguration)context.LanguageConfig;
        var cmpElemType = leftPrim != null
            ? cmpConfig.GetPrimitiveTypeName(leftPrim.BasicValueType)
            : "int";

        if (lScalar)
        {
            var bcast = GetBroadcastName(compare);
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{cmpElemType}>(" +
                $"{bcast}, {left});");
            context.WriteLine(
                $"CPUMathIntrinsics.{method}<{cmpElemType}>(" +
                $"{result}, {bcast}, {right});");
        }
        else if (rScalar)
        {
            var bcast = GetBroadcastName(compare);
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{cmpElemType}>(" +
                $"{bcast}, {right});");
            context.WriteLine(
                $"CPUMathIntrinsics.{method}<{cmpElemType}>(" +
                $"{result}, {left}, {bcast});");
        }
        else
        {
            context.WriteLine(
                $"CPUMathIntrinsics.{method}<{cmpElemType}>(" +
                $"{result}, {left}, {right});");
        }
    }

    /// <summary>
    /// Emits a comparison where the left and right operands have different
    /// primitive types (e.g., <c>int</c> vs <c>long</c> in bounds checks).
    /// The narrower operand is widened to match the wider operand's type
    /// before the comparison.
    /// </summary>
    private void EmitMismatchedCompare(
        string left, string right, string result,
        bool lScalar, bool rScalar,
        string method,
        PrimitiveType leftPrim, PrimitiveType rightPrim)
    {
        var config = (CPULanguageConfiguration)context.LanguageConfig;
        bool leftNarrower = leftPrim.Size < rightPrim.Size;
        var widerBvt = leftNarrower
            ? rightPrim.BasicValueType : leftPrim.BasicValueType;
        var narrowerBvt = leftNarrower
            ? leftPrim.BasicValueType : rightPrim.BasicValueType;
        var widerType = config.GetPrimitiveTypeName(widerBvt);
        var narrowerType = config.GetPrimitiveTypeName(narrowerBvt);

        // Sanitize result for use in C# variable names (pooled names
        // contain dots like "pool.pool_int_0" which are invalid in
        // identifiers).
        var safeResult = result.Replace('.', '_');

        // Widen the narrower operand
        if (leftNarrower)
        {
            if (lScalar)
            {
                // Scalar narrower: cast and broadcast into a fresh buffer
                var bcast = $"_cvt_{safeResult}_lb";
                context.WriteLine(
                    $"var {bcast} = new {widerType}[SIMDWidth];");
                context.WriteLine(
                    $"CPUVectorIntrinsics.Broadcast<{widerType}>(" +
                    $"{bcast}, ({widerType}){left});");
                left = bcast;
            }
            else
            {
                // Vectorized narrower: convert to wider type
                var cvt = $"_cvt_{safeResult}_l";
                context.WriteLine(
                    $"var {cvt} = new {widerType}[SIMDWidth];");
                context.WriteLine(
                    $"CPUMathIntrinsics.Convert<{narrowerType}, " +
                    $"{widerType}>({cvt}, {left});");
                left = cvt;
            }
        }
        else
        {
            if (rScalar)
            {
                var bcast = $"_cvt_{safeResult}_rb";
                context.WriteLine(
                    $"var {bcast} = new {widerType}[SIMDWidth];");
                context.WriteLine(
                    $"CPUVectorIntrinsics.Broadcast<{widerType}>(" +
                    $"{bcast}, ({widerType}){right});");
                right = bcast;
            }
            else
            {
                var cvt = $"_cvt_{safeResult}_r";
                context.WriteLine(
                    $"var {cvt} = new {widerType}[SIMDWidth];");
                context.WriteLine(
                    $"CPUMathIntrinsics.Convert<{narrowerType}, " +
                    $"{widerType}>({cvt}, {right});");
                right = cvt;
            }
        }

        // Both operands now have the same wider type
        context.WriteLine(
            $"CPUMathIntrinsics.{method}<{widerType}>(" +
            $"{result}, {left}, {right});");
    }

    /// <summary>
    /// Emits a float-as-int reinterpret bit cast. For scalar operands, uses
    /// <c>BitConverter.*Bits</c>. For vectorized (span) operands, copies
    /// bits lane by lane with <c>BitConverter</c> in a tight loop.
    /// </summary>
    public void EmitFloatAsIntCast(FloatAsIntCast cast)
    {
        var operand = ResolveOperand(cast.Source);
        var result = context.GetValueName(cast);
        var srcBvt = cast.Source.BasicValueType;
        var scalarHelper = srcBvt switch
        {
            BasicValueType.Float32 => "BitConverter.SingleToInt32Bits",
            BasicValueType.Float64 => "BitConverter.DoubleToInt64Bits",
            _ => null
        };
        if (scalarHelper is null)
            throw new System.NotSupportedException(
                $"FloatAsIntCast from {srcBvt} not supported on CPU");

        // Scalar cast: the result name is a scalar variable (e.g. "x_42"),
        // use `var result = helper(operand);`. For vectorized casts the
        // result is a pool slot (e.g. `pool.pool_long_2`) — emit a per-lane
        // loop without `var`.
        if (analysis.IsScalar(cast))
        {
            context.WriteLine($"var {result} = {scalarHelper}({operand});");
            return;
        }

        // Vectorized result; the source may be scalar (broadcast) or
        // vectorized (per-lane). We detect scalar source by checking the
        // analysis and avoid indexing the operand in that case.
        var operandAccess = analysis.IsScalar(cast.Source)
            ? operand
            : $"{operand}[_bi]";
        context.WriteLine(
            $"for (int _bi = 0; _bi < SIMDWidth; _bi++) " +
            $"{result}[_bi] = {scalarHelper}({operandAccess});");
    }

    /// <summary>
    /// Emits an int-as-float reinterpret bit cast. For scalar operands, uses
    /// <c>BitConverter.*Bits</c>. For vectorized (span) operands, copies
    /// bits lane by lane.
    /// </summary>
    public void EmitIntAsFloatCast(IntAsFloatCast cast)
    {
        var operand = ResolveOperand(cast.Source);
        var result = context.GetValueName(cast);
        var tgtBvt = cast.BasicValueType;
        var scalarHelper = tgtBvt switch
        {
            BasicValueType.Float32 => "BitConverter.Int32BitsToSingle",
            BasicValueType.Float64 => "BitConverter.Int64BitsToDouble",
            _ => null
        };
        if (scalarHelper is null)
            throw new System.NotSupportedException(
                $"IntAsFloatCast to {tgtBvt} not supported on CPU");

        // Scalar cast: the result name is a scalar variable (e.g. "x_42"),
        // use `var result = helper(operand);`. For vectorized casts the
        // result is a pool slot (e.g. `pool.pool_long_2`) — emit a per-lane
        // loop without `var`.
        if (analysis.IsScalar(cast))
        {
            context.WriteLine($"var {result} = {scalarHelper}({operand});");
            return;
        }

        var operandAccess = analysis.IsScalar(cast.Source)
            ? operand
            : $"{operand}[_bi]";
        context.WriteLine(
            $"for (int _bi = 0; _bi < SIMDWidth; _bi++) " +
            $"{result}[_bi] = {scalarHelper}({operandAccess});");
    }

    /// <summary>
    /// Emits a type conversion operation.
    /// </summary>
    public void EmitConvert(ConvertValue convert)
    {
        var operand = ResolveOperand(convert.Value);
        var result = context.GetValueName(convert);
        var config = (CPULanguageConfiguration)context.LanguageConfig;
        var targetType = config.GetPrimitiveTypeName(convert.TargetType);

        if (analysis.IsScalar(convert.Value))
        {
            // For sign-extension from an unsigned C# type to a wider type
            // (e.g., byte→int where the IR says sign-extend), cast through
            // the signed intermediate: (int)(sbyte)byteVal. Without this,
            // (int)byteVal zero-extends (255 stays 255 instead of -1).
            var sourceArith = convert.SourceType;
            var signedSourceType = config.GetPrimitiveTypeName(sourceArith);
            var sourceBvt = convert.Value.BasicValueType;
            var unsignedSourceType = config.GetPrimitiveTypeName(sourceBvt);
            if (!convert.IsSourceUnsigned
                && signedSourceType != unsignedSourceType)
            {
                // The IR source is signed but the C# type is unsigned
                // (e.g., Int8→sbyte but the var is byte). Cast through
                // the signed type to get proper sign extension.
                context.WriteLine(
                    $"var {result} = ({targetType})({signedSourceType})" +
                    $"{operand};");
            }
            else
            {
                context.WriteLine(
                    $"var {result} = ({targetType}){operand};");
            }
        }
        else
        {
            var sourceType = config.GetPrimitiveTypeName(
                ((PrimitiveType)convert.Value.Type).BasicValueType);
            context.WriteLine(
                $"CPUMathIntrinsics.Convert<{sourceType}, {targetType}>(" +
                $"{result}, {operand});");
        }
    }

    /// <summary>
    /// Emits a predicate (conditional select) operation. When the condition
    /// is vectorized (<c>bool[]</c>), uses <c>CPUVectorIntrinsics.Select</c>
    /// instead of the C# ternary operator.
    /// </summary>
    public void EmitPredicate(Predicate predicate)
    {
        var condition = ResolveOperand(predicate.Condition);
        var trueVal = ResolveOperand(predicate.TrueValue);
        var falseVal = ResolveOperand(predicate.FalseValue);
        var result = context.GetValueName(predicate);

        if (analysis.IsScalar(predicate.Condition))
        {
            // Scalar condition — plain ternary
            context.WriteLine(
                $"var {result} = {condition} ? {trueVal} : {falseVal};");
            return;
        }

        // Vectorized condition — use Select with explicit type arg
        var config = (CPULanguageConfiguration)context.LanguageConfig;
        var elemType = predicate.Type is PrimitiveType pt
            ? config.GetPrimitiveTypeName(pt.BasicValueType) : "int";

        // Use the value's unique ID for temporary variable names to avoid
        // collisions when multiple Predicate values reuse the same pool slot.
        var uid = predicate.Id;

        // Ensure true/false values are vectorized (broadcast if scalar)
        if (analysis.IsScalar(predicate.TrueValue))
        {
            var bcast = $"_sel_{uid}_t";
            context.WriteLine(
                $"var {bcast} = new {elemType}[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{bcast}, {trueVal});");
            trueVal = bcast;
        }
        if (analysis.IsScalar(predicate.FalseValue))
        {
            var bcast = $"_sel_{uid}_f";
            context.WriteLine(
                $"var {bcast} = new {elemType}[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{bcast}, {falseVal});");
            falseVal = bcast;
        }

        context.WriteLine(
            $"CPUVectorIntrinsics.Select<{elemType}>(" +
            $"{result}, {condition}, {trueVal}, {falseVal});");
    }

    /// <summary>
    /// Emits a non-fusable vectorized LoadElementAddress on a view.
    /// Computes per-lane memory addresses (<c>nint[]</c>) from the view's
    /// base pointer and per-lane indices, for use by atomic operations.
    /// </summary>
    public void EmitViewLEA(LoadElementAddress lea)
    {
        var view = ResolveOperand(lea.Source);
        var index = ResolveOperand(lea.Offset);
        var result = context.GetValueName(lea);

        // Get the element size for pointer arithmetic. Use TypeValue.Size so
        // struct view elements produce the correct stride (e.g. a view of an
        // 8-int [InlineArray(8)] struct must stride by 32, not fall back to 4).
        var elemType = lea.Source.Type is ViewType vt
            ? vt.ElementType : lea.Source.Type;
        var elemSize = elemType.Size;

        // Scalar offset: broadcast to a per-lane array first
        if (analysis.IsScalar(lea.Offset))
        {
            var bcast = $"_lea_idx_{lea.Id}";
            context.WriteLine(
                $"var {bcast} = new int[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<int>({bcast}, {index});");
            index = bcast;
        }

        context.WriteLine(
            $"CPUVectorIntrinsics.ComputeViewAddresses(" +
            $"{result}, {view}, {index}, {elemSize}, {ActiveMaskName});");
    }

    /// <summary>
    /// Emits a warp reduce operation using the CPU's vectorized helpers.
    /// The operand is resolved through the vectorized path so that
    /// per-lane arrays feed into the <c>ReadOnlySpan&lt;T&gt;</c> parameters
    /// of <c>CPUVectorIntrinsics.WarpReduce*</c>.
    /// </summary>
    public void EmitWarpReduce(WarpReduce reduce)
    {
        var variable = ResolveOperand(reduce.Variable);
        var result = context.GetValueName(reduce);
        var op = reduce.IntrinsicOp
            ?? throw new System.NotSupportedException(
                "Custom warp reduce operations must be lowered before codegen");
        var type = reduce.BasicValueType.GetArithmeticBasicValueType(false);

        if (analysis.IsScalar(reduce.Variable))
        {
            var config = (CPULanguageConfiguration)context.LanguageConfig;
            var elemType = config.GetPrimitiveTypeName(
                ((PrimitiveType)reduce.Type).BasicValueType);
            var bcast = $"_wr_bcast_{reduce.Id}";
            context.WriteLine(
                $"var {bcast} = new {elemType}[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{bcast}, {variable});");
            variable = bcast;
        }

        var text = context.IntrinsicEmitter.EmitWarpReduce(
            variable, op, reduce.Kind, type);
        context.WriteLine($"{result} = {text};");
    }

    /// <summary>
    /// Emits a warp scan operation using the CPU's vectorized helpers.
    /// </summary>
    public void EmitWarpScan(WarpScan scan)
    {
        var variable = ResolveOperand(scan.Variable);
        var result = context.GetValueName(scan);
        var op = scan.IntrinsicOp
            ?? throw new System.NotSupportedException(
                "Custom warp scan operations must be lowered before codegen");
        var type = scan.BasicValueType.GetArithmeticBasicValueType(false);

        if (analysis.IsScalar(scan.Variable))
        {
            var config = (CPULanguageConfiguration)context.LanguageConfig;
            var elemType = config.GetPrimitiveTypeName(
                ((PrimitiveType)scan.Type).BasicValueType);
            var bcast = $"_ws_bcast_{scan.Id}";
            context.WriteLine(
                $"var {bcast} = new {elemType}[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{bcast}, {variable});");
            variable = bcast;
        }

        var text = context.IntrinsicEmitter.EmitWarpScan(
            variable, op, scan.Kind, type);
        context.WriteLine($"{result} = {text};");
    }

    /// <summary>
    /// Emits a shuffle operation with proper vectorized operand resolution.
    /// Broadcasts scalar origin (e.g., warpIdx) to a per-lane array before
    /// calling the CPU shuffle helper.
    /// </summary>
    public void EmitShuffle(Shuffle shuffle)
    {
        var variable = ResolveOperand(shuffle.Variable);
        var origin = ResolveOperand(shuffle.Origin);
        var result = context.GetValueName(shuffle);
        var type = shuffle.BasicValueType.GetArithmeticBasicValueType(false);

        var config = (CPULanguageConfiguration)context.LanguageConfig;
        var elemType = config.GetPrimitiveTypeName(
            ((PrimitiveType)shuffle.Type).BasicValueType);

        if (analysis.IsScalar(shuffle.Origin))
        {
            // Generic shuffle takes per-lane indices (ReadOnlySpan<int>),
            // so broadcast the scalar to an array. Up/Down/Xor take a
            // scalar int delta — pass through unchanged.
            if (shuffle.Kind == ShuffleKind.Generic)
            {
                var bcast = $"_shfl_org_{shuffle.Id}";
                context.WriteLine(
                    $"var {bcast} = new int[SIMDWidth];");
                context.WriteLine(
                    $"CPUVectorIntrinsics.Broadcast<int>(" +
                    $"{bcast}, {origin});");
                origin = bcast;
            }
        }

        if (analysis.IsScalar(shuffle.Variable))
        {
            var bcast = $"_shfl_val_{shuffle.Id}";
            context.WriteLine(
                $"var {bcast} = new {elemType}[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{bcast}, {variable});");
            variable = bcast;
        }

        var text = context.IntrinsicEmitter.EmitShuffle(
            variable, origin, shuffle.Kind, type);
        context.WriteLine($"{result} = {text};");
    }

    /// <summary>
    /// Emits a masked atomic operation (only active lanes perform the operation).
    /// </summary>
    /// <remarks>
    /// The target is a <c>nint[]</c> of per-lane addresses. The active
    /// mask suppresses side effects for inactive lanes.
    /// </remarks>
    public void EmitAtomic(GenericAtomic atomic)
    {
        // Derive the width only once the type is known primitive, so a
        // non-primitive value type raises the readable diagnostic below
        // instead of an InvalidCastException.
        var valuePrim = atomic.Value.Type as PrimitiveType;
        if (valuePrim is null)
            throw new System.NotSupportedException(
                $"Non-primitive atomic value types " +
                $"({atomic.Value.Type.GetType().Name}) are not supported on " +
                "the CPU backend. Operands must be primitive types.");
        var valueType = valuePrim.BasicValueType;
        // Int1 belongs in this list too. CPUAtomicIntrinsics instantiates its
        // families for int, long, uint, ulong, float and double only, so a
        // bool operand would emit a call with no matching overload (CS1501)
        // instead of the readable diagnostic below.
        if (valueType is BasicValueType.Int1 or BasicValueType.Int8
                       or BasicValueType.Int16 or BasicValueType.Float16)
            throw new System.NotSupportedException(
                $"Sub-word atomic operations ({valueType}) are not supported " +
                $"on the CPU backend. Use 32-bit or wider types for atomics.");

        var target = ResolveOperand(atomic.Target);
        var value = ResolveOperand(atomic.Value);
        var result = context.GetValueName(atomic);

        // Min/Max are the only signedness-sensitive atomic kinds: every other
        // operation is bit-identical under two's complement. Unsigned integer
        // atomics carry their sign in AtomicFlags (BasicValueType has no
        // unsigned members), so consult ArithmeticBasicValueType, which folds
        // the flag in, and route to the unsigned-comparing intrinsics.
        var isUnsignedInteger = atomic.ArithmeticBasicValueType is
            ArithmeticBasicValueType.UInt32 or ArithmeticBasicValueType.UInt64;

        string operation = atomic.Kind switch
        {
            GenericAtomicKind.Add => "Add",
            GenericAtomicKind.Exchange => "Exchange",
            GenericAtomicKind.Min => isUnsignedInteger ? "MinUnsigned" : "Min",
            GenericAtomicKind.Max => isUnsignedInteger ? "MaxUnsigned" : "Max",
            GenericAtomicKind.And => "And",
            GenericAtomicKind.Or => "Or",
            GenericAtomicKind.Xor => "Xor",
            _ => throw new System.NotSupportedException(
                $"Atomic {atomic.Kind} not supported")
        };

        // CPUAtomicIntrinsics methods return T[] (per-lane results).
        // The value argument must be a span — broadcast scalar if needed.
        var config = (CPULanguageConfiguration)context.LanguageConfig;
        var elemType = config.GetPrimitiveTypeName(valueType);

        if (analysis.IsScalar(atomic.Value))
        {
            var bcast = $"_atomic_val_{atomic.Id}";
            context.WriteLine(
                $"var {bcast} = new {elemType}[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{bcast}, {value});");
            value = bcast;
        }

        context.WriteLine(
            $"{result} = CPUAtomicIntrinsics.{operation}(" +
            $"{target}, {value}, {ActiveMaskName});");
    }

    /// <summary>
    /// Emits a masked atomic compare-and-swap (only active lanes attempt the
    /// exchange). Mirrors <see cref="EmitAtomic"/>: the target is a
    /// <c>nint[]</c> of per-lane addresses, and scalar comparand/value
    /// operands are broadcast into per-lane arrays because
    /// <c>CPUAtomicIntrinsics.CompareExchange</c> consumes spans.
    /// </summary>
    public void EmitAtomicCAS(AtomicCAS cas)
    {
        // Derive the width only once the type is known primitive, so a
        // non-primitive value type raises the readable diagnostic below
        // instead of an InvalidCastException.
        var valuePrim = cas.Value.Type as PrimitiveType;
        if (valuePrim is null)
            throw new System.NotSupportedException(
                $"Non-primitive atomic CAS value types " +
                $"({cas.Value.Type.GetType().Name}) are not supported on the " +
                "CPU backend. Swapped values must be primitive types.");
        var valueType = valuePrim.BasicValueType;
        // As in EmitAtomic: Int1 has no CompareExchange overload in
        // CPUAtomicIntrinsics, so reject it here rather than emitting a call
        // that Roslyn cannot bind.
        if (valueType is BasicValueType.Int1 or BasicValueType.Int8
                       or BasicValueType.Int16 or BasicValueType.Float16)
            throw new System.NotSupportedException(
                $"Sub-word atomic operations ({valueType}) are not supported " +
                $"on the CPU backend. Use 32-bit or wider types for atomics.");

        var target = ResolveOperand(cas.Target);
        var compare = ResolveOperand(cas.Compare);
        var value = ResolveOperand(cas.Value);
        var result = context.GetValueName(cas);

        var config = (CPULanguageConfiguration)context.LanguageConfig;
        var elemType = config.GetPrimitiveTypeName(valueType);

        if (analysis.IsScalar(cas.Compare))
        {
            var cmpBroadcast = $"_atomic_cmp_{cas.Id}";
            // CPUAtomicIntrinsics.CompareExchange is overloaded on ONE element
            // type shared by the target, value and comparand arrays, so the
            // comparand must be spelled in the value's element type. Declaring
            // the broadcast array from the comparand's own width instantiates
            // Broadcast<T> with a type the expression does not have (CS1503),
            // and typing it from the value's width without a conversion drops
            // the narrowing cast the intrinsic expects.
            var comparePrim = cas.Compare.Type as PrimitiveType;
            var compareText = comparePrim is not null
                              && comparePrim.BasicValueType != valueType
                ? $"({elemType}){compare}"
                : compare;
            context.WriteLine(
                $"var {cmpBroadcast} = new {elemType}[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{cmpBroadcast}, {compareText});");
            compare = cmpBroadcast;
        }

        if (analysis.IsScalar(cas.Value))
        {
            var valBroadcast = $"_atomic_val_{cas.Id}";
            context.WriteLine(
                $"var {valBroadcast} = new {elemType}[SIMDWidth];");
            context.WriteLine(
                $"CPUVectorIntrinsics.Broadcast<{elemType}>(" +
                $"{valBroadcast}, {value});");
            value = valBroadcast;
        }

        // Argument order matches CPUAtomicIntrinsics.CompareExchange(targets,
        // values, comparands, mask): the desired value precedes the expected.
        context.WriteLine(
            $"{result} = CPUAtomicIntrinsics.CompareExchange(" +
            $"{target}, {value}, {compare}, {ActiveMaskName});");
    }
}

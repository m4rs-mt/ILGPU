// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ExpressionEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Util;

namespace ILGPUC.Backends;

/// <summary>
/// Emits expressions and statements from IR values directly as strings,
/// using inline precedence tracking for minimal parenthesization.
/// </summary>
sealed class ExpressionEmitter(GenerationContext context, TypeEmitter typeEmitter)
{
    /// <summary>
    /// Returns the language-specific intrinsic emitter from the generation context.
    /// </summary>
    private IntrinsicEmitter IntrinsicEmitter => context.IntrinsicEmitter;

    #region Core Data Structures

    /// <summary>
    /// A fully-emitted text fragment with its precedence level for parenthesization.
    /// </summary>
    private readonly record struct Emitted(
        string Text,
        int Precedence,
        bool IsLeftAssociative = true);

    /// <summary>
    /// C-language operator precedence levels for minimal parenthesization.
    /// Higher values bind more tightly.
    /// </summary>
    private static class Prec
    {
        public const int Assignment = 2;
        public const int Ternary = 3;
        public const int LogicalOr = 4;
        public const int LogicalAnd = 5;
        public const int BitwiseOr = 6;
        public const int BitwiseXor = 7;
        public const int BitwiseAnd = 8;
        public const int Equality = 9;
        public const int Relational = 10;
        public const int Shift = 11;
        public const int Additive = 12;
        public const int Multiplicative = 13;
        public const int Unary = 15;
        public const int Postfix = 16;
        public const int Atom = 17;
    }

    #endregion

    #region Parenthesization

    /// <summary>
    /// Returns the text of <paramref name="child"/>, wrapped in parentheses if needed.
    /// </summary>
    private static string Parenthesize(
        Emitted child,
        int parentPrecedence,
        bool isRightChild = false)
    {
        if (child.Precedence >= 16)
            return child.Text;

        if (child.Precedence < parentPrecedence)
            return $"({child.Text})";

        if (child.Precedence == parentPrecedence)
        {
            if (isRightChild && child.IsLeftAssociative)
                return $"({child.Text})";
            if (!isRightChild && !child.IsLeftAssociative)
                return $"({child.Text})";
        }

        return child.Text;
    }

    #endregion

    #region Public API

    /// <summary>
    /// Emits an expression for a value with minimal parentheses.
    /// When the value has a variable, this returns the variable name.
    /// </summary>
    public string EmitExpression(Value value) => Emit(value).Text;

    /// <summary>
    /// Emits the defining expression for a value, bypassing the variable name
    /// shortcut. Used when generating the RHS of a variable assignment.
    /// </summary>
    public string EmitDefinition(Value value) => EmitDirect(value).Text;

    /// <summary>
    /// Emits the statement that assigns the sine and the cosine of the same
    /// operand to their variables at once.
    /// </summary>
    /// <param name="sin">The sine value.</param>
    /// <param name="cos">The cosine value of the same operand.</param>
    public string EmitSinCos(UnaryArithmeticValue sin, UnaryArithmeticValue cos) =>
        IntrinsicEmitter.EmitSinCos(
            EmitExpression(sin.Value),
            context.GetValueName(sin),
            context.GetValueName(cos),
            sin.ArithmeticBasicValueType)!;

    /// <summary>
    /// Emits a statement for a value that doesn't produce a result.
    /// </summary>
    public string EmitStatement(Value value)
    {
        return value switch
        {
            Store store => EmitStore(store),
            Barrier barrier => $"{IntrinsicEmitter.EmitBarrier(barrier.Kind)};",
            MemoryBarrier fence => $"{IntrinsicEmitter.EmitMemoryFence(fence.Kind)};",
            PredicateBarrier barrier => $"{EmitPredicateBarrier(barrier).Text};",
            // Calls can have side effects and must be emitted as statements
            // even when a non-void result is unused (the result is simply
            // discarded, which is valid in all C-family target languages).
            MethodCall call => $"{EmitMethodCall(call).Text};",
            // Atomic operations have side effects and must be emitted even
            // when their return value (the old value) is unused.
            GenericAtomic atomic => $"{EmitAtomicOperation(atomic).Text};",
            AtomicCAS cas => $"{EmitAtomicCAS(cas).Text};",
            WriteToOutput write => EmitWriteToOutput(write),
            LanguageEmitValue emit => EmitLanguageEmit(emit),
            _ => string.Empty
        };
    }

    #endregion

    #region Main Dispatch

    /// <summary>
    /// Main dispatch: converts an IR value to an <see cref="Emitted"/> fragment.
    /// </summary>
    /// <param name="value">The value to emit.</param>
    /// <param name="keepsUnsignedType">
    /// True, if the parent gives the same result for an inline value computed in
    /// an unsigned type, such as a store, so that the value is not cast back to
    /// its signed type (see <see cref="ConvertToStorageType"/>).
    /// </param>
    private Emitted Emit(Value value, bool keepsUnsignedType = false)
    {
        // Multi-use values that have a declared variable → use the variable name
        if (context.NeedsVariable(value) && value is not (Parameter or Global))
            return new Emitted(context.GetValueName(value), Prec.Atom);

        // Values used once are emitted inline, recursing once per nesting level
        if (value is PureValue pureValue)
            StackGuard.EnsureSufficientStack(pureValue, pureValue.Scope);

        var emitted = EmitDirect(value);
        return keepsUnsignedType ? emitted : ConvertToStorageType(value, emitted);
    }

    /// <summary>
    /// Converts an inline value that is computed in an unsigned type back to the
    /// signed type that stores it.
    /// </summary>
    /// <remarks>
    /// Unsigned values are stored in signed variables of the same size, and
    /// conversions between the two emit no cast. Unsigned divisions, remainders,
    /// right shifts, Min, Max and conversions to unsigned types are emitted in
    /// unsigned types, or in int for 8 and 16-bit types, so a signed parent of
    /// such a value would be computed with an unsigned operand: (int)(a / b) / c
    /// of uint values would divide unsigned, and (long)(int)(a / b) would
    /// extend the quotient with zeros. Values assigned to variables or stored
    /// are converted to their types by the assignment, and conversions that
    /// truncate their operands or cast them to unsigned types need no cast.
    /// Only two parents skip the cast, and both are listed here: a store
    /// (<see cref="EmitStore"/>), whose target converts the value to its type
    /// anyway, and a conversion for which <see cref="ConvertsOperandType"/>
    /// returns true, which truncates or re-casts its operand and gives the same
    /// result for the signed and the unsigned type. Every other parent receives
    /// the cast.
    /// </remarks>
    private Emitted ConvertToStorageType(Value value, Emitted emitted)
    {
        var isUnsigned = value switch
        {
            BinaryArithmeticValue binary => binary.IsUnsigned &&
                binary.Kind is BinaryArithmeticKind.Div or BinaryArithmeticKind.Rem
                    or BinaryArithmeticKind.Shr or BinaryArithmeticKind.Min
                    or BinaryArithmeticKind.Max,
            ConvertValue convert => convert.IsResultUnsigned,
            _ => false
        };
        if (!isUnsigned ||
            value.BasicValueType is not (BasicValueType.Int8 or BasicValueType.Int16
                or BasicValueType.Int32 or BasicValueType.Int64))
        {
            return emitted;
        }

        var typeName = typeEmitter.GetTypeName(value.Type);
        return new Emitted(
            $"({typeName}){Parenthesize(emitted, Prec.Unary)}",
            Prec.Unary);
    }

    /// <summary>
    /// Emits a thread index or dimension built-in, cast to its IR type if the
    /// built-in is unsigned (see
    /// <see cref="LanguageConfiguration.HasUnsignedThreadBuiltIns"/>).
    /// </summary>
    private Emitted EmitBuiltIn(Value value, string builtIn) =>
        context.LanguageConfig.HasUnsignedThreadBuiltIns
            ? new($"({typeEmitter.GetTypeName(value.Type)}){builtIn}", Prec.Unary)
            : new(builtIn, Prec.Atom);

    /// <summary>
    /// Emits <c>Grid.Index</c>: the group built-in, offset by the first group
    /// of the launch chunk in chunked launches.
    /// </summary>
    private Emitted EmitGridIndex(Value value)
    {
        var builtIn = EmitBuiltIn(value, IntrinsicEmitter.EmitBlockIdx(0));
        if (!context.UsesChunkedGrid)
            return builtIn;
        // Widen unsigned built-ins that are not cast yet
        var local = builtIn.Precedence == Prec.Atom
            ? $"({typeEmitter.GetTypeName(value.Type)}){builtIn.Text}"
            : builtIn.Text;
        return new(
            $"({EntryPointLaunch.GroupOffsetParameterName} + {local})",
            Prec.Atom);
    }

    /// <summary>
    /// Emits the actual expression for a value, without checking for variable names.
    /// Used when generating the definition (RHS) of a variable assignment.
    /// </summary>
    private Emitted EmitDirect(Value value)
    {
        return value switch
        {
            // Constants
            PrimitiveValue primitive => EmitPrimitive(primitive),
            NullValue { Type: PointerType } nullPointer => new Emitted(
                context.LanguageConfig.FormatNullPointer(
                    typeEmitter.GetTypeName(nullPointer.Type)), Prec.Atom),
            NullValue nullValue => new Emitted(
                context.LanguageConfig.FormatNullLiteral(
                    nullValue.Type,
                    typeEmitter.GetTypeName(nullValue.Type)), Prec.Atom),
            UndefinedValue undef => EmitUndefined(undef),

            // Device constants
            SubGroupIndexValue or SubGroupLaneIndexValue or GroupIndexValue or
            SubGroupDimensionValue or GroupDimensionValue or
            GroupThreadCountValue => EmitBuiltIn(
                value, IntrinsicEmitter.TryEmitThreadBuiltIn(value)!),
            GridIndexValue => EmitGridIndex(value),
            GridDimensionValue => context.UsesChunkedGrid
                ? new(EntryPointLaunch.GridDimensionParameterName, Prec.Atom)
                : EmitBuiltIn(
                    value, IntrinsicEmitter.TryEmitThreadBuiltIn(value)!),

            // Parameters and globals
            Parameter param => new Emitted(
                context.GetValueName(param), Prec.Atom),
            Global global => EmitGlobal(global),

            // Pure values
            BinaryArithmeticValue binary => EmitBinaryArithmetic(binary),
            UnaryArithmeticValue unary => EmitUnaryArithmetic(unary),
            TernaryArithmeticValue ternary => EmitTernaryArithmetic(ternary),
            CompareValue compare => EmitCompare(compare),
            ConvertValue convert => EmitConvert(convert),
            FloatAsIntCast f2i => new Emitted(
                IntrinsicEmitter.EmitFloatAsInt(
                    Emit(f2i.Source).Text,
                    f2i.Source.Type.BasicValueType,
                    f2i.Type.BasicValueType),
                Prec.Atom),
            IntAsFloatCast i2f => new Emitted(
                IntrinsicEmitter.EmitIntAsFloat(
                    Emit(i2f.Source).Text,
                    i2f.Source.Type.BasicValueType,
                    i2f.Type.BasicValueType),
                Prec.Atom),
            AddressSpaceCast cast => EmitAddressSpaceCast(cast),
            ViewCast viewCast => EmitViewCast(viewCast),
            PointerCast ptrCast => EmitPointerCast(ptrCast),
            PointerAsIntCast ptrCast => EmitPointerAsInt(ptrCast),
            IntAsPointerCast intCast => EmitIntAsPointer(intCast),
            GetViewLength viewLen => EmitGetViewLength(viewLen),
            SubView subView => EmitSubView(subView),
            GetField getField => EmitGetField(getField),
            SetField => throw new InvalidOperationException(
                "Field insertions are emitted as statements by the method emitter"),
            StructureValue structure => EmitStructure(structure),
            LoadElementAddress lea => EmitLoadElementAddress(lea),
            LoadFieldAddress lfa => EmitLoadFieldAddress(lfa),
            Predicate predicate => EmitPredicate(predicate),
            // NewView from a Global → resolve to the global's CPURuntimeView.
            // The global is declared as a CPURuntimeView<T> backed by stackalloc
            // in CPUMethodEmitter.EmitGlobalDeclarations().
            NewView nv when nv.Pointer is Global g => EmitGlobalView(nv, g),

            // Basic block values
            PhiValue phi => new Emitted(
                context.GetValueName(phi), Prec.Atom),
            MethodCall call => EmitMethodCall(call),
            Load load => EmitLoad(load),
            Alloca alloca => EmitAlloca(alloca),
            GenericAtomic atomic => EmitAtomicOperation(atomic),
            AtomicCAS cas => EmitAtomicCAS(cas),
            Shuffle shuffle => EmitShuffle(shuffle),
            Broadcast broadcast => EmitBroadcast(broadcast),
            WarpReduce reduce => EmitWarpReduce(reduce),
            WarpScan scan => EmitWarpScan(scan),
            PredicateBarrier barrier => EmitPredicateBarrier(barrier),
            GroupReduce reduce => EmitGroupReduce(reduce),
            GroupScan scan => EmitGroupScan(scan),
            WarpRadixSort => throw new NotSupportedException(
                "WarpRadixSort must be lowered before codegen"),
            GroupRadixSort => throw new NotSupportedException(
                "GroupRadixSort must be lowered before codegen"),
            CustomAtomic => throw new NotSupportedException(
                "CustomAtomic must be lowered before codegen"),

            _ => new Emitted(context.GetValueName(value), Prec.Atom)
        };
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Returns the effective address space of a value by looking through
    /// AddressSpaceCast chains to find the original allocation's address space.
    /// This is needed because the codegen strips cross-address-space casts,
    /// so the emitted expression uses the source's address space.
    /// </summary>
    private static MemoryAddressSpace GetEffectiveAddressSpace(Value value)
    {
        // Walk through cast chains to find the real source
        var current = value;
        while (current is AddressSpaceCast asc)
            current = asc.Source;

        if (current.Type is PointerType ptr)
            return ptr.AddressSpace;
        return MemoryAddressSpace.Generic;
    }

    #endregion

    #region Alloca, UndefinedValue, AddressSpaceCast

    /// <summary>
    /// Emits an alloca expression. For C-like GPU backends, returns a
    /// reference to the storage array emitted by <see cref="EmitAllocaDeclaration"/>.
    /// For CPU backend, returns the variable name (CPU handles allocas
    /// separately via stackalloc/CPURuntimeView).
    /// </summary>
    private Emitted EmitAlloca(Alloca alloca)
    {
        var addrKeyword = context.LanguageConfig.GetAddressSpaceKeyword(
            alloca.AddressSpace);
        // CPU backend has empty address space keywords — use plain name
        if (string.IsNullOrEmpty(addrKeyword))
            return new Emitted(context.GetValueName(alloca), Prec.Atom);

        // GPU backends: point to the storage array
        return new Emitted($"{context.GetValueName(alloca)}_storage", Prec.Atom);
    }

    /// <summary>
    /// Emits the declaration of an alloca as a local array + pointer.
    /// Called from <see cref="MethodEmitter"/> at function scope, so that the
    /// storage is visible wherever the alloca is used.
    /// </summary>
    internal string EmitAllocaDeclaration(Alloca alloca)
    {
        var pointerType = alloca.GetTypeAs<PointerType>();
        var elemTypeName = typeEmitter.GetTypeName(pointerType.ElementType);
        var addrSpace = context.LanguageConfig.GetAddressSpaceKeyword(
            pointerType.AddressSpace);
        var varName = context.GetValueName(alloca);
        var storageName = $"{varName}_storage";

        var sb = new StringBuilder();
        // Emit the storage array
        var storageTypeName = context.LanguageConfig.GetQualifiedTypeName(
            elemTypeName, addrSpace);
        int length = GetAllocaLength(alloca);
        if (pointerType.AddressSpace == MemoryAddressSpace.Local &&
            context.OffsetsLocalArrays)
        {
            // Start the storage one element into a longer zeroed array, which
            // keeps it away from address 0, the null pointer. Without zeroing
            // the unused element, the Metal compiler read the first bytes of
            // the storage through byte pointers as zero. The root cause was not
            // isolated.
            sb.Append($"{storageTypeName} {storageName}_base[{length + 1}] = {{}};");
            sb.Append('\n');
            sb.Append(
                context.LanguageConfig.GetPointerTypeName(elemTypeName, addrSpace));
            sb.Append($" {storageName} = {storageName}_base + 1;");
        }
        else
        {
            sb.Append($"{storageTypeName} {storageName}[{length}];");
        }

        // Emit the pointer variable. Build the pointer type via the
        // language config so backends that don't carry an address-space
        // qualifier on pointer types (CUDA / HIP) skip the keyword for
        // the pointer itself — otherwise the local pointer variable ends
        // up in shared memory and all threads race on a single cell.
        // Metal / OpenCL keep the qualifier (e.g. <c>threadgroup int*</c>)
        // which correctly types the pointee.
        sb.Append('\n');
        var ptrTypeName = context.LanguageConfig.GetPointerTypeName(
            elemTypeName, addrSpace);
        sb.Append($"{ptrTypeName} {varName} = {storageName};");

        return sb.ToString();
    }

    /// <summary>
    /// Emits the statement initializing the storage of an alloca at its
    /// position in the code, or an empty string if it needs none. Local
    /// storage starts zeroed, as .NET locals and arrays do.
    /// </summary>
    /// <param name="alloca">The alloca.</param>
    /// <param name="indexName">The name of a loop counter to zero arrays.</param>
    internal string EmitAllocaInitialization(Alloca alloca, string indexName)
    {
        var pointerType = alloca.GetTypeAs<PointerType>();
        if (pointerType.AddressSpace != MemoryAddressSpace.Local)
            return string.Empty;

        var zero = pointerType.ElementType is StructureType
            ? context.LanguageConfig.FormatDefaultValue(
                typeEmitter.GetTypeName(pointerType.ElementType))
            : "0";
        var storageName = $"{context.GetValueName(alloca)}_storage";
        int length = GetAllocaLength(alloca);
        if (length == 1)
            return $"{storageName}[0] = {zero};";
        return $"for (int {indexName} = 0; {indexName} < {length}; ++{indexName}) " +
            $"{storageName}[{indexName}] = {zero};";
    }

    /// <summary>
    /// Returns the number of elements of the storage of an alloca.
    /// </summary>
    private static int GetAllocaLength(Alloca alloca) =>
        alloca.ArrayLength.HasValue ? alloca.ArrayLength.Value.Int32Value : 1;

    /// <summary>
    /// Emits an undefined value. For struct types, emits a zero-initialized
    /// struct literal. For scalar types, emits <c>0</c>.
    /// </summary>
    private Emitted EmitUndefined(UndefinedValue undef)
    {
        if (undef.Type is StructureType)
        {
            var typeName = typeEmitter.GetTypeName(undef.Type);
            return new Emitted(
                context.LanguageConfig.FormatDefaultValue(typeName), Prec.Atom);
        }
        return new Emitted("0", Prec.Atom);
    }

    /// <summary>
    /// Emits a pointer element type cast (different element type).
    /// Uses the source pointer's address space to avoid cross-address-space
    /// casts when the IR result type uses Generic (device) but the source
    /// is in thread/threadgroup space.
    /// For CPU: transparent pass-through (no pointer casts in C#).
    /// </summary>
    private Emitted EmitPointerCast(PointerCast cast)
    {
        var source = Emit(cast.Source);

        // CPU emits C# (not C); raw pointer casts have no equivalent syntax.
        // Element-type changes are handled via Unsafe.As / view-bitcast paths
        // in CPUExpressionEmitter, so the base emitter passes through.
        if (context.LanguageConfig is CPU.CPULanguageConfiguration)
            return source;

        var addrSpace = GetEffectiveAddressSpace(cast.Source);
        var addrKeyword = context.LanguageConfig.GetAddressSpaceKeyword(addrSpace);

        // Element-type aware cast handling. CUDA returns "" for Global (no
        // address-space keyword on pointers), but a pointer-element-type
        // change still needs a C-cast — e.g. `(long long*)double_ptr` for
        // bit-cast atomics. Skip the cast only when nothing differs.
        var targetPtr = cast.Type as PointerType;
        var sourcePtr = cast.Source.Type as PointerType;
        var elemTypeName = targetPtr is not null
            ? typeEmitter.GetTypeName(targetPtr.ElementType)
            : typeEmitter.GetTypeName(cast.Type);
        var sourceElemTypeName = sourcePtr is not null
            ? typeEmitter.GetTypeName(sourcePtr.ElementType)
            : null;

        var hasAddrSpace = !string.IsNullOrEmpty(addrKeyword);
        var elemDiffers = sourceElemTypeName is null
            || !string.Equals(sourceElemTypeName, elemTypeName, StringComparison.Ordinal);

        // No address-space keyword and same element type: pass through.
        if (!hasAddrSpace && !elemDiffers)
            return source;

        // Build cast type using source address space + target element type.
        // The language decides whether pointer types carry the keyword (CUDA
        // pointer types do not).
        var castType = context.LanguageConfig.GetPointerTypeName(
            elemTypeName,
            addrKeyword);

        return new Emitted(
            $"({castType}){Parenthesize(source, Prec.Unary)}",
            Prec.Unary);
    }

    /// <summary>
    /// Emits an address space cast. For GPU backends with explicit address
    /// spaces, emits a C-style cast when safe. For CPU (no address space
    /// keywords), passes through transparently. For Metal, cross-address-space
    /// casts (e.g. threadgroup→device) are invalid and pass through using
    /// the source expression unchanged.
    /// </summary>
    private Emitted EmitAddressSpaceCast(AddressSpaceCast cast)
    {
        var source = Emit(cast.Source);
        var targetPtr = cast.Type as PointerType;
        if (targetPtr is null)
            return source;

        var targetKeyword = context.LanguageConfig.GetAddressSpaceKeyword(
            targetPtr.AddressSpace);
        if (string.IsNullOrEmpty(targetKeyword))
            return source; // CPU: transparent pass-through

        // Check source address space — if different from target, the cast
        // would be between mismatching address spaces (rejected by Metal).
        // Pass through instead and let the pointer be used in its original space.
        var sourcePtr = cast.Source.Type as PointerType;
        if (sourcePtr is not null)
        {
            var sourceKeyword = context.LanguageConfig.GetAddressSpaceKeyword(
                sourcePtr.AddressSpace);
            if (sourceKeyword != targetKeyword)
                return source; // Cross-address-space: pass through
        }

        var targetTypeName = typeEmitter.GetTypeName(cast.Type);
        return new Emitted(
            $"({targetTypeName}){Parenthesize(source, Prec.Unary)}",
            Prec.Unary);
    }

    /// <summary>
    /// Emits a view cast (element type reinterpretation).
    /// For the CPU backend, <c>CPURuntimeView&lt;A&gt;.Cast&lt;B&gt;()</c>
    /// reinterprets the pointer and rescales the length by
    /// <c>sizeof(A) / sizeof(B)</c>.
    /// GPU backends treat this as a transparent pointer-type change.
    /// </summary>
    private Emitted EmitViewCast(ViewCast viewCast)
    {
        var source = Emit(viewCast.Source);
        var typeEmitter = new TypeEmitter(context);
        var sourceViewType = (ViewType)viewCast.Source.Type;
        var targetViewType = (ViewType)viewCast.Type;

        // GPU backends: view cast is transparent (same pointer, different type)
        if (context.LanguageConfig is not CPU.CPULanguageConfiguration)
            return source;

        // CPU backend: CPURuntimeView<A>.Cast<B>() (a plain BitCast would keep
        // the element count of the source view)
        var sourceElem = typeEmitter.GetTypeName(sourceViewType.ElementType);
        var targetElem = typeEmitter.GetTypeName(targetViewType.ElementType);
        if (sourceElem == targetElem)
            return source;

        var target = Parenthesize(source, Prec.Postfix);
        return new Emitted($"{target}.Cast<{targetElem}>()", Prec.Postfix);
    }

    #endregion

    #region Globals

    /// <summary>
    /// Emits the address of a global.
    /// </summary>
    private Emitted EmitGlobal(Global global)
    {
        var name = context.GetValueName(global);
        return context.LanguageConfig.FormatGlobalAddress(global, name) is string text
            ? new Emitted(text, Prec.Unary)
            : new Emitted(name, Prec.Atom);
    }

    #endregion

    #region Primitive Values

    /// <summary>
    /// Emits a primitive constant value (bool, int, float, etc.).
    /// </summary>
    /// <remarks>
    /// Literals never depend on the current culture, whose negative sign may be
    /// the Unicode minus sign U+2212 (e.g. sv-SE) that no native compiler reads.
    /// </remarks>
    private Emitted EmitPrimitive(PrimitiveValue primitive) =>
        new(FormatPrimitive(primitive.Box), Prec.Atom);

    /// <summary>
    /// Formats a primitive constant (bool, int, float, etc.) as a literal of the
    /// target language, which is also used for the contents of read-only tables.
    /// </summary>
    /// <param name="primitive">The constant.</param>
    public string FormatPrimitive(in PrimitiveValueBox primitive)
    {
        if (context.LanguageConfig.FormatPrimitive(primitive) is string formatted)
            return formatted;
        return primitive.BasicValueType switch
        {
            BasicValueType.Int1 => primitive.Int1Value ? "true" : "false",
            BasicValueType.Int8 =>
                primitive.Int8Value.ToString(CultureInfo.InvariantCulture),
            BasicValueType.Int16 =>
                primitive.Int16Value.ToString(CultureInfo.InvariantCulture),
            // The minimum values have no literal in C: the magnitude does not
            // fit the signed type, so the literal would be promoted to a
            // wider type (or be ill-formed) before the negation.
            BasicValueType.Int32 when primitive.Int32Value == int.MinValue =>
                "(-2147483647 - 1)",
            BasicValueType.Int32 =>
                primitive.Int32Value.ToString(CultureInfo.InvariantCulture),
            BasicValueType.Int64 when primitive.Int64Value == long.MinValue =>
                "(-9223372036854775807L - 1)",
            BasicValueType.Int64 =>
                primitive.Int64Value.ToString(CultureInfo.InvariantCulture) + "L",
            BasicValueType.Float16 =>
                IntrinsicEmitter.EmitHalfConstant(
                    BitConverter.HalfToUInt16Bits(primitive.Float16Value)),
            BasicValueType.Float32 => FormatFloat(primitive.Float32Value),
            BasicValueType.Float64 => FormatFloat(primitive.Float64Value),
            _ => "0"
        };
    }

    /// <summary>
    /// Formats a float constant, handling NaN and infinity special cases. The
    /// NaN and infinity macros are float constants and take no suffix.
    /// </summary>
    private static string FormatFloat(float value)
    {
        if (float.IsNaN(value)) return "NAN";
        if (float.IsPositiveInfinity(value)) return "INFINITY";
        if (float.IsNegativeInfinity(value)) return "-INFINITY";
        return EnsureFloatLiteral(
            value.ToString("R", CultureInfo.InvariantCulture)) + "f";
    }

    /// <summary>
    /// Formats a double constant, handling NaN and infinity special cases.
    /// </summary>
    private static string FormatFloat(double value)
    {
        if (double.IsNaN(value)) return "NAN";
        if (double.IsPositiveInfinity(value)) return "INFINITY";
        if (double.IsNegativeInfinity(value)) return "-INFINITY";
        return EnsureFloatLiteral(value.ToString("R", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// C-family float literals require a decimal point or an exponent;
    /// round-trip formatting drops both for whole numbers (e.g. "1"), and a
    /// bare "1f" is not a valid literal.
    /// </summary>
    private static string EnsureFloatLiteral(string text) =>
        text.AsSpan().IndexOfAny('.', 'E', 'e') >= 0 ? text : text + ".0";

    #endregion

    #region Binary Arithmetic

    /// <summary>
    /// Emits a binary arithmetic operation as an infix operator or intrinsic call.
    /// </summary>
    private Emitted EmitBinaryArithmetic(BinaryArithmeticValue binary)
    {
        var left = Emit(binary.Left);
        var right = Emit(binary.Right);

        // Signed 8-bit and 16-bit constants are typed (see TypeSmallConstant)
        if (binary.Kind is BinaryArithmeticKind.Min or BinaryArithmeticKind.Max)
        {
            var type = binary.ArithmeticBasicValueType;
            left = TypeSmallConstant(binary.Left, left, type);
            right = TypeSmallConstant(binary.Right, right, type);
        }

        // Half divisions by constants are correctly rounded unless a fast math
        // mode is requested; the rounding of divisions is independent of the
        // fusion of multiplications and additions
        if (binary.Kind == BinaryArithmeticKind.Div &&
            binary.ArithmeticBasicValueType == ArithmeticBasicValueType.Float16 &&
            binary.Right is PrimitiveValue divisor &&
            context.Module.MathMode == MathMode.Default &&
            IntrinsicEmitter.EmitPreciseHalfDivision(
                left.Text,
                divisor.Float16Value) is string division)
        {
            return new Emitted(division, Prec.Postfix);
        }

        // Half operations other than the basic arithmetic are evaluated in
        // single precision (see WidenHalf)
        if (binary.ArithmeticBasicValueType == ArithmeticBasicValueType.Float16 &&
            binary.Kind is not (BinaryArithmeticKind.Add or BinaryArithmeticKind.Sub
                or BinaryArithmeticKind.Mul or BinaryArithmeticKind.Div))
        {
            return NarrowToHalf(EmitBinaryArithmetic(
                binary.Kind,
                WidenHalf(left),
                WidenHalf(right),
                ArithmeticBasicValueType.Float32,
                isUnsigned: false));
        }

        // Signed additions that must wrap around are computed on the unsigned type,
        // as the overflow of signed integers is undefined in C-family languages
        if (binary.IsWrapping &&
            binary.Kind == BinaryArithmeticKind.Add &&
            binary.ArithmeticBasicValueType is
                ArithmeticBasicValueType.Int32 or ArithmeticBasicValueType.Int64 &&
            context.LanguageConfig is not CPU.CPULanguageConfiguration)
        {
            var signedType = binary.ArithmeticBasicValueType;
            var unsignedType = binary.BasicValueType.GetArithmeticBasicValueType(true);
            var sum = EmitBinaryArithmetic(
                binary.Kind,
                EmitUnsignedCast(left, unsignedType),
                EmitUnsignedCast(right, unsignedType),
                unsignedType,
                isUnsigned: true);
            return EmitUnsignedCast(sum, signedType);
        }

        // Integer arithmetic that may overflow wraps around in the unsigned
        // type if requested; the shift amount keeps its type
        if (binary.Kind is BinaryArithmeticKind.Add or BinaryArithmeticKind.Sub
                or BinaryArithmeticKind.Mul or BinaryArithmeticKind.Shl &&
            GetWrappingType(binary.BasicValueType) is { } wrappingType)
        {
            return EmitWrappedResult(
                EmitBinaryArithmetic(
                    binary.Kind,
                    EmitUnsignedCast(left, wrappingType),
                    binary.Kind == BinaryArithmeticKind.Shl
                        ? right
                        : EmitUnsignedCast(right, wrappingType),
                    wrappingType,
                    isUnsigned: true),
                binary.Type);
        }

        // Signed divisions and remainders of the minimum value by -1 overflow,
        // which wraps around if requested, unless the divisor is a constant
        // other than -1
        if (binary.Kind is BinaryArithmeticKind.Div or BinaryArithmeticKind.Rem &&
            !binary.IsUnsigned &&
            binary.ArithmeticBasicValueType is ArithmeticBasicValueType.Int32 or
                ArithmeticBasicValueType.Int64 &&
            WrapsSignedDivisions &&
            !IsConstantOtherThanMinusOne(binary.Right))
        {
            return new Emitted(
                context.LanguageConfig.FormatSignedDivision(
                    context,
                    binary.Kind == BinaryArithmeticKind.Rem,
                    left.Text,
                    right.Text,
                    binary.ArithmeticBasicValueType),
                Prec.Postfix);
        }

        return EmitBinaryArithmetic(
            binary.Kind,
            left,
            right,
            binary.ArithmeticBasicValueType,
            binary.IsUnsigned);
    }

    /// <summary>
    /// Returns true if signed divisions and remainders of the minimum values by
    /// -1 wrap around, as requested by <see cref="SignedOverflowMode.Wrap"/>,
    /// which C# does not, as it throws, and the C-family languages leave
    /// undefined.
    /// </summary>
    private bool WrapsSignedDivisions =>
        context.Module.SignedOverflowMode == SignedOverflowMode.Wrap &&
        !context.LanguageConfig.HasDotNetIntegerSemantics;

    /// <summary>
    /// Casts a signed 8-bit or 16-bit constant operand of an intrinsic call to
    /// its type.
    /// </summary>
    /// <remarks>
    /// Integer literals have type int, and the min/max functions of Metal and
    /// OpenCL C are overloaded for char and short as well as for int: a call
    /// with a char or short variable and an int literal matches both, so the
    /// call is ambiguous and the kernel does not compile. All other operands of
    /// these types are variables or casts that already have their type, and
    /// unsigned operands are cast to their unsigned types by the intrinsic
    /// emitters.
    /// </remarks>
    private Emitted TypeSmallConstant(
        Value value,
        Emitted operand,
        ArithmeticBasicValueType type) =>
        value is PrimitiveValue &&
        type is (ArithmeticBasicValueType.Int8 or ArithmeticBasicValueType.Int16)
            ? new Emitted(
                $"({typeEmitter.GetTypeName(type)}){Parenthesize(operand, Prec.Unary)}",
                Prec.Unary)
            : operand;

    /// <summary>
    /// Returns true if the value is an integer constant other than -1.
    /// </summary>
    private static bool IsConstantOtherThanMinusOne(Value value) =>
        value is PrimitiveValue constant &&
        (constant.BasicValueType == BasicValueType.Int32
            ? constant.Int32Value
            : constant.Int64Value) != -1;

    /// <summary>
    /// Emits a binary arithmetic operation on the given operands.
    /// </summary>
    private Emitted EmitBinaryArithmetic(
        BinaryArithmeticKind kind,
        Emitted left,
        Emitted right,
        ArithmeticBasicValueType basicType,
        bool isUnsigned)
    {
        // Intrinsic function calls (Min, Max, Pow, Atan2)
        if (IsBinaryIntrinsic(kind))
            return EmitBinaryIntrinsicCall(kind, left, right, basicType);

        // Floating-point remainder maps to fmod on C-family languages
        if (kind == BinaryArithmeticKind.Rem &&
            basicType is ArithmeticBasicValueType.Float32 or
                ArithmeticBasicValueType.Float64 &&
            IntrinsicEmitter.EmitFloatRem(
                left.Text,
                right.Text,
                basicType) is string rem)
        {
            return new Emitted(rem, Prec.Postfix);
        }

        // Simple operators (+, -, *, /, etc.)
        var simpleOp = GetBinaryOperator(kind);
        if (simpleOp is not null)
        {
            // For sign-sensitive operators (>>, /, %), cast operands to the
            // correct unsigned type when the operation is flagged unsigned
            if (isUnsigned && IsSignSensitiveOperator(kind))
            {
                left = EmitUnsignedCast(left, basicType);
                right = EmitUnsignedCast(right, basicType);
            }

            var prec = GetOperatorPrecedence(simpleOp);
            var l = Parenthesize(left, prec);
            var r = Parenthesize(right, prec, isRightChild: true);
            return new Emitted($"{l} {simpleOp} {r}", prec);
        }

        // Special cases
        return EmitNonIntrinsicBinaryOp(kind, left, right, basicType);
    }

    /// <summary>
    /// Returns true if the binary operation maps to a language intrinsic function call.
    /// </summary>
    private static bool IsBinaryIntrinsic(BinaryArithmeticKind kind) => kind switch
    {
        BinaryArithmeticKind.Min => true,
        BinaryArithmeticKind.Max => true,
        BinaryArithmeticKind.Pow => true,
        BinaryArithmeticKind.Atan2 => true,
        _ => false
    };

    /// <summary>
    /// Returns true if the given float minimum or maximum must propagate NaN
    /// explicitly. The min and max functions of C-family languages return the other
    /// operand if one is NaN, while those of .NET, which the CPU backend uses
    /// directly, return NaN.
    /// </summary>
    private static bool IsNaNPropagatingMinMax(
        BinaryArithmeticKind kind,
        ArithmeticBasicValueType basicType,
        LanguageConfiguration languageConfig) =>
        kind is BinaryArithmeticKind.Min or BinaryArithmeticKind.Max &&
        basicType is ArithmeticBasicValueType.Float16 or
            ArithmeticBasicValueType.Float32 or
            ArithmeticBasicValueType.Float64 &&
        languageConfig is not CPU.CPULanguageConfiguration;

    /// <summary>
    /// Returns true if the language emits NaN-propagating float minimums and
    /// maximums as calls of the helper functions of its prelude, which name each
    /// operand once. Metal does: its compiler of macOS 26 (metalfe-32023.883)
    /// miscompiles large half-precision kernels that hold the operands of the
    /// repeated texts in variables.
    /// </summary>
    private static bool UsesMinMaxHelpers(LanguageConfiguration languageConfig) =>
        languageConfig is Metal.MetalLanguageConfiguration;

    /// <summary>
    /// Returns true if the text emitted for the given value repeats the texts of its
    /// operands: the explicit NaN propagation of a float minimum or maximum emits
    /// each operand several times. The operands then need variables, as nested
    /// operations would otherwise grow the source exponentially with their depth.
    /// </summary>
    public static bool RepeatsOperands(
        Value value,
        LanguageConfiguration languageConfig) =>
        !UsesMinMaxHelpers(languageConfig) &&
        value is BinaryArithmeticValue binary &&
        IsNaNPropagatingMinMax(
            binary.Kind,
            binary.ArithmeticBasicValueType,
            languageConfig);

    /// <summary>
    /// Emits a binary intrinsic as a function call (e.g., min, max, pow, atan2).
    /// </summary>
    private Emitted EmitBinaryIntrinsicCall(
        BinaryArithmeticKind kind,
        Emitted left,
        Emitted right,
        ArithmeticBasicValueType basicType)
    {
        var text = kind switch
        {
            BinaryArithmeticKind.Min =>
                IntrinsicEmitter.EmitMin(left.Text, right.Text, basicType),
            BinaryArithmeticKind.Max =>
                IntrinsicEmitter.EmitMax(left.Text, right.Text, basicType),
            _ => null
        };
        if (text is not null)
        {
            // .NET's float min/max return NaN if either operand is NaN, while
            // C's fmin/fmax return the other operand. CPU uses .NET directly.
            // The operands appear several times in the text; the variable
            // allocator gives them variables (see RepeatsOperands).
            if (IsNaNPropagatingMinMax(kind, basicType, context.LanguageConfig) &&
                UsesMinMaxHelpers(context.LanguageConfig))
            {
                var helper = kind == BinaryArithmeticKind.Min
                    ? "ilgpu_min_nan"
                    : "ilgpu_max_nan";
                text = $"{helper}({ClassifyOperand(left, basicType)}, " +
                    $"{ClassifyOperand(right, basicType)})";
            }
            else if (IsNaNPropagatingMinMax(kind, basicType, context.LanguageConfig))
            {
                // .NET orders -0 below +0. Operands that compare equal are the
                // same value or zeros of opposite signs, of which max returns
                // the positive and min the negative one.
                if (!IntrinsicEmitter.MinMaxOrdersSignedZeros)
                {
                    var isMax = kind == BinaryArithmeticKind.Max;
                    var first = Parenthesize(left, Prec.Ternary);
                    var second = Parenthesize(right, Prec.Ternary, isRightChild: true);
                    text = $"{Parenthesize(left, Prec.Equality)} == " +
                        $"{Parenthesize(right, Prec.Equality, isRightChild: true)} " +
                        $"? (signbit({ClassifyOperand(left, basicType)}) " +
                        $"? {(isMax ? second : first)} : {(isMax ? first : second)}) " +
                        $": {text}";
                }
                text = $"(isnan({ClassifyOperand(left, basicType)}) || " +
                    $"isnan({ClassifyOperand(right, basicType)}) " +
                    $"? {Parenthesize(left, Prec.Additive)} + " +
                    $"{Parenthesize(right, Prec.Additive, isRightChild: true)} " +
                    $": {text})";
            }
            return new Emitted(text, Prec.Postfix);
        }

        text = kind switch
        {
            BinaryArithmeticKind.Pow =>
                IntrinsicEmitter.EmitPow(left.Text, right.Text, basicType),
            BinaryArithmeticKind.Atan2 =>
                IntrinsicEmitter.EmitAtan2(left.Text, right.Text, basicType),
            _ => $"/* Unknown binary intrinsic: {kind} */"
        };
        return new Emitted(text, Prec.Postfix);
    }

    /// <summary>
    /// Returns the infix operator string for a binary arithmetic kind, or null if not
    /// a simple operator.
    /// </summary>
    private static string? GetBinaryOperator(BinaryArithmeticKind kind) => kind switch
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

    /// <summary>
    /// Returns true for operators whose behavior differs between signed and unsigned.
    /// </summary>
    private static bool IsSignSensitiveOperator(BinaryArithmeticKind kind) => kind switch
    {
        BinaryArithmeticKind.Shr => true,  // Arithmetic vs logical shift
        BinaryArithmeticKind.Div => true,  // Signed vs unsigned division
        BinaryArithmeticKind.Rem => true,  // Signed vs unsigned remainder
        _ => false
    };

    /// <summary>
    /// Wraps an expression with a cast to the unsigned type.
    /// </summary>
    private Emitted EmitUnsignedCast(Emitted operand, ArithmeticBasicValueType type)
    {
        var typeName = typeEmitter.GetTypeName(type);
        var inner = Parenthesize(operand, Prec.Unary);
        return new Emitted($"({typeName}){inner}", Prec.Unary);
    }

    /// <summary>
    /// Returns the unsigned type in which integer additions, subtractions,
    /// multiplications, negations and left shifts of the given type are
    /// computed to wrap around, or null to emit them in their own type. Signed
    /// overflow is undefined in the C-family languages, and unsigned values are
    /// stored in signed variables. Types smaller than 32 bits are computed in 32
    /// bits, as they are promoted to int otherwise.
    /// </summary>
    private ArithmeticBasicValueType? GetWrappingType(BasicValueType type) =>
        context.Module.SignedOverflowMode == SignedOverflowMode.Wrap &&
        context.LanguageConfig.WrapsSignedArithmeticThroughUnsignedTypes
            ? type switch
            {
                // The frontend promotes 8-bit and 16-bit operands to 32 bits like C#
                // does, so kernels written in C# reach the Int32 case only; the
                // 8-bit and 16-bit cases are defensive, for values of these types
                // that other IR producers create
                BasicValueType.Int8 or BasicValueType.Int16 or BasicValueType.Int32 =>
                    ArithmeticBasicValueType.UInt32,
                BasicValueType.Int64 => ArithmeticBasicValueType.UInt64,
                _ => null
            }
            : null;

    /// <summary>
    /// Converts the result of an operation computed in the unsigned wrapping
    /// type (see <see cref="GetWrappingType"/>) back to the given type.
    /// </summary>
    private Emitted EmitWrappedResult(Emitted value, TypeValue type)
    {
        var typeName = typeEmitter.GetTypeName(type);
        var inner = Parenthesize(value, Prec.Unary);
        return new Emitted($"({typeName}){inner}", Prec.Unary);
    }

    /// <summary>
    /// Returns the precedence level for a given operator string.
    /// </summary>
    private static int GetOperatorPrecedence(string op) => op switch
    {
        "*" or "/" or "%" => Prec.Multiplicative,
        "+" or "-" => Prec.Additive,
        "<<" or ">>" => Prec.Shift,
        "<" or "<=" or ">" or ">=" => Prec.Relational,
        "==" or "!=" => Prec.Equality,
        "&" => Prec.BitwiseAnd,
        "^" => Prec.BitwiseXor,
        "|" => Prec.BitwiseOr,
        "&&" => Prec.LogicalAnd,
        "||" => Prec.LogicalOr,
        "=" => Prec.Assignment,
        _ => 0
    };

    /// <summary>
    /// Emits binary operations that are neither simple operators nor intrinsics
    /// (e.g., IEEERemainder, CopySign, BinaryLog).
    /// </summary>
    private Emitted EmitNonIntrinsicBinaryOp(
        BinaryArithmeticKind kind,
        Emitted left,
        Emitted right,
        ArithmeticBasicValueType basicType)
    {
        if (kind == BinaryArithmeticKind.IEEERemainder)
        {
            return new Emitted(
                IntrinsicEmitter.EmitIEEERemainder(left.Text, right.Text, basicType),
                Prec.Postfix);
        }

        // Direct function calls (copysign)
        var operation = kind switch
        {
            BinaryArithmeticKind.CopySign => "copysign",
            _ => null
        };

        if (operation is not null)
            return new Emitted($"{operation}({left.Text}, {right.Text})", Prec.Postfix);

        // BinaryLog: log(left) / log(right), except that .NET returns NaN for
        // a base of 1, and for a base of 0 or +infinity unless the value is 1,
        // where the quotient would be an infinity or a zero
        // (the comparisons with 1, 0 and INFINITY are only reliable while the
        // native compiler does not assume finite values, so a fast math mode
        // may drop them)
        if (kind == BinaryArithmeticKind.BinaryLog)
        {
            var logLeft = new Emitted($"log({left.Text})", Prec.Postfix);
            var logRight = new Emitted($"log({right.Text})", Prec.Postfix);
            var l = Parenthesize(logLeft, Prec.Multiplicative);
            var r = Parenthesize(logRight, Prec.Multiplicative, isRightChild: true);
            var value = Parenthesize(left, Prec.Relational);
            var newBase = Parenthesize(right, Prec.Relational);
            return new Emitted(
                $"({newBase} == 1.0f || ({value} != 1.0f && " +
                $"({newBase} == 0.0f || {newBase} == INFINITY)) ? NAN : {l} / {r})",
                Prec.Postfix);
        }

        return new Emitted($"/* Unknown binary op: {kind} */", Prec.Atom);
    }

    #endregion

    #region Unary Arithmetic

    /// <summary>
    /// Emits a unary arithmetic operation as a prefix operator or intrinsic call.
    /// </summary>
    private Emitted EmitUnaryArithmetic(UnaryArithmeticValue unary)
    {
        var operand = Emit(unary.Value);

        // Boolean negation: `~` on a bool promotes to int and yields a
        // non-zero value for both true and false (e.g. ~true == -2), so a
        // logical Not on i1 must be emitted as `!`.
        if (unary.Kind == UnaryArithmeticKind.Not &&
            unary.BasicValueType == BasicValueType.Int1)
        {
            var negated = Parenthesize(operand, Prec.Unary);
            return new Emitted($"!{negated}", Prec.Unary);
        }

        // Integer negations wrap around in the unsigned type if requested
        if (unary.Kind == UnaryArithmeticKind.Neg &&
            GetWrappingType(unary.BasicValueType) is { } wrappingType)
        {
            var unsignedOperand = EmitUnsignedCast(operand, wrappingType);
            return EmitWrappedResult(
                new Emitted($"-{Parenthesize(unsignedOperand, Prec.Unary)}", Prec.Unary),
                unary.Type);
        }

        // Simple operators (-, ~)
        var simpleOp = GetUnaryOperator(unary.Kind);
        if (simpleOp is not null)
        {
            var inner = Parenthesize(operand, Prec.Unary);
            // A minus sign in front of a negation or a negative literal would
            // form the decrement operator `--`, which decrements a variable
            // operand instead of negating it twice.
            if (simpleOp == "-" && inner.StartsWith('-'))
                inner = $"({inner})";
            return new Emitted($"{simpleOp}{inner}", Prec.Unary);
        }

        if (unary.ArithmeticBasicValueType == ArithmeticBasicValueType.Float16)
        {
            var result = EmitUnaryArithmetic(
                unary.Kind,
                WidenHalf(operand),
                ArithmeticBasicValueType.Float32);
            return unary.BasicValueType == BasicValueType.Float16
                ? NarrowToHalf(result)
                : result;
        }

        return EmitUnaryArithmetic(
            unary.Kind,
            operand,
            unary.ArithmeticBasicValueType);
    }

    /// <summary>
    /// Emits a unary arithmetic operation that is not a simple operator.
    /// </summary>
    private Emitted EmitUnaryArithmetic(
        UnaryArithmeticKind kind,
        Emitted operand,
        ArithmeticBasicValueType basicType) =>
        // Intrinsic function calls (Sin, Cos, Sqrt, etc.) or non-intrinsic
        // special cases
        IsUnaryIntrinsic(kind)
            ? EmitUnaryIntrinsicCall(kind, operand, basicType)
            : EmitNonIntrinsicUnaryOp(kind, operand, basicType);

    /// <summary>
    /// Widens a half operand to single precision. Half operations other than
    /// negation and the four basic arithmetic operations are evaluated in
    /// single precision and rounded back to half precision, which is exact
    /// for the operands and matches how <see cref="Half"/> implements them.
    /// </summary>
    private static Emitted WidenHalf(Emitted operand) =>
        new($"(float){Parenthesize(operand, Prec.Unary)}", Prec.Unary);

    /// <summary>
    /// Rounds a single-precision result of a widened half operation back to
    /// half precision.
    /// </summary>
    private Emitted NarrowToHalf(Emitted value) =>
        new(
            $"({typeEmitter.GetTypeName(ArithmeticBasicValueType.Float16)})" +
            Parenthesize(value, Prec.Unary),
            Prec.Unary);

    /// <summary>
    /// Returns the prefix operator string for a unary arithmetic kind, or null if not
    /// a simple operator.
    /// </summary>
    private static string? GetUnaryOperator(UnaryArithmeticKind kind) => kind switch
    {
        UnaryArithmeticKind.Neg => "-",
        UnaryArithmeticKind.Not => "~",
        _ => null
    };

    /// <summary>
    /// Returns true if the unary operation maps to a language intrinsic function call.
    /// </summary>
    private static bool IsUnaryIntrinsic(UnaryArithmeticKind kind) => kind switch
    {
        UnaryArithmeticKind.Sin => true,
        UnaryArithmeticKind.Cos => true,
        UnaryArithmeticKind.Tan => true,
        UnaryArithmeticKind.Asin => true,
        UnaryArithmeticKind.Acos => true,
        UnaryArithmeticKind.Atan => true,
        UnaryArithmeticKind.Sqrt => true,
        UnaryArithmeticKind.Rsqrt => true,
        UnaryArithmeticKind.Exp => true,
        UnaryArithmeticKind.Exp2 => true,
        UnaryArithmeticKind.Log => true,
        UnaryArithmeticKind.Log2 => true,
        UnaryArithmeticKind.Log10 => true,
        UnaryArithmeticKind.Abs => true,
        UnaryArithmeticKind.Floor => true,
        UnaryArithmeticKind.Ceiling => true,
        UnaryArithmeticKind.Truncate => true,
        UnaryArithmeticKind.RoundToEven => true,
        UnaryArithmeticKind.RoundAwayFromZero => true,
        UnaryArithmeticKind.Cbrt => true,
        _ => false
    };

    /// <summary>
    /// Emits a unary intrinsic as a function call (e.g., sin, cos, sqrt, abs).
    /// </summary>
    private Emitted EmitUnaryIntrinsicCall(
        UnaryArithmeticKind kind,
        Emitted operand,
        ArithmeticBasicValueType basicType)
    {
        var arg = operand.Text;
        var text = kind switch
        {
            UnaryArithmeticKind.Sin => IntrinsicEmitter.EmitSin(arg, basicType),
            UnaryArithmeticKind.Cos => IntrinsicEmitter.EmitCos(arg, basicType),
            UnaryArithmeticKind.Tan => IntrinsicEmitter.EmitTan(arg, basicType),
            UnaryArithmeticKind.Asin => IntrinsicEmitter.EmitAsin(arg, basicType),
            UnaryArithmeticKind.Acos => IntrinsicEmitter.EmitAcos(arg, basicType),
            UnaryArithmeticKind.Atan => IntrinsicEmitter.EmitAtan(arg, basicType),
            UnaryArithmeticKind.Sqrt => IntrinsicEmitter.EmitSqrt(arg, basicType),
            UnaryArithmeticKind.Rsqrt => IntrinsicEmitter.EmitRsqrt(arg, basicType),
            UnaryArithmeticKind.Exp => IntrinsicEmitter.EmitExp(arg, basicType),
            UnaryArithmeticKind.Exp2 => IntrinsicEmitter.EmitExp2(arg, basicType),
            UnaryArithmeticKind.Log => IntrinsicEmitter.EmitLog(arg, basicType),
            UnaryArithmeticKind.Log2 => IntrinsicEmitter.EmitLog2(arg, basicType),
            UnaryArithmeticKind.Log10 => IntrinsicEmitter.EmitLog10(arg, basicType),
            UnaryArithmeticKind.Abs => IntrinsicEmitter.EmitAbs(arg, basicType),
            UnaryArithmeticKind.Floor => IntrinsicEmitter.EmitFloor(arg, basicType),
            UnaryArithmeticKind.Ceiling => IntrinsicEmitter.EmitCeil(arg, basicType),
            UnaryArithmeticKind.Truncate =>
                IntrinsicEmitter.EmitTruncate(arg, basicType),
            UnaryArithmeticKind.RoundToEven =>
                IntrinsicEmitter.EmitRoundToEven(arg, basicType),
            UnaryArithmeticKind.RoundAwayFromZero =>
                IntrinsicEmitter.EmitRoundAwayFromZero(arg, basicType),
            UnaryArithmeticKind.Cbrt => IntrinsicEmitter.EmitCbrt(arg, basicType),
            _ => $"/* Unknown unary intrinsic: {kind} */"
        };
        return new Emitted(text, Prec.Postfix);
    }

    /// <summary>
    /// Emits unary operations that are neither simple operators nor standard intrinsics
    /// (e.g., reciprocal, hyperbolic functions, bit-counting operations).
    /// </summary>
    private Emitted EmitNonIntrinsicUnaryOp(
        UnaryArithmeticKind kind,
        Emitted operand,
        ArithmeticBasicValueType basicType)
    {
        // Reciprocal: 1.0(f) / x
        if (kind == UnaryArithmeticKind.Rcp)
        {
            var one = basicType switch
            {
                ArithmeticBasicValueType.Float64 => "1.0",
                ArithmeticBasicValueType.Float32 => "1.0f",
                _ => IntrinsicEmitter.EmitHalfConstant(
                    BitConverter.HalfToUInt16Bits(Half.One))
            };
            var oneEmitted = new Emitted(one, Prec.Atom);
            var l = Parenthesize(oneEmitted, Prec.Multiplicative);
            var r = Parenthesize(operand, Prec.Multiplicative, isRightChild: true);
            return new Emitted($"{l} / {r}", Prec.Multiplicative);
        }

        // Bit counting: the intrinsic names and 64-bit variants differ per
        // language.
        var bitArg = Parenthesize(operand, Prec.Unary);
        var bitCount = kind switch
        {
            UnaryArithmeticKind.PopC =>
                IntrinsicEmitter.EmitPopCount(bitArg, basicType),
            UnaryArithmeticKind.CLZ =>
                IntrinsicEmitter.EmitLeadingZeroCount(bitArg, basicType),
            UnaryArithmeticKind.CTZ =>
                IntrinsicEmitter.EmitTrailingZeroCount(bitArg, basicType),
            _ => null
        };
        if (bitCount is not null)
            return new Emitted(bitCount, Prec.Postfix);

        // Function-call-style operations
        var operation = kind switch
        {
            UnaryArithmeticKind.Sinh => "sinh",
            UnaryArithmeticKind.Cosh => "cosh",
            UnaryArithmeticKind.Tanh => "tanh",
            UnaryArithmeticKind.Asinh => "asinh",
            UnaryArithmeticKind.Acosh => "acosh",
            UnaryArithmeticKind.Atanh => "atanh",
            UnaryArithmeticKind.IsNaN => "isnan",
            UnaryArithmeticKind.IsInf => "isinf",
            UnaryArithmeticKind.IsFin => "isfinite",
            _ => null
        };

        if (operation is not null)
        {
            var argument = kind is UnaryArithmeticKind.IsNaN
                or UnaryArithmeticKind.IsInf or UnaryArithmeticKind.IsFin
                ? ClassifyOperand(operand, basicType)
                : operand.Text;
            return new Emitted($"{operation}({argument})", Prec.Postfix);
        }

        return new Emitted($"/* Unknown unary op: {kind} */", Prec.Atom);
    }

    /// <summary>
    /// Returns the argument of a floating-point classification function. Half
    /// operands are widened to float, which is exact: the C++ half types
    /// convert implicitly to several floating-point types, which makes
    /// <c>isnan</c> and friends ambiguous for them under nvcc.
    /// </summary>
    private static string ClassifyOperand(
        Emitted operand,
        ArithmeticBasicValueType basicType) =>
        basicType == ArithmeticBasicValueType.Float16
            ? $"(float){Parenthesize(operand, Prec.Unary)}"
            : operand.Text;

    #endregion

    #region Ternary Arithmetic

    /// <summary>
    /// Emits a ternary arithmetic operation (e.g., multiply-add / FMA).
    /// </summary>
    private Emitted EmitTernaryArithmetic(TernaryArithmeticValue ternary)
    {
        var first = Emit(ternary.First);
        var second = Emit(ternary.Second);
        var third = Emit(ternary.Third);

        if (ternary.Kind == TernaryArithmeticKind.MultiplyAdd)
        {
            if (ternary.ArithmeticBasicValueType == ArithmeticBasicValueType.Float16)
            {
                var widened = IntrinsicEmitter.EmitMultiplyAdd(
                    WidenHalf(first).Text,
                    WidenHalf(second).Text,
                    WidenHalf(third).Text,
                    ArithmeticBasicValueType.Float32);
                return NarrowToHalf(new Emitted(widened, Prec.Postfix));
            }

            var text = IntrinsicEmitter.EmitMultiplyAdd(
                first.Text, second.Text, third.Text,
                ternary.ArithmeticBasicValueType);
            return new Emitted(text, Prec.Postfix);
        }

        return new Emitted($"/* Unknown ternary op: {ternary.Kind} */", Prec.Atom);
    }

    #endregion

    #region Comparison

    /// <summary>
    /// Emits a comparison operation with proper unsigned casting when needed.
    /// </summary>
    private Emitted EmitCompare(CompareValue compare)
    {
        var left = Emit(compare.Left);
        var right = Emit(compare.Right);

        if (compare.Left.BasicValueType.IsFloat())
        {
            // Use the half comparison functions where the half operators of
            // the language are not the IEEE comparisons
            if (compare.Left.BasicValueType == BasicValueType.Float16 &&
                IntrinsicEmitter.EmitHalfCompare(
                    compare.Kind,
                    compare.IsUnsignedOrUnordered,
                    left.Text,
                    right.Text) is string halfCompare)
            {
                return new Emitted(halfCompare, Prec.Postfix);
            }
            return EmitFloatCompare(compare, left, right);
        }

        var op = GetCompareOperator(compare.Kind);
        var prec = GetOperatorPrecedence(op);

        // For unsigned/unordered comparisons with ordering operators,
        // cast operands to the unsigned type so <, >, <=, >= work correctly
        if (compare.IsUnsignedOrUnordered && IsOrderingCompare(compare.Kind))
        {
            left = EmitUnsignedCast(left, compare.CompareType);
            right = EmitUnsignedCast(right, compare.CompareType);
        }

        var l = Parenthesize(left, prec);
        var r = Parenthesize(right, prec, isRightChild: true);
        return new Emitted($"{l} {op} {r}", prec);
    }

    /// <summary>
    /// Emits a float comparison honoring its ordered/unordered semantics. The
    /// C operators <c>==</c>, <c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c> and
    /// <c>&gt;=</c> are ordered (false for NaN operands) and <c>!=</c> is
    /// unordered (true for NaN operands); every other combination is emitted
    /// as the negation of the inverse comparison.
    /// </summary>
    private static Emitted EmitFloatCompare(
        CompareValue compare,
        Emitted left,
        Emitted right)
    {
        bool unordered = compare.IsUnsignedOrUnordered;
        string Binary(string op)
        {
            var prec = GetOperatorPrecedence(op);
            var l = Parenthesize(left, prec);
            var r = Parenthesize(right, prec, isRightChild: true);
            return $"{l} {op} {r}";
        }

        // Natively matching operators
        switch (compare.Kind)
        {
            case CompareKind.Equal when !unordered:
            case CompareKind.LessThan when !unordered:
            case CompareKind.LessEqual when !unordered:
            case CompareKind.GreaterThan when !unordered:
            case CompareKind.GreaterEqual when !unordered:
            case CompareKind.NotEqual when unordered:
            {
                var op = GetCompareOperator(compare.Kind);
                return new Emitted(Binary(op), GetOperatorPrecedence(op));
            }
        }

        // Ordered not-equal: neither less nor greater
        if (compare.Kind == CompareKind.NotEqual)
        {
            return new Emitted(
                $"({Binary("<")} || {Binary(">")})",
                Prec.Atom);
        }

        // Unordered equal: neither less nor greater
        // Unordered relational: negation of the inverse ordered comparison
        var negated = compare.Kind switch
        {
            CompareKind.Equal => $"{Binary("<")} || {Binary(">")}",
            CompareKind.LessThan => Binary(">="),
            CompareKind.LessEqual => Binary(">"),
            CompareKind.GreaterThan => Binary("<="),
            _ => Binary("<"),
        };
        return new Emitted($"!({negated})", Prec.Unary);
    }

    /// <summary>
    /// Returns true for comparison operators where signedness matters.
    /// </summary>
    private static bool IsOrderingCompare(CompareKind kind) => kind switch
    {
        CompareKind.LessThan or CompareKind.LessEqual or
        CompareKind.GreaterThan or CompareKind.GreaterEqual => true,
        _ => false
    };

    /// <summary>
    /// Returns the comparison operator string for a given compare kind.
    /// </summary>
    private static string GetCompareOperator(CompareKind kind) => kind switch
    {
        CompareKind.Equal => "==",
        CompareKind.NotEqual => "!=",
        CompareKind.LessThan => "<",
        CompareKind.LessEqual => "<=",
        CompareKind.GreaterThan => ">",
        CompareKind.GreaterEqual => ">=",
        _ => "?"
    };

    #endregion

    #region Convert / Cast

    /// <summary>
    /// Emits a type conversion as a C-style cast expression.
    /// </summary>
    private Emitted EmitConvert(ConvertValue convert)
    {
        // Conversions of floats to integers are undefined behavior in the
        // C-family languages for NaN and values beyond the integer range
        if (convert.Value.BasicValueType.IsFloat() &&
            convert.TargetType is ArithmeticBasicValueType.Int8 or
                ArithmeticBasicValueType.Int16 or ArithmeticBasicValueType.Int32 or
                ArithmeticBasicValueType.Int64 or ArithmeticBasicValueType.UInt8 or
                ArithmeticBasicValueType.UInt16 or ArithmeticBasicValueType.UInt32 or
                ArithmeticBasicValueType.UInt64 &&
            !context.LanguageConfig.HasDotNetIntegerSemantics)
        {
            return EmitSaturatingConversion(convert);
        }

        var operand = Emit(convert.Value, ConvertsOperandType(convert));
        var targetType = typeEmitter.GetTypeName(convert.TargetType);

        // The Metal compiler converts 64-bit integers directly to half precision
        // with a wrong rounding (65519 becomes infinity instead of 65504). Convert
        // them through single precision on all backends: every integer that is
        // not infinite in half precision (of magnitude below 65520) is exact in
        // single precision, and the larger magnitudes round to infinity in both
        // steps.
        if (convert.BasicValueType == BasicValueType.Float16 &&
            convert.Value.BasicValueType == BasicValueType.Int64)
        {
            var single = EmitConvertOperand(
                convert,
                operand,
                context.LanguageConfig.GetPrimitiveTypeName(BasicValueType.Float32));
            return new Emitted(
                $"({targetType}){Parenthesize(single, Prec.Unary)}",
                Prec.Unary);
        }
        return EmitConvertOperand(convert, operand, targetType);
    }

    /// <summary>
    /// Emits the conversion of the operand of a convert value to the given type.
    /// </summary>
    private Emitted EmitConvertOperand(
        ConvertValue convert,
        Emitted operand,
        string targetType)
    {
        var inner = Parenthesize(operand, Prec.Unary);

        // For sign-extending casts where the C# source type is unsigned
        // (e.g., byte) but the IR source semantics are signed (Int8),
        // insert an intermediate cast through the signed type so that
        // (int)(sbyte)byteVal sign-extends instead of zero-extending.
        if (!convert.IsSourceUnsigned
            && convert.Value.Type is PrimitiveType srcPrimSigned)
        {
            var signedSrc = context.LanguageConfig.GetPrimitiveTypeName(
                convert.SourceType);
            var unsignedSrc = context.LanguageConfig.GetPrimitiveTypeName(
                srcPrimSigned.BasicValueType);
            if (signedSrc != unsignedSrc)
                return new Emitted(
                    $"({targetType})({signedSrc}){inner}", Prec.Unary);
        }

        // For zero-extending casts where the source is unsigned but the
        // declared type is signed (e.g., byte param declared as char in Metal),
        // insert an intermediate cast through the unsigned type so that
        // (int)(uchar)charVal zero-extends instead of sign-extending.
        if (convert.IsSourceUnsigned
            && convert.Value.Type is PrimitiveType srcPrimUnsigned)
        {
            var unsignedSrc = context.LanguageConfig.GetPrimitiveTypeName(
                convert.SourceType);
            var defaultSrc = context.LanguageConfig.GetPrimitiveTypeName(
                srcPrimUnsigned.BasicValueType);
            if (unsignedSrc != defaultSrc)
                return new Emitted(
                    $"({targetType})({unsignedSrc}){inner}", Prec.Unary);
        }

        return new Emitted($"({targetType}){inner}", Prec.Unary);
    }

    /// <summary>
    /// Returns true if the conversion casts its operand to the unsigned source
    /// type (see <see cref="EmitConvert"/>) or truncates it to a smaller integer
    /// type, which gives the same value for the signed and the unsigned type of
    /// the operand.
    /// </summary>
    private bool ConvertsOperandType(ConvertValue convert)
    {
        var sourceType = convert.Value.BasicValueType;
        if (convert.BasicValueType.IsInt() && sourceType.IsInt() &&
            convert.BasicValueType < sourceType)
        {
            return true;
        }

        return convert.IsSourceUnsigned &&
            context.LanguageConfig.GetPrimitiveTypeName(convert.SourceType) !=
            context.LanguageConfig.GetPrimitiveTypeName(sourceType);
    }

    /// <summary>
    /// Emits a conversion of a floating-point value to an integer with the
    /// semantics of .NET (see
    /// <see cref="LanguageConfiguration.FormatSaturatingConversion"/>). Half
    /// values are converted as floats, and conversions to the 8- and 16-bit
    /// types convert to int and keep the low bits of the result.
    /// </summary>
    private Emitted EmitSaturatingConversion(ConvertValue convert)
    {
        var operand = Emit(convert.Value);
        var sourceType = convert.SourceType;
        if (sourceType == ArithmeticBasicValueType.Float16)
        {
            operand = WidenHalf(operand);
            sourceType = ArithmeticBasicValueType.Float32;
        }

        var targetType = convert.TargetType;
        var wideType = targetType is ArithmeticBasicValueType.UInt32 or
            ArithmeticBasicValueType.Int64 or ArithmeticBasicValueType.UInt64
            ? targetType
            : ArithmeticBasicValueType.Int32;
        var result = new Emitted(
            context.LanguageConfig.FormatSaturatingConversion(
                context,
                operand.Text,
                sourceType,
                wideType),
            Prec.Postfix);
        if (wideType == targetType)
            return result;
        var typeName = typeEmitter.GetTypeName(targetType);
        return new Emitted($"({typeName}){result.Text}", Prec.Unary);
    }

    /// <summary>
    /// Emits a pointer-to-integer cast.
    /// GPU backends: <c>(long)ptr</c>. CPU backend: the pointer value is
    /// already in an <c>nint[]</c> or <c>long[]</c> variable.
    /// </summary>
    private Emitted EmitPointerAsInt(PointerAsIntCast cast)
    {
        var source = Emit(cast.Source);
        var targetType = typeEmitter.GetTypeName(cast.TargetType);
        var inner = Parenthesize(source, Prec.Unary);
        return new Emitted($"({targetType}){inner}", Prec.Unary);
    }

    /// <summary>
    /// Emits an integer-to-pointer cast.
    /// </summary>
    private Emitted EmitIntAsPointer(IntAsPointerCast cast)
    {
        var source = Emit(cast.Source);
        var targetType = typeEmitter.GetTypeName(cast.Type);
        var inner = Parenthesize(source, Prec.Unary);
        return new Emitted($"({targetType}){inner}", Prec.Unary);
    }

    #endregion

    #region View Properties

    /// <summary>
    /// Emits a view length access. After view lowering, the view is a struct
    /// where <c>Field1</c> is the length (a <c>long</c>).
    /// </summary>
    /// <remarks>
    /// The <c>IntLength</c> view intrinsics produce 32-bit lengths. The C-like
    /// languages narrow the 64-bit field implicitly, but C# does not, so the
    /// access is narrowed explicitly to the type of the IR value.
    /// </remarks>
    private Emitted EmitGetViewLength(GetViewLength viewLen)
    {
        var source = Emit(viewLen.Source);
        var inner = Parenthesize(source, Prec.Atom);
        var fieldName = context.LanguageConfig.ViewLengthFieldName;
        var access = $"{inner}.{fieldName}";
        if (viewLen.LengthType == BasicValueType.Int64)
            return new Emitted(access, Prec.Atom);

        var targetType = context.LanguageConfig.GetPrimitiveTypeName(
            viewLen.LengthType);
        return new Emitted($"({targetType}){access}", Prec.Unary);
    }

    /// <summary>
    /// Emits the view of a global: the declared view of the global, or a view
    /// of its first elements if the view is shorter, such as the view of an
    /// empty array, whose global has a single element.
    /// </summary>
    private Emitted EmitGlobalView(NewView view, Global global)
    {
        var name = context.GetValueName(global);
        if (global.ArrayLength is not { } arrayLength ||
            view.Length is not PrimitiveValue length ||
            length.Int64Value == arrayLength.Int64Value)
        {
            return new Emitted(name, Prec.Atom);
        }
        return new Emitted($"{name}.SubView(0, {length.Int64Value})", Prec.Atom);
    }

    /// <summary>
    /// Emits a sub-view operation. For the CPU backend this produces
    /// <c>view.SubView(offset, length)</c>; for GPU backends the view
    /// is already lowered to a struct, so this path is only reached
    /// when <c>SupportsViews</c> is true.
    /// </summary>
    private Emitted EmitSubView(SubView subView)
    {
        var source = Emit(subView.Source);
        var offset = Emit(subView.Offset);
        var length = Emit(subView.Length);
        var inner = Parenthesize(source, Prec.Atom);
        return new Emitted(
            $"{inner}.SubView({offset.Text}, {length.Text})", Prec.Atom);
    }

    #endregion

    #region Fields and Structures

    /// <summary>
    /// Emits a struct field access as a dot expression (e.g., "source.field_0").
    /// </summary>
    private Emitted EmitGetField(GetField getField)
    {
        // Fold: GetField(StructureValue{a, b, ...}, N) → element N.
        // This avoids chained field accesses like `param.Field1.Field1`
        // when a struct-returning method was inlined but the optimizer
        // didn't simplify the GetField+StructureValue pair.
        if (getField.Source is StructureValue sv
            && getField.FieldSpan.Index < sv.Count)
        {
            return Emit(sv.Values[getField.FieldSpan.Index]);
        }

        // Fold: GetField(GetField(source, i, Span: N), j) → GetField(source, i+j)
        // The IR uses field spans to extract sub-structs from flat structs.
        // E.g., aView[1, Span:2] extracts {Extent.X, Extent.Y} as a sub-struct,
        // then [1] on that gets Extent.Y. Flatten to aView[2] = Field2.
        // Chains of nested structures, such as s.B.B.B of a structure nested
        // three times, are flattened down to their first source, and spans
        // that extract a nested structure again keep their span.
        var fieldSpan = getField.FieldSpan;
        var sourceValue = getField.Source;
        while (sourceValue is GetField innerGf && innerGf.FieldSpan.Span > 1)
        {
            fieldSpan = innerGf.FieldSpan.Narrow(fieldSpan);
            sourceValue = innerGf.Source;
        }

        var source = Emit(sourceValue);
        var target = Parenthesize(source, Prec.Postfix);

        // Multi-field span: the IR is extracting an N-primitive-field sub-struct
        // (e.g. ArrayView3D's Stride wrapper, two int slots) out of an
        // already-flattened parent struct. A single source.Field{Index} would
        // load just one primitive but the GetField's declared Type is the
        // sub-struct — emit a struct literal that copies every constituent
        // field so the expression type matches the IR Value type.
        // Triggers on Stride3D wrappers; the 2D analogue collapses to Span==1
        // because Stride2D has only one non-unit field.
        if (fieldSpan.Span > 1
            && getField.Type is StructureType subStruct)
        {
            var subTypeName = typeEmitter.GetTypeName(subStruct);
            var sb = new StringBuilder();
            if (context.LanguageConfig.UsesCStyleStructLiterals)
            {
                sb.Append($"({subTypeName}){{ ");
                for (int i = 0; i < fieldSpan.Span; i++)
                {
                    if (i > 0) sb.Append(", ");
                    var srcName = StructureType.GetFieldName(
                        fieldSpan.Index + i);
                    sb.Append($"{target}.{srcName}");
                }
                sb.Append(" }");
            }
            else
            {
                sb.Append($"new {subTypeName} {{ ");
                for (int i = 0; i < fieldSpan.Span; i++)
                {
                    if (i > 0) sb.Append(", ");
                    var dstName = StructureType.GetFieldName(i);
                    var srcName = StructureType.GetFieldName(
                        fieldSpan.Index + i);
                    sb.Append($"{dstName} = {target}.{srcName}");
                }
                sb.Append(" }");
            }
            return new Emitted(sb.ToString(), Prec.Postfix);
        }

        var fieldName = StructureType.GetFieldName(fieldSpan.Index);
        return new Emitted($"{target}.{fieldName}", Prec.Postfix);
    }

    /// <summary>
    /// Emits a load field address as a pointer to a struct field.
    /// For GPU backends:
    /// <c>(addrspace FieldType*)&amp;((addrspace StructType*)source)-&gt;FieldN</c>.
    /// Uses the source pointer's address space (not the IR result type's)
    /// to avoid cross-address-space casts that Metal rejects.
    /// For CPU: falls back to variable name (CPU handles LFA separately).
    /// </summary>
    private Emitted EmitLoadFieldAddress(LoadFieldAddress lfa)
    {
        // CPU emits LoadFieldAddress as a pre-declared variable
        // (CPUMethodEmitter.cs: vectorized via OffsetPointers, scalar via
        // a regular pointer var). All GPU backends inline as a C-style
        // pointer cast.
        if (context.LanguageConfig.LoadFieldAddressUsesVariable)
            return new Emitted(context.GetValueName(lfa), Prec.Atom);

        // Determine the effective source address space by looking through
        // AddressSpaceCast chains to find the original allocation space.
        var addrSpace = GetEffectiveAddressSpace(lfa.Source);
        var addrKeyword = context.LanguageConfig.GetAddressSpaceKeyword(addrSpace);

        var source = Emit(lfa.Source);
        // Build cast type using source address space + field element type.
        // CUDA omits the address-space qualifier (pointer types in CUDA C++
        // don't carry one); Metal/OpenCL prepend their qualifier.
        var elemTypeName = typeEmitter.GetTypeName(lfa.FieldType);
        var castType = context.LanguageConfig.GetPointerTypeName(
            elemTypeName,
            addrKeyword);

        // Take the address of the flattened field member so that the native
        // compiler applies the real byte offset of the field. A multi-field
        // span addresses a sub-structure starting at its first field.
        var fieldName = StructureType.GetFieldName(lfa.FieldSpan.Index);
        var structTypeName = typeEmitter.GetTypeName(lfa.StructureType);
        var structPtrType = context.LanguageConfig.GetPointerTypeName(
            structTypeName,
            addrKeyword);
        var inner = Parenthesize(source, Prec.Unary);
        return new Emitted(
            $"({castType})&(({structPtrType}){inner})->{fieldName}",
            Prec.Unary);
    }

    /// <summary>
    /// Emits a struct literal. GPU backends use C-style compound literals
    /// <c>(type){ a, b, c }</c>; CPU uses C# object initializer syntax
    /// <c>new type { Field0 = a, Field1 = b }</c>.
    /// </summary>
    private Emitted EmitStructure(StructureValue structure)
    {
        var sb = new StringBuilder();
        var typeName = typeEmitter.GetTypeName(structure.Type);

        if (context.LanguageConfig.UsesCStyleStructLiterals)
        {
            // C-style compound literal: (TypeName){ val0, val1, ... }
            sb.Append($"({typeName}){{ ");
            for (int i = 0; i < structure.Count; i++)
            {
                if (i > 0)
                    sb.Append(", ");
                sb.Append(Emit(structure.Values[i]).Text);
            }
            sb.Append(" }");
        }
        else
        {
            // C# object initializer: new TypeName { Field0 = val0, ... }
            sb.Append($"new {typeName} {{ ");
            for (int i = 0; i < structure.Count; i++)
            {
                if (i > 0)
                    sb.Append(", ");
                var fieldName = StructureType.GetFieldName(i);
                sb.Append($"{fieldName} = ");
                sb.Append(Emit(structure.Values[i]).Text);
            }
            sb.Append(" }");
        }

        return new Emitted(sb.ToString(), Prec.Postfix);
    }

    #endregion

    #region Memory Operations

    /// <summary>
    /// Emits a load-element-address as pointer arithmetic (e.g., "source + index").
    /// LEA computes the *address* of an element, not the element value itself.
    /// A subsequent Load will dereference with *, giving *(ptr + idx) = ptr[idx].
    /// </summary>
    private Emitted EmitLoadElementAddress(LoadElementAddress lea)
    {
        var source = Emit(lea.Source);
        var index = Emit(lea.Offset);
        var left = Parenthesize(source, Prec.Additive);
        var right = Parenthesize(index, Prec.Additive, isRightChild: true);
        return new Emitted($"{left} + {right}", Prec.Additive);
    }

    /// <summary>
    /// Emits a conditional predicate as a ternary expression
    /// (e.g., "condition ? trueValue : falseValue").
    /// </summary>
    private Emitted EmitPredicate(Predicate predicate)
    {
        var condition = Emit(predicate.Condition);
        var trueValue = Emit(predicate.TrueValue);
        var falseValue = Emit(predicate.FalseValue);
        // A conditional as the condition must be parenthesized, since
        // a ? b : c ? x : y reads as a ? b : (c ? x : y)
        var condText = Parenthesize(condition, Prec.Ternary + 1);
        var trueText = Parenthesize(trueValue, Prec.Ternary);
        var falseText = Parenthesize(falseValue, Prec.Ternary, isRightChild: true);
        return new Emitted($"{condText} ? {trueText} : {falseText}", Prec.Ternary);
    }

    /// <summary>
    /// Emits a method call expression with all arguments.
    /// </summary>
    private Emitted EmitMethodCall(MethodCall call)
    {
        var funcName = context.GetValueName(call.Target);
        var sb = new StringBuilder();
        sb.Append(funcName);
        sb.Append('(');
        var arguments = call.Arguments;
        for (int i = 0; i < arguments.Length; i++)
        {
            if (i > 0)
                sb.Append(", ");
            sb.Append(Emit(arguments[i]).Text);
        }
        bool first = arguments.Length == 0;
        foreach (var scopeParameter in context.GetHelperScopeParameters(call.Target))
        {
            if (!first)
                sb.Append(", ");
            first = false;
            sb.Append(scopeParameter.Argument);
        }
        sb.Append(')');
        return new Emitted(sb.ToString(), Prec.Postfix);
    }

    /// <summary>
    /// Emits a pointer dereference (e.g., "*address").
    /// </summary>
    private Emitted EmitLoad(Load load)
    {
        if (TryGetWideLocalAccess(load.Source, out var access))
            return EmitWideLocalLoad(access);

        var address = Emit(load.Source);
        var inner = Parenthesize(address, Prec.Unary);
        return new Emitted($"*{inner}", Prec.Unary);
    }

    /// <summary>
    /// Emits a store statement as a pointer dereference assignment
    /// (e.g., "*target = value;").
    /// </summary>
    private string EmitStore(Store store)
    {
        if (TryGetWideLocalAccess(store.Target, out var access))
            return EmitWideLocalStore(access, store);

        var target = Emit(store.Target);
        var value = Emit(store.Value, keepsUnsignedType: true);
        var deref = Parenthesize(target, Prec.Unary);
        if (IsVolatileStore(store))
        {
            var pointerType = store.Target.GetTypeAs<PointerType>();
            var pointerTypeName = context.LanguageConfig.GetPointerTypeName(
                typeEmitter.GetTypeName(pointerType.ElementType),
                context.LanguageConfig.GetAddressSpaceKeyword(
                    MemoryAddressSpace.Local));
            return $"*(volatile {pointerTypeName}){deref} = {value.Text};";
        }
        return $"*{deref} = {value.Text};";
    }

    /// <summary>
    /// Returns true if <paramref name="store"/> writes a primitive value to
    /// local memory through a pointer that is based on a phi or a parameter,
    /// such as a pointer moved in a loop, and the language emits such stores
    /// as volatile stores.
    /// </summary>
    private bool IsVolatileStore(Store store)
    {
        if (!context.LanguageConfig.VolatileIndirectLocalStores ||
            store.Target.Type is not PointerType
            {
                AddressSpace: MemoryAddressSpace.Local,
                ElementType: PrimitiveType,
            })
        {
            return false;
        }

        var current = store.Target;
        while (true)
        {
            switch (current)
            {
                case LoadElementAddress lea:
                    current = lea.Source;
                    break;
                case LoadFieldAddress lfa:
                    current = lfa.Source;
                    break;
                case BaseAddressSpaceCast cast:
                    current = cast.Source;
                    break;
                default:
                    return current is PhiValue or Parameter;
            }
        }
    }

    /// <summary>
    /// A narrow integer load or store at a constant offset of a wider integer
    /// local.
    /// </summary>
    /// <param name="Local">The pointer to the local.</param>
    /// <param name="LocalType">The integer type of the local.</param>
    /// <param name="AccessType">The narrower integer type of the access.</param>
    /// <param name="Shift">The bit offset of the access in the local.</param>
    private readonly record struct WideLocalAccess(
        Value Local,
        PrimitiveType LocalType,
        PrimitiveType AccessType,
        int Shift);

    /// <summary>
    /// Returns true if the language emits narrow accesses of wider locals as
    /// accesses of the whole local and <paramref name="address"/> points to a
    /// narrow integer at a constant offset of a pointer cast of such a local,
    /// such as <c>((byte*)&amp;value)[1]</c> of an int local.
    /// </summary>
    private bool TryGetWideLocalAccess(Value address, out WideLocalAccess access)
    {
        // The provenance walk below is repeated for every load and store of the
        // same address, so its result is kept for the emitted values
        if (_wideLocalAccesses.TryGetValue(address, out var cached))
        {
            access = cached.Access;
            return cached.IsWide;
        }
        bool isWide = ComputeWideLocalAccess(address, out access);
        _wideLocalAccesses[address] = (isWide, access);
        return isWide;
    }

    /// <summary>
    /// The results of <see cref="TryGetWideLocalAccess"/> by address.
    /// </summary>
    private readonly Dictionary<Value, (bool IsWide, WideLocalAccess Access)>
        _wideLocalAccesses = [];

    /// <summary>
    /// Computes the result of <see cref="TryGetWideLocalAccess"/>. The analysis
    /// of the origins of pointers lives in this emitter, which is shared by all
    /// text backends, because only the backends that widen narrow accesses of
    /// locals need it; it is cheap enough to compute once per address.
    /// </summary>
    private bool ComputeWideLocalAccess(Value address, out WideLocalAccess access)
    {
        access = default;
        if (!context.LanguageConfig.WidensNarrowLocalAccesses ||
            address.Type is not PointerType { ElementType: PrimitiveType accessType } ||
            !IsWidenableInteger(accessType) ||
            accessType.BasicValueType == BasicValueType.Int64)
        {
            return false;
        }

        // Constant element offsets and casts of the pointer to the local, such
        // as ((short*)((byte*)&value + 2)), which add up to its byte offset
        long offset = 0;
        while (true)
        {
            if (address is LoadElementAddress
                {
                    Offset: PrimitiveValue constant,
                    Type: PointerType { ElementType: PrimitiveType elementType },
                } lea)
            {
                offset += constant.Int64Value * elementType.Size;
                address = lea.Source;
                continue;
            }
            if (address is not PointerCast cast)
                return false;

            PrimitiveType? localType = null;
            if (TryGetLocalType(cast.Source, [], ref localType) && localType is not null)
            {
                if (localType.Size <= accessType.Size ||
                    offset < 0 ||
                    offset + accessType.Size > localType.Size)
                {
                    return false;
                }
                access = new(cast.Source, localType, accessType, (int)offset * 8);
                return true;
            }
            address = cast.Source;
        }
    }

    /// <summary>
    /// Returns true if <paramref name="type"/> is an integer type whose
    /// accesses can be widened or that can hold narrower accesses.
    /// </summary>
    private static bool IsWidenableInteger(PrimitiveType type) =>
        type.BasicValueType is BasicValueType.Int8 or BasicValueType.Int16 or
            BasicValueType.Int32 or BasicValueType.Int64;

    /// <summary>
    /// Returns true if <paramref name="pointer"/> points to integer locals of
    /// a single type: allocas and fields of structure allocas in local memory,
    /// elements of arrays of them, and phis, selects and casts of such
    /// pointers. Parameters do not count, as a helper cannot see what its
    /// callers pass, such as an int pointer to an odd byte of a long local.
    /// </summary>
    private static bool TryGetLocalType(
        Value pointer,
        HashSet<Value> visited,
        ref PrimitiveType? localType)
    {
        if (!visited.Add(pointer))
            return true;
        switch (pointer)
        {
            case BaseAddressSpaceCast cast:
                return TryGetLocalType(cast.Source, visited, ref localType);
            case Predicate predicate:
                return TryGetLocalType(predicate.TrueValue, visited, ref localType) &&
                    TryGetLocalType(predicate.FalseValue, visited, ref localType);
            case PhiValue phi:
                foreach (var argument in phi.Arguments)
                {
                    if (!TryGetLocalType(argument, visited, ref localType))
                        return false;
                }
                return true;
            case Alloca or LoadElementAddress:
                break;
            case LoadFieldAddress field:
                if (!IsLocalStructure(field.Source, []))
                    return false;
                break;
            default:
                return false;
        }

        if (pointer.Type is not PointerType
            {
                AddressSpace: MemoryAddressSpace.Local,
                ElementType: PrimitiveType type,
            } ||
            !IsWidenableInteger(type) ||
            localType is not null && localType.BasicValueType != type.BasicValueType)
        {
            return false;
        }
        localType = type;

        // Elements of pointers to locals
        return pointer is not LoadElementAddress lea ||
            TryGetLocalType(lea.Source, visited, ref localType);
    }

    /// <summary>
    /// Returns true if <paramref name="pointer"/> points to a structure alloca,
    /// a structure field or array element of one, or phis and selects of such
    /// pointers, whose fields then lie within the local.
    /// </summary>
    private static bool IsLocalStructure(Value pointer, HashSet<Value> visited)
    {
        if (!visited.Add(pointer))
            return true;
        switch (pointer)
        {
            case Alloca:
                return true;
            case LoadFieldAddress field:
                return IsLocalStructure(field.Source, visited);
            case LoadElementAddress element:
                return IsLocalStructure(element.Source, visited);
            case AddressSpaceCast cast:
                return IsLocalStructure(cast.Source, visited);
            case Predicate predicate:
                return IsLocalStructure(predicate.TrueValue, visited) &&
                    IsLocalStructure(predicate.FalseValue, visited);
            case PhiValue phi:
                foreach (var argument in phi.Arguments)
                {
                    if (!IsLocalStructure(argument, visited))
                        return false;
                }
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Emits the pointer to the local of a widened access, cast to a pointer
    /// to the local type if its type differs.
    /// </summary>
    private string EmitWideLocalPointer(WideLocalAccess access, bool isVolatile = false)
    {
        var local = Parenthesize(Emit(access.Local), Prec.Unary);
        if (!isVolatile &&
            access.Local.Type is PointerType { ElementType: PrimitiveType type } &&
            type.BasicValueType == access.LocalType.BasicValueType)
        {
            return local;
        }
        var pointerTypeName = context.LanguageConfig.GetPointerTypeName(
            typeEmitter.GetTypeName(access.LocalType),
            context.LanguageConfig.GetAddressSpaceKeyword(MemoryAddressSpace.Local));
        var qualifier = isVolatile ? "volatile " : string.Empty;
        return $"({qualifier}{pointerTypeName}){local}";
    }

    /// <summary>
    /// Returns the name of the unsigned integer type of the size of
    /// <paramref name="type"/>.
    /// </summary>
    private string GetUnsignedTypeName(PrimitiveType type) =>
        typeEmitter.GetTypeName(type.BasicValueType switch
        {
            BasicValueType.Int8 => ArithmeticBasicValueType.UInt8,
            BasicValueType.Int16 => ArithmeticBasicValueType.UInt16,
            BasicValueType.Int32 => ArithmeticBasicValueType.UInt32,
            _ => ArithmeticBasicValueType.UInt64,
        });

    /// <summary>
    /// Emits a narrow load of a local as a load of the whole local, shifted
    /// and truncated to the narrow type (e.g., "(char)*local" or
    /// "(char)((uint)*local >> 8)").
    /// </summary>
    private Emitted EmitWideLocalLoad(WideLocalAccess access)
    {
        var local = EmitWideLocalPointer(access);
        var accessTypeName = typeEmitter.GetTypeName(access.AccessType);
        if (access.Shift == 0)
            return new Emitted($"({accessTypeName})*{local}", Prec.Unary);
        var unsignedTypeName = GetUnsignedTypeName(access.LocalType);
        return new Emitted(
            $"({accessTypeName})(({unsignedTypeName})*{local} >> {access.Shift})",
            Prec.Unary);
    }

    /// <summary>
    /// Emits a narrow store to a local as a read-modify-write of the whole
    /// local, which keeps all other bits of the local (e.g., "*local =
    /// (int)(((uint)*local &amp; 0xFFFF00FFu) | (uint)(uchar)value &lt;&lt; 8);").
    /// </summary>
    private string EmitWideLocalStore(WideLocalAccess access, Store store)
    {
        var local = EmitWideLocalPointer(access);
        var target = EmitWideLocalPointer(access, IsVolatileStore(store));
        var value = Parenthesize(Emit(store.Value), Prec.Unary);
        var localTypeName = typeEmitter.GetTypeName(access.LocalType);
        var unsignedTypeName = GetUnsignedTypeName(access.LocalType);
        var unsignedAccessTypeName = GetUnsignedTypeName(access.AccessType);

        int bits = access.LocalType.Size * 8;
        ulong accessMask = ulong.MaxValue >> (64 - access.AccessType.Size * 8);
        ulong mask = ~(accessMask << access.Shift) & ulong.MaxValue >> (64 - bits);
        var suffix = bits == 64 ? "ul" : "u";
        var maskText = "0x" + mask.ToString(
            "X" + (bits / 4).ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture) + suffix;

        var part = $"({unsignedTypeName})({unsignedAccessTypeName}){value}";
        if (access.Shift > 0)
            part += $" << {access.Shift}";
        return $"*{target} = ({localTypeName})((({unsignedTypeName})*{local} & " +
            $"{maskText}) | {part});";
    }

    #endregion

    #region Atomic Operations

    /// <summary>
    /// Emits a generic atomic operation via language-specific intrinsics.
    /// </summary>
    private Emitted EmitAtomicOperation(GenericAtomic atomic)
    {
        var ptr = Emit(atomic.Target).Text;
        var value = Emit(atomic.Value).Text;
        var type = atomic.ArithmeticBasicValueType;
        var addressSpace = atomic.TargetAddressSpace;

        var text = atomic.Kind switch
        {
            GenericAtomicKind.Add =>
                IntrinsicEmitter.EmitAtomicAdd(ptr, value, type, addressSpace),
            GenericAtomicKind.Exchange =>
                IntrinsicEmitter.EmitAtomicExchange(ptr, value, type, addressSpace),
            GenericAtomicKind.Min =>
                IntrinsicEmitter.EmitAtomicMin(ptr, value, type, addressSpace),
            GenericAtomicKind.Max =>
                IntrinsicEmitter.EmitAtomicMax(ptr, value, type, addressSpace),
            GenericAtomicKind.And =>
                IntrinsicEmitter.EmitAtomicAnd(ptr, value, type, addressSpace),
            GenericAtomicKind.Or =>
                IntrinsicEmitter.EmitAtomicOr(ptr, value, type, addressSpace),
            GenericAtomicKind.Xor =>
                IntrinsicEmitter.EmitAtomicXor(ptr, value, type, addressSpace),
            _ => $"/* Unknown atomic: {atomic.Kind} */"
        };
        return new Emitted(text, Prec.Postfix);
    }

    /// <summary>
    /// Emits an atomic compare-and-swap operation via language-specific intrinsics.
    /// </summary>
    private Emitted EmitAtomicCAS(AtomicCAS cas)
    {
        var ptr = Emit(cas.Target).Text;
        var compare = Emit(cas.Compare).Text;
        var value = Emit(cas.Value).Text;

        var text = IntrinsicEmitter.EmitAtomicCAS(
            ptr, compare, value, cas.ArithmeticBasicValueType,
            cas.TargetAddressSpace);
        return new Emitted(text, Prec.Postfix);
    }

    #endregion

    #region Shuffle and Broadcast

    /// <summary>
    /// Emits a warp shuffle operation via language-specific intrinsics.
    /// </summary>
    private Emitted EmitShuffle(Shuffle shuffle)
    {
        var variable = Emit(shuffle.Variable).Text;
        var origin = Emit(shuffle.Origin).Text;

        var text = IntrinsicEmitter.EmitShuffle(
            variable, origin, shuffle.Kind,
            shuffle.BasicValueType.GetArithmeticBasicValueType(false));
        return new Emitted(text, Prec.Postfix);
    }

    /// <summary>
    /// Emits a warp broadcast operation via language-specific intrinsics.
    /// </summary>
    private Emitted EmitBroadcast(Broadcast broadcast)
    {
        var variable = Emit(broadcast.Variable).Text;
        var origin = Emit(broadcast.Origin).Text;

        var text = IntrinsicEmitter.EmitBroadcast(
            variable, origin, broadcast.Kind,
            broadcast.BasicValueType.GetArithmeticBasicValueType(false));
        return new Emitted(text, Prec.Postfix);
    }

    /// <summary>
    /// Emits a warp reduce operation via language-specific intrinsics.
    /// Only called for intrinsic operations on backends with native support;
    /// custom operations are lowered to shuffles before reaching codegen.
    /// </summary>
    private Emitted EmitWarpReduce(WarpReduce reduce)
    {
        var variable = Emit(reduce.Variable);
        var operation = reduce.IntrinsicOp
            ?? throw new NotSupportedException(
                "Custom warp reduce operations must be lowered before codegen");
        var type = reduce.BasicValueType.GetArithmeticBasicValueType(
            reduce.IsUnsigned);
        var text = IntrinsicEmitter.EmitWarpReduce(
            variable.Text, operation, reduce.Kind, type);
        if (NeedsOrderedSignedZeros(operation, reduce.BasicValueType))
        {
            text = OrderSignedZeros(
                variable,
                operation,
                reduce.BasicValueType,
                text,
                mask => IntrinsicEmitter.EmitWarpReduce(
                    mask,
                    BinaryArithmeticKind.Max,
                    reduce.Kind,
                    ArithmeticBasicValueType.UInt32));
        }
        return new Emitted(text, Prec.Postfix);
    }

    /// <summary>
    /// Emits a warp scan operation via language-specific intrinsics.
    /// Only called for intrinsic operations on backends with native support;
    /// custom operations are lowered to shuffles before reaching codegen.
    /// </summary>
    private Emitted EmitWarpScan(WarpScan scan)
    {
        var variable = Emit(scan.Variable);
        var operation = scan.IntrinsicOp
            ?? throw new NotSupportedException(
                "Custom warp scan operations must be lowered before codegen");
        var type = scan.BasicValueType.GetArithmeticBasicValueType(scan.IsUnsigned);
        var text = IntrinsicEmitter.EmitWarpScan(
            variable.Text, operation, scan.Kind, type);
        if (NeedsOrderedSignedZeros(operation, scan.BasicValueType))
        {
            text = OrderSignedZeros(
                variable,
                operation,
                scan.BasicValueType,
                text,
                mask => IntrinsicEmitter.EmitWarpScan(
                    mask,
                    BinaryArithmeticKind.Max,
                    scan.Kind,
                    ArithmeticBasicValueType.UInt32));
        }
        return new Emitted(text, Prec.Postfix);
    }

    /// <summary>
    /// Returns true if a native warp reduce or scan of the given operation returns
    /// either zero for zeros of opposite signs, which .NET orders: the native
    /// floating-point minimum and maximum functions of the backend do not order
    /// signed zeros.
    /// </summary>
    private bool NeedsOrderedSignedZeros(
        BinaryArithmeticKind operation,
        BasicValueType type) =>
        !IntrinsicEmitter.MinMaxOrdersSignedZeros &&
        operation is BinaryArithmeticKind.Min or BinaryArithmeticKind.Max &&
        type.IsFloat();

    /// <summary>
    /// Orders the signed zeros of a native floating-point warp minimum or maximum,
    /// which returns either zero if its operands include zeros of opposite signs.
    /// Whenever the result of a minimum is a zero, it is -0 if any lane holds a -0,
    /// and the result of a maximum is +0 if any lane holds a +0. A second warp
    /// maximum of per-lane sign masks (of the lanes that hold such a zero) is
    /// reduced or scanned like the value, and ORed into the sign bit of the minimum
    /// or cleared from the sign bit of the maximum. This changes nothing but the
    /// sign of zeros, as a minimum with a -0 lane is -0 or negative, and a maximum
    /// with a +0 lane is +0 or positive. In contrast to a lowering to shuffles, it
    /// works with inactive lanes and without a known warp size.
    /// </summary>
    /// <param name="variable">The reduced or scanned value.</param>
    /// <param name="operation">The minimum or maximum operation.</param>
    /// <param name="type">The floating-point type of the value.</param>
    /// <param name="native">The native minimum or maximum of the value.</param>
    /// <param name="collective">
    /// Emits the same warp collective as the native one as maximum of a 32-bit
    /// unsigned mask.
    /// </param>
    private string OrderSignedZeros(
        Emitted variable,
        BinaryArithmeticKind operation,
        BasicValueType type,
        string native,
        Func<string, string> collective)
    {
        var isMax = operation == BinaryArithmeticKind.Max;
        var (bitsType, signMask) = type switch
        {
            BasicValueType.Float16 => (BasicValueType.Int16, "0x8000u"),
            BasicValueType.Float32 => (BasicValueType.Int32, "0x80000000u"),
            _ => (BasicValueType.Int64, "0x80000000u")
        };
        var arithmeticType = type.GetArithmeticBasicValueType(false);
        var operand = ClassifyOperand(variable, arithmeticType);
        var isZero = $"{Parenthesize(variable, Prec.Equality)} == 0";
        var sign = $"signbit({operand})";
        var mask = collective(
            $"({isZero} && {(isMax ? "!" : "")}{sign} ? {signMask} : 0u)");

        // The 32-bit mask in the sign bit of the value
        var typeName = typeEmitter.GetTypeName(
            bitsType.GetArithmeticBasicValueType(false));
        var signBits = bitsType switch
        {
            BasicValueType.Int64 => $"(ulong){mask} << 32",
            _ => mask
        };
        var bits = IntrinsicEmitter.EmitFloatAsInt(native, type, bitsType);
        var combined = isMax
            ? $"{bits} & ~({typeName})({signBits})"
            : $"{bits} | ({typeName})({signBits})";
        return IntrinsicEmitter.EmitIntAsFloat(
            $"({typeName})({combined})", bitsType, type);
    }

    /// <summary>
    /// Emits a group reduce operation via language-specific intrinsics. Only
    /// reached for the group reductions that the group collectives lowering
    /// keeps on backends with native group reductions.
    /// </summary>
    private Emitted EmitGroupReduce(GroupReduce reduce)
    {
        var variable = Emit(reduce.Variable).Text;
        var text = IntrinsicEmitter.EmitGroupReduce(
            variable,
            reduce.IntrinsicOp
                ?? throw new NotSupportedException(
                    "Custom group reduce operations must be lowered before codegen"),
            reduce.Kind,
            reduce.BasicValueType.GetArithmeticBasicValueType(reduce.IsUnsigned));
        return new Emitted(text, Prec.Postfix);
    }

    /// <summary>
    /// Emits a group scan operation via language-specific intrinsics. Only
    /// reached for the group scans that the group collectives lowering keeps
    /// on backends with native group scans.
    /// </summary>
    private Emitted EmitGroupScan(GroupScan scan)
    {
        var variable = Emit(scan.Variable).Text;
        var text = IntrinsicEmitter.EmitGroupScan(
            variable,
            scan.IntrinsicOp
                ?? throw new NotSupportedException(
                    "Custom group scan operations must be lowered before codegen"),
            scan.Kind,
            scan.BasicValueType.GetArithmeticBasicValueType(scan.IsUnsigned));
        return new Emitted(text, Prec.Postfix);
    }

    /// <summary>
    /// Emits a predicate barrier via language-specific intrinsics.
    /// </summary>
    private Emitted EmitPredicateBarrier(PredicateBarrier barrier)
    {
        var predicate = Emit(barrier.Predicate).Text;
        // The population count of a constant true counts the running lanes
        bool runningLanes = barrier.Predicate is PrimitiveValue
        {
            BasicValueType: BasicValueType.Int1,
            Int1Value: true
        } && barrier.PredicateKind == PredicateBarrierPredicateKind.PopCount;
        var text = barrier.Kind == PredicateBarrierKind.WarpLevel &&
            !barrier.IsUserBarrier
            ? runningLanes
                ? IntrinsicEmitter.EmitRunningLaneCount(predicate)
                : IntrinsicEmitter.EmitWarpVote(predicate, barrier.PredicateKind)
            : IntrinsicEmitter.EmitPredicateBarrier(
                predicate,
                barrier.Kind,
                barrier.PredicateKind);
        return new Emitted(text, Prec.Postfix);
    }

    #endregion

    #region Device Output and Inline Assembly

    /// <summary>
    /// Emits a device output statement that passes the format and the
    /// arguments it refers to, in the order of the format, to the printf
    /// function of the backend.
    /// </summary>
    private string EmitWriteToOutput(WriteToOutput write)
    {
        var format = new StringBuilder();
        var arguments = new StringBuilder();
        foreach (var expression in write.Expressions)
        {
            if (!expression.HasArgument)
            {
                format.Append(expression.String.AsNotNull().Replace(
                    "%",
                    "%%",
                    StringComparison.Ordinal));
                continue;
            }

            // Integers are cast to their managed types, which tell whether
            // they are signed. Other native integers, such as elements of
            // views, are untyped pointers in the IR and are converted to the
            // unsigned 64-bit integers of their bits first.
            var argument = write.GetValue<Value>(expression.Argument);
            var text = EmitIOArgument(argument);
            if (argument.Type is PointerType && argument is not IntAsPointerCast)
            {
                var bits = context.LanguageConfig.GetPrimitiveTypeName(
                    ArithmeticBasicValueType.UInt64);
                text = $"({bits}){text}";
            }
            var type = write.ArgumentTypes[expression.Argument];
            var (specifier, passed) = IntrinsicEmitter.GetPrintFArgument(
                $"({context.LanguageConfig.GetPrimitiveTypeName(type)}){text}",
                type);
            format.Append(specifier);
            arguments.Append(", ").Append(passed);
        }
        return $"{IntrinsicEmitter.PrintFFunction}(" +
            $"{FormatStringLiteral(format.ToString())}{arguments});";
    }

    /// <summary>
    /// Emits an argument of a device output or inline PTX statement. Native
    /// integers made from integers, such as <c>(nint)i</c>, are untyped pointers
    /// in the IR and are passed as the integers they were made from.
    /// </summary>
    private string EmitIOArgument(Value argument) =>
        Parenthesize(
            Emit(argument is IntAsPointerCast cast ? cast.Source : argument),
            Prec.Unary);

    /// <summary>
    /// Emits an inline PTX statement as an <c>asm volatile</c> statement whose
    /// operands are the arguments. Outputs are written to temporaries of their
    /// register types and stored to their targets afterwards. Arguments passed
    /// by reference are the addresses of their values, which inputs load and
    /// arguments that are both inputs and outputs load into their temporaries.
    /// </summary>
    private string EmitLanguageEmit(LanguageEmitValue emit)
    {
        if (emit.Kind != LanguageEmitKind.PTX || !IntrinsicEmitter.SupportsInlinePTX)
        {
            throw emit.Location.GetNotSupportedException(
                ErrorMessages.NotSupportedInlinePTX,
                GetInlinePTXString(emit));
        }

        // Asm statements number their outputs before their inputs, while the
        // arguments of CudaAsm.EmitRef can be outputs in any order
        var operands = new int[emit.Count];
        int numOutputs = 0;
        for (int i = 0; i < emit.Count; ++i)
        {
            if (IsInlinePTXOutput(emit, i))
                operands[i] = numOutputs++;
        }
        for (int i = 0, operand = numOutputs; i < emit.Count; ++i)
        {
            if (!IsInlinePTXOutput(emit, i))
                operands[i] = operand++;
        }

        var declarations = new StringBuilder();
        var outputs = new StringBuilder();
        var inputs = new StringBuilder();
        var stores = new StringBuilder();
        for (int i = 0; i < emit.Count; ++i)
        {
            var argument = emit.GetValue<Value>(i);
            var text = EmitIOArgument(argument);
            if (!emit.UsingRefParams && !IsInlinePTXOutput(emit, i))
            {
                var inputType = argument.Type is PointerType
                    ? BasicValueType.Int64
                    : argument.BasicValueType;
                var (constraint, registerType) =
                    GetInlinePTXRegister(emit, i, inputType);
                var input = argument.Type is PointerType
                    ? $"({registerType}){text}"
                    : GetInlinePTXInput(
                        text,
                        inputType,
                        emit.ArgumentTypes[i],
                        registerType);
                inputs.Append(inputs.Length > 0 ? ", " : " ");
                inputs.Append($"\"{constraint}\"({input})");
                continue;
            }

            if (argument.Type is not PointerType { ElementType: PrimitiveType target })
            {
                throw emit.Location.GetNotSupportedException(
                    ErrorMessages.NotSupportedInlinePTXFormatArgumentType,
                    GetInlinePTXString(emit),
                    emit.ArgumentTypeNames[i]);
            }
            var (targetConstraint, targetType) =
                GetInlinePTXRegister(emit, i, target.BasicValueType);
            var targetValue = GetInlinePTXInput(
                $"*{text}",
                target.BasicValueType,
                emit.ArgumentTypes[i],
                targetType);
            if (!IsInlinePTXOutput(emit, i))
            {
                inputs.Append(inputs.Length > 0 ? ", " : " ");
                inputs.Append($"\"{targetConstraint}\"({targetValue})");
                continue;
            }

            var temporary = $"_ptx{i.ToString(CultureInfo.InvariantCulture)}";
            var value = target.BasicValueType switch
            {
                BasicValueType.Int1 => $"{temporary} != 0",
                BasicValueType.Float16 => $"__ushort_as_half({temporary})",
                _ => $"({typeEmitter.GetTypeName(target)}){temporary}",
            };
            bool isInput = emit.Directions[i].HasFlag(EmitParameterDirection.In);
            declarations.Append(isInput
                ? $"{targetType} {temporary} = {targetValue}; "
                : $"{targetType} {temporary}; ");
            outputs.Append(outputs.Length > 0 ? ", " : " ");
            outputs.Append(
                $"\"{(isInput ? '+' : '=')}{targetConstraint}\"({temporary})");
            stores.Append($" *{text} = {value};");
        }

        // The memory clobber keeps memory operations in program order
        var code = GetInlinePTXString(emit, operands);
        var statement = $"asm volatile({FormatStringLiteral(code)} :" +
            $"{outputs} :{inputs} : \"memory\");";
        return declarations.Length > 0
            ? $"{{ {declarations}{statement}{stores} }}"
            : statement;
    }

    /// <summary>
    /// Returns the given input of an inline PTX statement converted to the type
    /// of the register it is passed in. The 8-bit integers of the backend are
    /// signed, so unsigned ones are zero-extended explicitly.
    /// </summary>
    private static string GetInlinePTXInput(
        string text,
        BasicValueType type,
        ArithmeticBasicValueType managedType,
        string registerType) =>
        type switch
        {
            BasicValueType.Int1 => $"({registerType}){text}",
            BasicValueType.Int8 => managedType == ArithmeticBasicValueType.UInt8
                ? $"(unsigned short)(unsigned char){text}"
                : $"(short){text}",
            BasicValueType.Float16 => $"__half_as_ushort({text})",
            _ => text,
        };

    /// <summary>
    /// Returns true if the given argument of an inline PTX statement is an
    /// output.
    /// </summary>
    private static bool IsInlinePTXOutput(LanguageEmitValue emit, int argument) =>
        emit.Directions[argument].HasFlag(EmitParameterDirection.Out);

    /// <summary>
    /// Returns the operand constraint of an inline PTX operand and the type of
    /// the register it is passed in. PTX has no 8-bit or predicate registers:
    /// 8-bit values are passed in 16-bit registers and booleans in 32-bit ones.
    /// </summary>
    private static (string Constraint, string RegisterType) GetInlinePTXRegister(
        LanguageEmitValue emit,
        int argument,
        BasicValueType type) =>
        type switch
        {
            BasicValueType.Int1 or BasicValueType.Int32 => ("r", "unsigned int"),
            BasicValueType.Int8 or BasicValueType.Int16 or BasicValueType.Float16 =>
                ("h", "unsigned short"),
            BasicValueType.Int64 => ("l", "unsigned long long"),
            BasicValueType.Float32 => ("f", "float"),
            BasicValueType.Float64 => ("d", "double"),
            _ => throw emit.Location.GetNotSupportedException(
                ErrorMessages.NotSupportedInlinePTXFormatArgumentType,
                GetInlinePTXString(emit),
                emit.ArgumentTypeNames[argument]),
        };

    /// <summary>
    /// Returns the PTX code of an inline PTX statement as written in the
    /// kernel, with <c>%n</c> referring to the n-th argument and <c>%%</c>
    /// standing for <c>%</c>, which is also the syntax of asm statements. If
    /// operand numbers are given, <c>%n</c> refers to the operand of the n-th
    /// argument instead.
    /// </summary>
    private static string GetInlinePTXString(
        LanguageEmitValue emit,
        int[]? operands = null)
    {
        var result = new StringBuilder();
        foreach (var expression in emit.Expressions)
        {
            if (expression.HasArgument)
            {
                result.Append('%');
                var operand = operands?[expression.Argument] ?? expression.Argument;
                result.Append(operand.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                result.Append(expression.String.AsNotNull().Replace(
                    "%",
                    "%%",
                    StringComparison.Ordinal));
            }
        }
        return result.ToString();
    }

    /// <summary>
    /// Formats the given text as a C string literal. New lines of the
    /// compiling platform are written as <c>\n</c>.
    /// </summary>
    private static string FormatStringLiteral(string text)
    {
        var result = new StringBuilder(text.Length + 2);
        result.Append('"');
        char previous = '\0';
        foreach (char c in text.Replace(
            Environment.NewLine,
            "\n",
            StringComparison.Ordinal))
        {
            switch (c)
            {
                case '"':
                    result.Append("\\\"");
                    break;
                case '\\':
                    result.Append("\\\\");
                    break;
                case '\n':
                    result.Append("\\n");
                    break;
                case '\r':
                    result.Append("\\r");
                    break;
                case '\t':
                    result.Append("\\t");
                    break;
                case '?' when previous == '?':
                    // Prevents trigraphs such as ??/ in C dialects
                    result.Append("\\?");
                    break;
                case < ' ' or '\x7f':
                    result.Append('\\');
                    result.Append(Convert.ToString(c, 8).PadLeft(3, '0'));
                    break;
                default:
                    result.Append(c);
                    break;
            }
            previous = c;
        }
        result.Append('"');
        return result.ToString();
    }

    #endregion
}

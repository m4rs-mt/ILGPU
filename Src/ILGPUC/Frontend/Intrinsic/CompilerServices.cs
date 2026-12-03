// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2024-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompilerServices.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Util;
using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ILGPUC.Frontend.Intrinsic;

partial class Intrinsics
{
    /// <summary>
    /// Initializes arrays.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    private static unsafe Value? RuntimeHelpers_InitializeArray(
        ref InvocationContext context)
    {
        var builder = context.Builder;
        var location = context.Location;

        // Resolve the array data
        var handle = context[1].AsNotNullCast<HandleValue>();
        var fieldInfo = handle.GetHandle<FieldInfo>();
        var value = fieldInfo.GetValue(null).AsNotNull();
        int valueSize = Marshal.SizeOf(value);

        // Load the associated array data
        byte* data = stackalloc byte[valueSize];
        Marshal.StructureToPtr(value, new IntPtr(data), true);

        // Convert unsafe data into target chunks and emit
        // appropriate store instructions
        Value target = builder.CreateArrayToViewCast(location, context[0]).AsNotNull();
        var arrayType = target.Type.AsNotNullCast<ViewType>();
        var elementType = fieldInfo.FieldType.GetElementType().ThrowIfNull();

        // Convert values to IR values
        int elementSize = elementType.SizeOf();
        for (int i = 0, e = valueSize / elementSize; i < e; ++i)
        {
            byte* address = data + elementSize * i;
            var instance =
                Marshal.PtrToStructure(new IntPtr(address), elementType).AsNotNull();

            // Convert element to IR value
            var irValue = builder.CreateValue(location, instance, elementType);
            var targetIndex = builder.CreatePrimitiveValue(location, i);

            // Store element
            builder.CreateStore(
                location,
                builder.CreateLoadElementAddress(
                    location,
                    target,
                    targetIndex),
                irValue);
        }
        return context.Builder.UndefinedValue;
    }

    /// <summary>
    /// Rejects <c>RuntimeHelpers.CreateSpan&lt;T&gt;(RuntimeFieldHandle)</c>,
    /// which the C# compiler calls for spans over constant data of elements
    /// larger than one byte. Its library body asks the runtime for the address
    /// of the data, which kernels cannot do.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    private static Value? RuntimeHelpers_CreateSpan(ref InvocationContext context) =>
        throw context.Location.GetNotSupportedException(
            ErrorMessages.NotSupportedSpanTable);

    /// <summary>
    /// Converts basic reinterpret casts.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    private static Value? Unsafe_As(ref InvocationContext context)
    {
        var location = context.Location;
        var sourceValue = context[0];
        var methodReturnType = context.ModuleBuilder.CreateType(
            context.Method.GetReturnType()).AsNotNullCast<PointerType>();

        if (sourceValue.Type == methodReturnType)
            return sourceValue;

        // Pointer-to-pointer reinterpret: use PointerCast to change element type
        if (sourceValue.Type is PointerType && methodReturnType is PointerType targetPtr)
            return context.Builder.CreatePointerCast(
                location,
                sourceValue,
                targetPtr.ElementType);

        return context.Builder.CreateConvert(
            location,
            sourceValue,
            methodReturnType,
            ConvertFlags.None);
    }

    /// <summary>
    /// Handles <c>Unsafe.NullRef&lt;T&gt;()</c>, which returns the null
    /// reference. The null reference is null in every address space, unlike the
    /// result of a call of the BCL body, which O0 does not inline.
    /// </summary>
    private static Value? Unsafe_NullRef(ref InvocationContext context) =>
        context.Builder.CreateNull(
            context.Location,
            context.ModuleBuilder.CreateType(context.Method.GetReturnType()));

    /// <summary>
    /// Handles <c>Unsafe.BitCast&lt;TFrom, TTo&gt;(TFrom source)</c>, which
    /// reinterprets the bits of a value as another value type of the same size.
    /// </summary>
    /// <remarks>
    /// The BCL body is not used: it round-trips through memory and depends on
    /// type tests whose shape can change between .NET releases. Following the
    /// .NET contract, both types must be value types of equal managed size.
    /// Types that are identical in the IR (<c>int</c> and <c>uint</c>, an enum
    /// and its underlying type, or <c>T</c> and <c>float</c> once <c>T</c> is
    /// <c>float</c>) pass the value through; floats and integers of the same
    /// width use bit casts; all other value types go through a temporary.
    /// </remarks>
    private static Value? Unsafe_BitCast(ref InvocationContext context)
    {
        var location = context.Location;
        var builder = context.Builder;
        var genericArguments = context.GetMethodGenericArguments();
        var from = genericArguments[0];
        var to = genericArguments[1];

        string? reason = null;
        if (!from.IsValueType || !to.IsValueType)
            reason = "both types must be value types";
        else if (from == typeof(bool) ^ to == typeof(bool))
            reason = "bool has no defined bit representation";
        else if (from.SizeOf() != to.SizeOf())
            reason = $"the sizes differ ({from.SizeOf()} and {to.SizeOf()} bytes)";

        var fromType = context.ModuleBuilder.CreateType(from);
        var toType = context.ModuleBuilder.CreateType(to);
        if (reason is null && fromType.Size != toType.Size)
            reason = "the types have different sizes on the device";
        if (reason is not null)
        {
            throw location.GetNotSupportedException(
                ErrorMessages.NotSupportedBitCast,
                FrontendDisplay.Format(from),
                FrontendDisplay.Format(to),
                reason);
        }

        var source = context[0];
        if (fromType == toType)
            return source;

        if (fromType is PrimitiveType fromPrimitive &&
            toType is PrimitiveType toPrimitive)
        {
            bool fromFloat = fromPrimitive.BasicValueType.IsFloat();
            bool toFloat = toPrimitive.BasicValueType.IsFloat();
            if (fromFloat && !toFloat)
                return builder.CreateFloatAsIntCast(location, source);
            if (!fromFloat && toFloat)
                return builder.CreateIntAsFloatCast(location, source);
        }

        // Reinterpret through a temporary: store, cast the pointer, load
        var temporary = context.CodeGenerator.CreateTempAlloca(fromType);
        builder.CreateStore(location, temporary, source);
        var address = builder.CreatePointerCast(location, temporary, toType);
        return builder.CreateLoad(location, address);
    }

    /// <summary>
    /// Handles <c>System.Runtime.CompilerServices.Unsafe.Add&lt;T&gt;(
    /// ref T source, int elementOffset)</c> and its overloads with native integer
    /// offsets and <c>void*</c> sources.
    /// <para>Primary use case: element access on <c>[InlineArray(N)]</c>
    /// structs (e.g. <c>buffer[2]</c> is compiled to
    /// <c>Unsafe.Add&lt;int&gt;(ref _element0, 2)</c>). Without this handler
    /// the frontend emits an un-lowered <c>MethodCall</c> to
    /// <c>Unsafe.Add</c> which has no loadable body → undefined method
    /// reference in the generated CPU kernel.</para>
    /// </summary>
    private static Value? Unsafe_Add(ref InvocationContext context) =>
        CreateElementOffset(ref context, GetElementOffset(ref context, negate: false));

    /// <summary>
    /// Handles <c>Unsafe.Subtract&lt;T&gt;</c>, which moves a reference or a
    /// pointer back by a number of elements of type <c>T</c>.
    /// </summary>
    /// <remarks>
    /// Offsets are extended to native integers before they are negated, as in
    /// .NET, so that <c>int.MinValue</c> moves the reference forward.
    /// </remarks>
    private static Value? Unsafe_Subtract(ref InvocationContext context) =>
        CreateElementOffset(ref context, GetElementOffset(ref context, negate: true));

    /// <summary>
    /// Returns the offset of an <c>Unsafe.Add</c>, <c>Unsafe.Subtract</c>,
    /// <c>Unsafe.AddByteOffset</c> or <c>Unsafe.SubtractByteOffset</c> call (in
    /// elements or bytes) as an integer, negated for the subtractions. Native
    /// integers are pointers in the IR: casts of integers (such as
    /// <c>(nint)i</c>) are unwrapped, and other native integers (parameters,
    /// phis, results of calls and of native integer arithmetic) are converted
    /// into integers. Integers below native size are sign-extended, as the
    /// <c>conv.i</c> of a cast to <c>nint</c> or <c>nuint</c> does, while
    /// <c>conv.u</c> extends them before the cast.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <param name="negate">True to move backward.</param>
    private static Value GetElementOffset(
        ref InvocationContext context,
        bool negate)
    {
        var location = context.Location;
        var builder = context.Builder;
        var intPointerType = context.ModuleBuilder.IntPointerType;
        var offset = context[1];
        if (offset is IntAsPointerCast cast)
        {
            offset = cast.Source;
        }
        else if (offset.Type is PointerType)
        {
            offset = context.CodeGenerator.CreateConversion(
                offset,
                intPointerType,
                ConvertFlags.None);
        }
        if (!negate)
            return offset;

        // Negate constants at compile time, and keep those that fit 32 bits as
        // 32-bit offsets, as GetMoveIndex does
        if (offset is PrimitiveValue
            {
                BasicValueType: BasicValueType.Int32 or BasicValueType.Int64
            } constant)
        {
            long value = constant.BasicValueType == BasicValueType.Int32
                ? constant.Int32Value
                : constant.Int64Value;
            long negated = unchecked(-value);
            return negated is >= int.MinValue and <= int.MaxValue
                ? builder.CreatePrimitiveValue(location, (int)negated)
                : builder.CreatePrimitiveValue(location, negated);
        }

        // Negate on native integers, as int.MinValue overflows on 32 bits
        if (offset.BasicValueType == BasicValueType.Int32)
        {
            offset = builder.CreateConvert(
                location,
                offset,
                intPointerType,
                ConvertFlags.None).AsNotNull();
        }
        return builder.CreateArithmetic(
            location,
            offset,
            UnaryArithmeticKind.Neg).AsNotNull();
    }

    /// <summary>
    /// Handles <c>Unsafe.AddByteOffset&lt;T&gt;</c>, which moves a reference by a
    /// number of bytes.
    /// </summary>
    private static Value? Unsafe_AddByteOffset(ref InvocationContext context) =>
        CreateByteOffset(ref context, GetElementOffset(ref context, negate: false));

    /// <summary>
    /// Handles <c>Unsafe.SubtractByteOffset&lt;T&gt;</c>, which moves a reference
    /// back by a number of bytes.
    /// </summary>
    private static Value? Unsafe_SubtractByteOffset(ref InvocationContext context) =>
        CreateByteOffset(ref context, GetElementOffset(ref context, negate: true));

    /// <summary>
    /// Computes the address of the source reference of
    /// <c>Unsafe.AddByteOffset&lt;T&gt;</c> or
    /// <c>Unsafe.SubtractByteOffset&lt;T&gt;</c> moved by a number of bytes.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <param name="offset">The byte offset.</param>
    private static Value? CreateByteOffset(
        ref InvocationContext context,
        Value? offset)
    {
        var location = context.Location;
        var builder = context.Builder;
        var source = context[0];
        var pointerType = source.Type.AsNotNullCast<PointerType>();
        var bytes = builder.CreatePointerCast(
            location,
            source,
            context.ModuleBuilder.GetPrimitiveType(BasicValueType.Int8));
        var address = builder.CreateLoadElementAddress(location, bytes, offset);
        return builder.CreatePointerCast(
            location,
            address,
            pointerType.ElementType);
    }

    /// <summary>
    /// Handles <c>Unsafe.AreSame&lt;T&gt;(ref readonly T left, ref readonly T
    /// right)</c>, which compares the addresses of two references, as
    /// <c>ceq</c> does. Without generic pointers, the comparison of references
    /// into different address spaces is reported like other pointer
    /// comparisons.
    /// </summary>
    private static Value? Unsafe_AreSame(ref InvocationContext context) =>
        context.CodeGenerator.CreateCompare(
            context[0],
            context[1],
            CompareKind.Equal,
            CompareFlags.None);

    /// <summary>
    /// Handles <c>Unsafe.SkipInit&lt;T&gt;(out T value)</c>, which leaves the
    /// value uninitialized and generates no code.
    /// </summary>
    private static Value? Unsafe_SkipInit(ref InvocationContext context) => null;

    /// <summary>
    /// Computes the address of the source of <c>Unsafe.Add&lt;T&gt;</c> or
    /// <c>Unsafe.Subtract&lt;T&gt;</c> moved by a number of elements of type
    /// <c>T</c>. Untyped pointers (<c>void*</c>) are moved by elements of
    /// <c>T</c> as well, not by bytes.
    /// </summary>
    /// <param name="context">The current invocation context.</param>
    /// <param name="offset">The element offset.</param>
    private static Value? CreateElementOffset(
        ref InvocationContext context,
        Value? offset)
    {
        var location = context.Location;
        var builder = context.Builder;
        var source = context[0];
        if (!context.Method.GetParameters()[0].ParameterType.IsPointer)
            return builder.CreateLoadElementAddress(location, source, offset);

        var pointerType = source.Type.AsNotNullCast<PointerType>();
        var elementType = context.ModuleBuilder.CreateType(
            context.GetMethodGenericArguments()[0]);
        var element = builder.CreatePointerCast(location, source, elementType);
        var address = builder.CreateLoadElementAddress(location, element, offset);
        return builder.CreatePointerCast(
            location,
            address,
            pointerType.ElementType);
    }

    /// <summary>
    /// Handles <c>Unsafe.AsRef&lt;T&gt;(ref readonly T source)</c>, which returns
    /// the same reference as a writable one, and
    /// <c>Unsafe.AsRef&lt;T&gt;(void* source)</c>, which converts the pointer
    /// into a reference.
    /// </summary>
    private static Value? Unsafe_AsRef(ref InvocationContext context) =>
        context.Method.GetParameters()[0].ParameterType.IsPointer
            ? context.CodeGenerator.CreateConversion(
                context[0],
                context.ModuleBuilder.CreateType(context.Method.GetReturnType()),
                ConvertFlags.None)
            : context[0];

    /// <summary>
    /// Handles <c>Unsafe.AsPointer&lt;T&gt;(ref T value)</c>, which converts the
    /// reference into a pointer to the same element, as <c>conv.u</c> does.
    /// </summary>
    private static Value? Unsafe_AsPointer(ref InvocationContext context) =>
        context.CodeGenerator.CreateConversion(
            context[0],
            context.ModuleBuilder.CreateType(context.Method.GetReturnType()),
            ConvertFlags.None);
}

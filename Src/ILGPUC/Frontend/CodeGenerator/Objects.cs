// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Objects.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Util;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ILGPUC.Frontend;

partial class CodeGenerator
{
    /// <summary>
    /// Creates the error for a use of a class type that kernels do not support,
    /// such as creating or boxing an object, or a parameter, a local variable or
    /// a field of such a type. It is reported at the current location and names
    /// this method; a helper method that fails with it is only reported if a
    /// call to it survives optimization, like other code generation errors.
    /// </summary>
    /// <param name="reason">The description of the unsupported use.</param>
    /// <returns>The error to throw.</returns>
    private KernelCompilationException GetClassTypeException(string reason) =>
        new(
            KernelDiagnostic.UnsupportedConstructId,
            string.Format(
                ErrorMessages.KernelDiagnosticUnsupportedClassType,
                Method.GetDisplayName(),
                reason),
            Location)
        {
            IsDeferred = true,
        };

    /// <summary>
    /// Realizes a boxing operation that boxes a value.
    /// </summary>
    /// <remarks>
    /// A boxed value type is never null and its type is known exactly, so the type
    /// tests that consume it (<c>isinst</c>, <c>brtrue</c>, comparisons with
    /// <c>null</c> and <c>GetType()</c>) are folded at compile time. This makes
    /// <c>x is float f</c> and <c>default(T) is float</c> work in generic code,
    /// and removes the branches that do not apply to an instantiation.
    /// </remarks>
    /// <param name="type">The type of the boxed value.</param>
    private void MakeBox(Type type)
    {
        // Delegates created from instance methods of structs box the instance
        int nextIndex = CurrentInstructionIndex + 1;
        if (nextIndex < DisassembledMethod.Count &&
            DisassembledMethod[nextIndex].InstructionType is
                ILInstructionType.LdFunction or ILInstructionType.LdVirtualFunction)
        {
            VerifyNoStructMethodGroup(
                DisassembledMethod[nextIndex].GetArgumentAs<MethodBase>());
        }

        var value = Block.Pop();
        if (!type.IsValueType)
        {
            // Boxing a reference type is a no-op in .NET; kernels have no objects
            throw GetClassTypeException(string.Format(
                ErrorMessages.NotSupportedBoxing,
                FrontendDisplay.Format(type)));
        }
        if (Nullable.GetUnderlyingType(type) is Type underlyingType)
        {
            MakeNullableBox(type, underlyingType, value);
            return;
        }
        var alloca = CreateTempAlloca(value.Type);
        CreateStore(alloca, value);

        // Push the address of the boxed storage as the object reference.
        // MakeUnbox pops this address and reinterprets it as a pointer to
        // the target value type; the subsequent ldobj loads the value. This
        // matches _stackBehavior[Box], which declares (pop 1, push 1).
        _boxedTypes[alloca] = type;
        Block.Push(alloca);
    }

    /// <summary>
    /// Boxes a <see cref="Nullable{T}"/> value as .NET does: a value without a
    /// value boxes to null, and any other value to a box of its underlying value.
    /// </summary>
    /// <remarks>
    /// The reference is the address of the stored underlying value if the value
    /// has one, and null otherwise. Comparisons of the reference with null and
    /// branches on it test the <c>hasValue</c> field instead, see
    /// <see cref="_boxedNullables"/>. A boxed Nullable may be null, so its type
    /// tests are not folded as those of other boxed value types.
    /// </remarks>
    /// <param name="type">The Nullable type.</param>
    /// <param name="underlyingType">The underlying type of the Nullable type.</param>
    /// <param name="value">The value to box.</param>
    private void MakeNullableBox(Type type, Type underlyingType, Value value)
    {
        const BindingFlags FieldFlags = BindingFlags.Instance |
            BindingFlags.Public | BindingFlags.NonPublic;

        // The fields are private members of the BCL: report a runtime whose
        // Nullable differs from the expected layout at the current location
        var hasValueField = type.GetField("hasValue", FieldFlags);
        var valueField = type.GetField("value", FieldFlags);
        if (hasValueField is null ||
            hasValueField.FieldType != typeof(bool) ||
            valueField is null ||
            valueField.FieldType != underlyingType)
        {
            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportedType,
                type);
        }

        var hasValue = Builder.CreateGetField(
            Location,
            value,
            ComputeFieldSpan(value.Type, hasValueField)).AsNotNull();
        var underlyingValue = Builder.CreateGetField(
            Location,
            value,
            ComputeFieldSpan(value.Type, valueField)).AsNotNull();

        var alloca = CreateTempAlloca(underlyingValue.Type);
        CreateStore(alloca, underlyingValue);
        var reference = Builder.CreatePredicate(
            Location,
            hasValue,
            alloca,
            Builder.CreateNull(Location, alloca.Type)).AsNotNull();
        _boxedNullables[reference] = (underlyingType, hasValue);
        Block.Push(reference);
    }

    /// <summary>
    /// Returns true if the instruction at the given IL offset is part of a loop,
    /// which is the case if a backward branch jumps over it. This
    /// over-approximates loops that are left again.
    /// </summary>
    /// <param name="offset">The IL offset of the instruction.</param>
    private bool IsInLoop(int offset)
    {
        if (_loopRanges is null)
        {
            _loopRanges = [];
            foreach (var instruction in DisassembledMethod)
            {
                if (instruction.Argument is not ILInstructionBranchTargets targets)
                    continue;
                foreach (int target in targets.GetTargetOffsets())
                {
                    if (target <= instruction.Offset)
                        _loopRanges.Add((target, instruction.Offset));
                }
            }
        }
        foreach (var (start, end) in _loopRanges)
        {
            if (start <= offset && offset <= end)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Gives a box reference that is stored in a local variable that changes in a
    /// loop its own storage.
    /// </summary>
    /// <remarks>
    /// Boxes live in one stack slot per box instruction, which is sound as long as
    /// a box cannot outlive its IL stack slot. A box reference in a local variable
    /// can: in <c>if (first == null) first = b;</c> inside a loop, with
    /// <c>b</c> boxed in every iteration, <c>first</c> must keep the box of the
    /// first iteration, but would see the slot overwritten by the following ones.
    /// Boxes are immutable, so the store copies the box to a stack slot of its
    /// own, which only this store writes to. Locals that are stored once are
    /// assigned in every iteration before they are read and keep a box that comes
    /// directly from a boxing operation. A box they copy from a local that changes
    /// in the loop (<c>object y = x;</c>) is a merge of the box slots of that local,
    /// which the following stores to it overwrite while <c>y</c> is still read, and
    /// is rejected like any other merged box.
    /// </remarks>
    /// <param name="var">The local variable that is stored to.</param>
    /// <param name="box">The box reference to store.</param>
    /// <returns>The box reference to store to the local variable.</returns>
    private Value DetachLoopCarriedBox(VariableRef var, Value box)
    {
        if (var.RefType != VariableRefType.Local ||
            box is NullValue ||
            !IsInLoop(CurrentInstructionOffset))
        {
            return box;
        }
        if (_localStoreCounts.GetValueOrDefault(var.Index) <= 1)
        {
            // A box of a single-store local is shared, but must not alias the box
            // slots of a local that changes in the loop
            if (_boxedTypes.ContainsKey(box) || _boxedNullables.ContainsKey(box))
                return box;
            throw GetClassTypeException(ErrorMessages.NotSupportedBoxInLoop);
        }

        if (_boxedTypes.TryGetValue(box, out var boxedType) &&
            box.Type is PointerType)
        {
            var copy = CopyBoxStorage(box);
            _boxedTypes[copy] = boxedType;
            return copy;
        }
        if (_boxedNullables.TryGetValue(box, out var boxedNullable))
        {
            // The reference selects the storage of the underlying value if the
            // value has one, see MakeNullableBox
            var storage = box is Predicate predicate ? predicate.TrueValue : box;
            if (storage.Type is not PointerType)
                return box;
            var copy = CopyBoxStorage(storage);
            var reference = Builder.CreatePredicate(
                Location,
                boxedNullable.HasValue,
                copy,
                Builder.CreateNull(Location, copy.Type)).AsNotNull();
            _boxedNullables[reference] = boxedNullable;
            return reference;
        }

        // A box reference that control flow merges with other values has no known
        // storage to copy
        throw GetClassTypeException(ErrorMessages.NotSupportedBoxInLoop);
    }

    /// <summary>
    /// Copies the value in the given box storage to a new stack slot.
    /// </summary>
    /// <param name="storage">The address of the storage of a box.</param>
    /// <returns>The address of the new stack slot.</returns>
    private Value CopyBoxStorage(Value storage)
    {
        var value = Builder.CreateLoad(Location, storage).AsNotNull();
        var copy = CreateTempAlloca(value.Type);
        CreateStore(copy, value);
        return copy;
    }

    /// <summary>
    /// Realizes an unboxing operation that unboxes a previously boxed value.
    /// </summary>
    /// <param name="type">The target type.</param>
    private void MakeUnbox(Type type)
    {
        if (type == null || !type.IsValueType)
            throw Location.GetInvalidOperationException();
        var address = Block.Pop();
        if (Nullable.GetUnderlyingType(type) is not null)
        {
            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportedUnboxNullable,
                FrontendDisplay.Format(type));
        }

        // Unboxing null or a box of another type throws in .NET
        if (address is NullValue)
            throw GetReachableThrowException("NullReferenceException");
        var boxedType = _boxedTypes.TryGetValue(address, out var exactType)
            ? exactType
            : _boxedNullables.TryGetValue(address, out var boxedNullable)
                ? boxedNullable.Type
                : null;
        if (boxedType is not null && !IsUnboxCompatible(boxedType, type))
        {
            throw GetReachableThrowException("InvalidCastException");
        }
        if (address.Type is not PointerType)
            throw Location.GetInvalidOperationException();

        // IL unbox pushes a managed pointer to the value stored inside the
        // box (MakeBox pushes the address of the boxed storage). The
        // disassembler lowers unbox.any into unbox + ldobj, so the actual
        // value load happens in MakeLoadObject.
        var typeNode = ModuleBuilder.CreateType(type);
        Block.Push(CreateConversion(
            address,
            ModuleBuilder.CreatePointerType(typeNode, MemoryAddressSpace.Generic),
            ConvertFlags.None));
    }

    /// <summary>
    /// Realizes a new-object operation that creates a new instance of a specified
    /// type.
    /// </summary>
    /// <param name="method">The target method.</param>
    private void MakeNewObject(MethodBase method)
    {
        var constructor = method as ConstructorInfo ??
            throw Location.GetInvalidOperationException();

        // The extra arguments of a constructor with a variable argument list
        // would stay on the stack, where they would be taken for its arguments
        if (constructor.CallingConvention.HasFlag(CallingConventions.VarArgs))
            MakeArgList(constructor);

        var type = constructor.DeclaringType.AsNotNull();

        // Creating an exception means the code throws, which kernels cannot do.
        // Report it here, before the class-type check below would reject the
        // exception type with a less helpful message.
        if (typeof(Exception).IsAssignableFrom(type))
        {
            // Code generation continues, so that other errors in the method are
            // found; the exception object is never used for anything but a throw
            DeferThrow(GetReachableThrowException(FrontendDisplay.Format(type)));
            for (int i = 0; i < constructor.GetParameters().Length; ++i)
                Block.Pop();
            Block.Push(Builder.UndefinedValue);
            return;
        }

        // Multidimensional arrays of delegates are not supported
        if (type.IsArray)
            VerifyNoDelegateArray(type.GetElementType()!);

        // Dispatch class types to specialized handlers. Multidimensional arrays
        // are created by their constructor intrinsic, which stores the new array
        // to the address it receives, like the constructor of a value type.
        if (type.IsClass && !type.IsValueType && !type.IsArray)
        {
            if (typeof(Delegate).IsAssignableFrom(type))
            {
                MakeNewDelegate(constructor);
                return;
            }
            if (type.IsSealed ||
                type.IsDefined(typeof(CompilerGeneratedAttribute), false))
            {
                MakeNewClosureObject(constructor, type);
                return;
            }
            throw GetClassTypeException(string.Format(
                ErrorMessages.NotSupportedClassType,
                type));
        }

        VerifyNoNumericOperation(constructor);
        var typeNode = ModuleBuilder.CreateType(type);
        var alloca = CreateTempAlloca(typeNode);

        var value = Builder.CreateNull(Location, typeNode);
        CreateStore(alloca, value);

        // Invoke constructor for type
        var delegateArguments = PeekDelegateArguments(constructor);
        var values = Block.PopMethodArgs(Location, method, alloca);
        CreateCall(constructor, ref values, delegateArguments);

        // Push created instance on the stack
        Block.Push(CreateLoad(
            alloca,
            typeNode,
            ConvertFlags.None));
    }

    /// <summary>
    /// Realizes a newobj instruction for a sealed or compiler-generated class
    /// (closure class). The object is allocated as a module-level Global in
    /// Local (per-thread stack) memory.
    /// </summary>
    /// <param name="ctor">The constructor to invoke.</param>
    /// <param name="type">The class type being instantiated.</param>
    private void MakeNewClosureObject(ConstructorInfo ctor, Type type)
    {
        // Build the struct layout for the closure class
        var closureStructType = ModuleBuilder.CreateClassStructureType(type);

        // Allocate a module-level Global in Local (per-thread) memory
        var global = ModuleBuilder.CreateGlobalDirect(
            Location,
            closureStructType,
            MemoryAddressSpace.Local,
            rawArrayLength: new PrimitiveValueBox(BasicValueType.Int32, 1L),
            rawValueInitializer: new PrimitiveValueBox(BasicValueType.Int32, 0L));

        if (global is null)
            throw Location.GetInvalidOperationException();

        // Create a GCInit node in the current block that marks where this managed
        // object enters existence.  LowerGCInit will validate (no-loop) and lower it.
        var gcInit = Builder.CreateGCInit(Location, global)
            ?? throw Location.GetInvalidOperationException();

        // Invoke the constructor (pops ctor args from stack, passes gcInit as 'this')
        var delegateArguments = PeekDelegateArguments(ctor);
        var values = Block.PopMethodArgs(Location, ctor, gcInit);
        CreateCall(ctor, ref values, delegateArguments);

        // Push the pointer (reference semantics: push the GCInit itself)
        Block.Push(gcInit);
    }

    /// <summary>
    /// Realizes a newobj Delegate.ctor instruction. Instead of creating a real
    /// delegate object, we push the closure pointer converted to the delegate type
    /// as the delegate handle and record the handle → lambda-method association.
    /// </summary>
    /// <param name="ctor">The Delegate constructor being invoked.</param>
    private void MakeNewDelegate(ConstructorInfo ctor)
    {
        // Stack top: IntPtr placeholder (from ldftn), below it: closure pointer
        Block.Pop();  // discard the IntPtr placeholder pushed by MakeLdFunction
        var closurePtr = Block.Pop();  // the closure object (Global pointer)

        var method = _pendingLdFunctionMethod
            ?? throw Location.GetInvalidOperationException();
        _pendingLdFunctionMethod = null;

        // All lambdas and local functions capturing variables of the same scope
        // share one closure object, so the closure pointer cannot identify the
        // delegate: each delegate gets its own handle, the closure pointer
        // converted to the delegate type, which refers to the same object. The
        // handles of non-capturing lambdas already have the delegate type, and
        // each of them is a null value of its own.
        var handle = CreateConversion(
            closurePtr,
            ModuleBuilder.DelegateType,
            ConvertFlags.None);
        _delegateTable[handle] = method;

        // Push the delegate handle (type-erased)
        Block.Push(handle);
    }

    /// <summary>
    /// Realizes a managed-object initialization.
    /// </summary>
    /// <param name="type">The target type.</param>
    private void MakeInitObject(Type type)
    {
        if (type == null)
            throw Location.GetInvalidOperationException();

        var address = Block.Pop();
        var typeNode = ModuleBuilder.CreateType(type);
        var value = Builder.CreateNull(Location, typeNode);
        CreateStore(address, value);
    }

    /// <summary>
    /// Returns true if a boxed <paramref name="boxedType"/> can be unboxed as
    /// <paramref name="type"/>: the same type, or an enum and its underlying type
    /// (or two enums with the same underlying type), as the CLR allows.
    /// </summary>
    private static bool IsUnboxCompatible(Type boxedType, Type type)
    {
        static Type Underlying(Type t) => t.IsEnum ? t.GetEnumUnderlyingType() : t;
        return boxedType == type || Underlying(boxedType) == Underlying(type);
    }

    /// <summary>
    /// Realizes an is-instance instruction. Only boxed value types are supported,
    /// whose type is known at compile time: the result is the boxed value if its
    /// type is assignable to <paramref name="type"/>, and null otherwise.
    /// </summary>
    /// <param name="type">The target type.</param>
    private void MakeIsInstance(Type type)
    {
        VerifyNoDelegateCast(type, "is");
        var value = Block.Pop();
        if (Nullable.GetUnderlyingType(type) is not null ||
            !_boxedTypes.TryGetValue(value, out var boxedType))
        {
            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportedIsInstance,
                FrontendDisplay.Format(type));
        }

        if (type.IsAssignableFrom(boxedType))
            Block.Push(value);
        else
            LoadNull();
    }

    /// <summary>
    /// Realizes a cast-class instruction, which is not supported.
    /// </summary>
    /// <param name="type">The target type.</param>
    private void MakeCastClass(Type type)
    {
        VerifyNoDelegateCast(type, "cast to");
        throw Location.GetNotSupportedException(
            ErrorMessages.NotSupportedInstruction,
            $"castclass {type}",
            Method.Name);
    }

    /// <summary>
    /// Realizes a throw or rethrow instruction. Both are only supported in code
    /// that is removed at compile time, so reaching one is an error.
    /// </summary>
    /// <param name="isRethrow">True for a rethrow, which has no operand.</param>
    private void MakeThrow(bool isRethrow)
    {
        DeferThrow(GetReachableThrowException(
            isRethrow ? "the current exception" : "an exception"));
        if (!isRethrow)
            Block.Pop();
    }

    /// <summary>
    /// Realizes an instruction that leaves a try block, which kernels cannot
    /// execute: they do not support exception handling. A method with several
    /// try blocks is reported at the try block of the first leave reached.
    /// </summary>
    private void MakeExceptionHandling() =>
        throw GetExceptionHandlingException(CurrentInstructionIndex);

    /// <summary>
    /// Creates the error for exception handling in the current method, located
    /// at the innermost try block whose try block, filter or handler contains
    /// the given instruction, or at the current location if there is none.
    /// </summary>
    /// <param name="instructionIndex">The index of the instruction.</param>
    private InternalCompilerException GetExceptionHandlingException(
        int instructionIndex)
    {
        int regionStart = -1;
        var location = Location;
        void Include(
            int start,
            int end,
            int tryStart,
            int tryLength,
            FinallyClause? finallyClause)
        {
            if (instructionIndex >= start &&
                instructionIndex < end &&
                start > regionStart)
            {
                regionStart = start;
                location = GetTryLocation(tryStart, tryLength, finallyClause);
            }
        }
        foreach (var clause in DisassembledMethod.CatchClauses.Span)
        {
            int tryStart = clause.TryStart;
            int tryLength = clause.TryLength;
            Include(tryStart, tryStart + tryLength, tryStart, tryLength, null);
            if (clause.FilterBlock is int filterStart)
            {
                Include(
                    filterStart,
                    clause.HandlerStart,
                    tryStart,
                    tryLength,
                    null);
            }
            Include(
                clause.HandlerStart,
                clause.HandlerStart + clause.HandlerLength,
                tryStart,
                tryLength,
                null);
        }
        foreach (var clause in DisassembledMethod.FinallyClauses.Span)
        {
            Include(
                clause.TryStart,
                clause.TryStart + clause.TryLength,
                clause.TryStart,
                clause.TryLength,
                clause);
        }

        return location.GetNotSupportedException(
            ErrorMessages.NotSupportedExceptionHandling,
            FrontendDisplay.Format(Method));
    }

    /// <summary>
    /// Returns true if the given instruction lies in the filter or the handler
    /// of a catch clause.
    /// </summary>
    /// <param name="instructionIndex">The index of the instruction.</param>
    private bool IsInCatchHandler(int instructionIndex)
    {
        foreach (var clause in DisassembledMethod.CatchClauses.Span)
        {
            // The filter of a catch clause directly precedes its handler
            if (instructionIndex >= (clause.FilterBlock ?? clause.HandlerStart) &&
                instructionIndex < clause.HandlerStart + clause.HandlerLength)
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Returns the location of a try block: its first statement, or the
    /// statement that acquires the resource its finally handler releases. C#
    /// creates such try blocks for using statements, foreach loops and fixed
    /// statements.
    /// </summary>
    /// <param name="tryStart">The first instruction of the try block.</param>
    /// <param name="tryLength">The number of instructions of the try block.</param>
    /// <param name="finallyClause">Its finally clause (if any).</param>
    private Location GetTryLocation(
        int tryStart,
        int tryLength,
        FinallyClause? finallyClause)
    {
        int tryEnd = tryStart + tryLength;
        if (finallyClause is not null)
        {
            var localVariables = Method.GetMethodBody().AsNotNull().LocalVariables;
            int finallyEnd =
                finallyClause.FinallyStart + finallyClause.FinallyLength;
            for (int i = finallyClause.FinallyStart; i < finallyEnd; ++i)
            {
                // Using statements and foreach loops store the resource in a
                // local right before the try block whose finally handler
                // disposes it; other finally handlers may call Dispose too
                var instruction = DisassembledMethod[i];
                if (instruction.Argument is MethodBase
                    {
                        Name: nameof(IDisposable.Dispose)
                    } &&
                    i > finallyClause.FinallyStart &&
                    tryStart > 0)
                {
                    var receiver = DisassembledMethod[i - 1];
                    var resource = DisassembledMethod[tryStart - 1];
                    if (resource.InstructionType == ILInstructionType.Stloc &&
                        receiver.InstructionType is ILInstructionType.Ldloc or
                            ILInstructionType.Ldloca &&
                        receiver.GetArgumentAs<int>() ==
                            resource.GetArgumentAs<int>())
                    {
                        return resource.Location;
                    }
                }

                // Fixed statements pin their variable at the start of the try
                // block whose finally handler releases it, before their own
                // statement
                if (instruction.InstructionType != ILInstructionType.Stloc)
                    continue;
                int pinned = instruction.GetArgumentAs<int>();
                if (!localVariables[pinned].IsPinned)
                    continue;
                for (int j = tryStart; j + 1 < tryEnd; ++j)
                {
                    var store = DisassembledMethod[j];
                    if (store.InstructionType == ILInstructionType.Stloc &&
                        store.GetArgumentAs<int>() == pinned)
                    {
                        return DisassembledMethod[j + 1].Location;
                    }
                }
            }
        }

        // C# has no sequence point for the try keyword: debug builds start the
        // try block with a nop at its opening brace, release builds with its
        // first statement, at which both report it
        int first = DisassembledMethod.FindStatement(tryStart, tryEnd - 1);

        // A while loop as the first statement starts with a jump to its
        // condition, which has no sequence point of its own
        var firstInstruction = DisassembledMethod[first];
        if (firstInstruction.InstructionType == ILInstructionType.Br)
        {
            int target = firstInstruction
                .GetArgumentAs<ILInstructionBranchTargets>()
                .GetTargetOffsets()[0];
            for (int i = first + 1; i < tryEnd; ++i)
            {
                if (DisassembledMethod[i].Offset == target)
                    return DisassembledMethod[i].Location;
            }
        }
        return firstInstruction.Location;
    }

    /// <summary>
    /// Creates the error for a throw that is reachable in the current method.
    /// </summary>
    /// <param name="exceptionType">Describes the thrown exception.</param>
    private InternalCompilerException GetReachableThrowException(
        string exceptionType)
    {
        var message = string.Format(
            ErrorMessages.NotSupportedExceptionThrow,
            exceptionType,
            FrontendDisplay.Format(Method));

        // A throw often stays reachable because a type test could not be decided
        // at compile time; name the calls that could not be evaluated, and why
        foreach (var (method, reason) in EvaluationFailures)
        {
            message += $". '{FrontendDisplay.Format(method)}' was not evaluated " +
                $"at compile time: {reason}";
        }
        return Location.GetException(new ReachableThrowException(message));
    }

    /// <summary>
    /// Realizes an indirect load instruction.
    /// </summary>
    /// <param name="type">The target type.</param>
    private void MakeLoadObject(Type type)
    {
        var address = Block.Pop();

        // ldind.ref loads the reference stored at the address, such as a
        // delegate passed by reference
        if (type == typeof(object) &&
            address.Type is PointerType { ElementType: PointerType })
        {
            Block.Push(Builder.CreateLoad(Location, address));
            RecordDelegateOrigin(
                ErrorMessages.KernelDiagnosticDelegateLoadedThroughReference);
            return;
        }

        // ldind.ref loads an array stored at the address, such as an array
        // field updated with ??=
        if (type == typeof(object) &&
            address.Type is PointerType { ElementType: ArrayType })
        {
            Block.Push(Builder.CreateLoad(Location, address));
            return;
        }

        var targetElementType = ModuleBuilder.CreateType(type);
        Block.Push(CreateLoad(
            address,
            targetElementType,
            type.ToTargetUnsignedFlags()));
        RecordDelegateOrigin(
            type,
            ErrorMessages.KernelDiagnosticDelegateLoadedThroughReference);
    }

    /// <summary>
    /// Realizes an indirect store instruction.
    /// </summary>
    /// <param name="type">The target type.</param>
    private void MakeStoreObject(Type type)
    {
        // stind.ref stores an array to the address, such as a null array or an
        // array field updated with ??=
        var addressRef = new VariableRef(
            Block.StackCounter - 2,
            VariableRefType.Stack);
        if (type == typeof(object) &&
            Block.GetValue(addressRef).Type is PointerType
            {
                ElementType: ArrayType arrayType
            })
        {
            var array = Block.Pop(arrayType, ConvertFlags.None);
            CreateStore(Block.Pop(), array);
            return;
        }

        var typeNode = ModuleBuilder.CreateType(type);
        var value = Block.Pop(typeNode, ConvertFlags.None);
        var address = Block.Pop();
        CreateStore(address, value);
    }

    /// <summary>
    /// Loads the size of the type (in bytes).
    /// </summary>
    /// <param name="type">The target type.</param>
    private void LoadSizeOf(Type type)
    {
        // Pushes the size, in bytes, of a supplied value type onto the evaluation
        // stack.
        //
        // For a reference type, the size returned is the size of a reference value
        // of the corresponding type (4 bytes on 32-bit systems), not the size of the
        // data stored in objects referred to by the reference value. A generic type
        // parameter can be used only in the body of the type or method that defines
        // it. When that type or method is instantiated, the generic type parameter
        // is replaced by a value type or reference type.
        if (type.IsValueType)
        {
            Load(type.SizeOf());
        }
        else
        {
            var pointerSize = ModuleBuilder.TargetPlatform.Is64Bit() ? 8 : 4;
            Load(pointerSize);
        }
    }
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Calls.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.Frontend.Intrinsic;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Util;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;

namespace ILGPUC.Frontend;

#pragma warning disable CA1031 // Do not catch general exception types

partial class CodeGenerator
{
    /// <summary>
    /// Creates a call instruction to the given method with the given arguments.
    /// </summary>
    /// <param name="method">The target method to invoke.</param>
    /// <param name="arguments">The call arguments.</param>
    /// <param name="delegateArguments">
    /// The delegate arguments, if the method has delegate parameters (see
    /// <see cref="PeekDelegateArguments"/>).
    /// </param>
    private void CreateCall(
        MethodBase method,
        ref ValueBuilderList arguments,
        DelegateArguments? delegateArguments = null)
    {
        bool isConstrainedCall = _isConstrainedCall;
        _isConstrainedCall = false;
        VerifyNoArraySpan(method);

        // Members without a kernel implementation become calls to an external
        // method, which is a compile error if the call remains after optimization
        if (Intrinsics.IsUnsupportedMethod(method))
        {
            var unsupported = Builder.CreateCall(
                Location,
                GetMethod(method),
                ref arguments);
            MakeCallReturnValue(method, unsupported);
            return;
        }

        // Try to implement the current intrinsic right now by generating IR code
        var intrinsicContext = new InvocationContext(
            this,
            Location,
            Block,
            Method,
            method,
            ref arguments);
        if (Intrinsics.TryGenerateCode(ref intrinsicContext, out var result))
        {
            // The method has already been implemented in IR code. We now have to map
            // the return value to the method return value handle
            result ??= Builder.UndefinedValue;
            MakeCallReturnValue(method, result);
        }
        else if (TryEvaluateCall(method, ref arguments, isConstrainedCall))
        {
            // The call was evaluated at compile time; its constant result has
            // been pushed, and the callee is not compiled for this call site
        }
        else if (delegateArguments is null)
        {
            // Targets of constrained calls are resolved only here, so the frontend
            // has not mapped them to their remapping: call the remapping directly
            var target = GetMethod(isConstrainedCall ? intrinsicContext.Method : method);
            result = Builder.CreateCall(Location, target, ref arguments);

            // Setup result
            MakeCallReturnValue(method, result);
        }
        else
        {
            result = CreateSpecializedCall(method, ref arguments, delegateArguments);

            // Setup result
            MakeCallReturnValue(method, result);
        }
    }

    /// <summary>
    /// Returns the type without kernel operations that the given method computes
    /// with: <see cref="Int128"/>, <see cref="UInt128"/> or <see cref="decimal"/>
    /// if it is a member of one of these types, such as a constructor, an operator
    /// or a conversion, or a library method converting from or to them, such as
    /// a conversion of <see cref="Half"/>.
    /// </summary>
    /// <param name="method">The called method.</param>
    /// <returns>The type, or null if the method may be called in kernels.</returns>
    private static Type? GetUnsupportedNumericType(MethodBase method)
    {
        static bool IsUnsupported(Type? type) =>
            type == typeof(Int128) ||
            type == typeof(UInt128) ||
            type == typeof(decimal);

        if (IsUnsupported(method.DeclaringType))
            return method.DeclaringType;
        // The constructors and element accessors of multidimensional arrays are
        // provided by the runtime without metadata, and only store and copy
        // their elements
        if (method.Module.Assembly != typeof(object).Assembly ||
            method.DeclaringType is { IsArray: true })
        {
            return null;
        }

        // Library methods that only pass values of a type argument through,
        // such as Unsafe.As<T>, take the type argument in their definitions
        var definition = method.Module.ResolveMethod(method.MetadataToken)
            ?? method;
        if (definition is MethodInfo { ReturnType: var returnType } &&
            IsUnsupported(returnType))
        {
            return returnType;
        }
        foreach (var parameter in definition.GetParameters())
        {
            var parameterType = parameter.ParameterType;
            if (parameterType.IsByRef)
                parameterType = parameterType.GetElementType();
            if (IsUnsupported(parameterType))
                return parameterType;
        }
        return null;
    }

    /// <summary>
    /// Rejects a call that computes with <see cref="Int128"/>,
    /// <see cref="UInt128"/> or <see cref="decimal"/> values, which kernels can
    /// only store and copy (see <see cref="GetUnsupportedNumericType"/>). The call
    /// is reported at its location in code with source locations; in code without
    /// them, such as library code, it fails the calling method, so that a call to
    /// that method that remains after optimization is reported at the call.
    /// </summary>
    /// <param name="method">The called method.</param>
    private void VerifyNoNumericOperation(MethodBase method)
    {
        if (GetUnsupportedNumericType(method) is not { } type)
            return;
        var message = string.Format(
            ErrorMessages.KernelDiagnosticUnsupportedNumericOperation,
            FrontendDisplay.Format(method),
            TypeDisplay.Format(type));
        if (!Location.IsKnown)
            throw Location.GetException(new NotSupportedException(message));
        throw new KernelCompilationException(
            KernelDiagnostic.UnsupportedConstructId,
            message,
            Location);
    }

    /// <summary>
    /// Rejects spans over arrays: the constructors and conversions of spans
    /// that take arrays, <c>MemoryExtensions.AsSpan</c> of arrays and
    /// <c>MemoryMarshal.GetArrayDataReference</c>, through which they reach the
    /// first element. Its library body calls itself, since the JIT replaces
    /// it, so kernels recursed endlessly on the CPU. Like
    /// <see cref="VerifyNoNumericOperation"/>, a call is reported at its
    /// location in code with source locations and fails the calling method in
    /// library code.
    /// </summary>
    /// <param name="method">The called method.</param>
    private void VerifyNoArraySpan(MethodBase method)
    {
        if (!IsArraySpanMethod(method))
            return;
        var message = string.Format(
            ErrorMessages.KernelDiagnosticArraySpan,
            FrontendDisplay.Format(method));
        if (!Location.IsKnown)
            throw Location.GetException(new NotSupportedException(message));
        throw new KernelCompilationException(
            KernelDiagnostic.UnsupportedConstructId,
            message,
            Location);
    }

    /// <summary>
    /// Returns true if the given method creates a span or a reference from an
    /// array (see <see cref="VerifyNoArraySpan"/>).
    /// </summary>
    /// <param name="method">The called method.</param>
    private static bool IsArraySpanMethod(MethodBase method)
    {
        var type = method.DeclaringType;
        if (type == typeof(MemoryMarshal))
            return method.Name == nameof(MemoryMarshal.GetArrayDataReference);

        bool isSpanMember = type is { IsGenericType: true } &&
            (type.GetGenericTypeDefinition() == typeof(Span<>) ||
            type.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>)) &&
            (method is ConstructorInfo || method.Name == "op_Implicit");
        bool isAsSpan = type == typeof(MemoryExtensions) &&
            method.Name == nameof(MemoryExtensions.AsSpan);
        if (!isSpanMember && !isAsSpan)
            return false;
        var parameters = method.GetParameters();
        return parameters.Length > 0 && parameters[0].ParameterType.IsArray;
    }

    /// <summary>
    /// Rejects a call to <see cref="Monitor"/> or <see cref="Lock"/>, which lock
    /// statements use. The variables of their lock objects have unsupported
    /// class types, so calls are found before the variables are set up, also
    /// in code that is not reached.
    /// </summary>
    /// <param name="instructionIndex">The index of the call instruction.</param>
    private void VerifyNoLock(int instructionIndex)
    {
        var instruction = DisassembledMethod[instructionIndex];
        var target = instruction.GetArgumentAs<MethodBase>();
        var type = target.DeclaringType;
        if (type != typeof(Monitor) &&
            type != typeof(Lock) &&
            type != typeof(Lock.Scope))
        {
            return;
        }

        // C# has no sequence point for a lock statement on a Lock: report it at
        // the first statement of its body, the try block that follows the call
        // and the store of its scope
        var location = instruction.Location;
        if (target.Name == nameof(Lock.EnterScope))
        {
            foreach (var clause in DisassembledMethod.FinallyClauses.Span)
            {
                if (clause.TryStart == instructionIndex + 2)
                {
                    location = GetTryLocation(
                        clause.TryStart,
                        clause.TryLength,
                        finallyClause: null);
                }
            }
        }
        throw location.GetNotSupportedException(
            ErrorMessages.NotSupportedLock,
            FrontendDisplay.Format(Method),
            FrontendDisplay.Format(target));
    }

    /// <summary>
    /// Rejects a call of an instance member of <see cref="Array"/> that has no
    /// intrinsic generator, such as <c>Rank</c> or <c>Clone</c>. The receiver of a
    /// call of an <see cref="Array"/> member is an array of any concrete type,
    /// which only the members implemented as intrinsics (such as
    /// <c>GetLength</c>) can use; the others would be compiled from the IL of the
    /// runtime library.
    /// </summary>
    /// <param name="method">The called method.</param>
    private void VerifyArrayMemberIntrinsic(MethodBase method)
    {
        if (method.IsStatic ||
            method.DeclaringType != typeof(Array) ||
            Intrinsics.HasIntrinsicGenerator(method))
        {
            return;
        }
        var message = string.Format(
            ErrorMessages.KernelDiagnosticUnsupportedArrayMember,
            FrontendDisplay.Format(method));
        if (!Location.IsKnown)
            throw Location.GetException(new NotSupportedException(message));
        throw new KernelCompilationException(
            KernelDiagnostic.UnsupportedConstructId,
            message,
            Location);
    }

    /// <summary>
    /// Implements a call return value.
    /// </summary>
    /// <param name="method">The method that was called.</param>
    /// <param name="result">The return value.</param>
    private void MakeCallReturnValue(MethodBase method, Value result)
    {
        if (result.Type is VoidType or KindType)
            return;

        var returnType = method.GetReturnType();
        var flags = returnType.IsUnsignedInt()
            ? ConvertFlags.SourceUnsigned
            : ConvertFlags.None;
        Block.Push(LoadOntoEvaluationStack(result, flags));
        RecordDelegateOrigin(
            returnType,
            string.Format(
                ErrorMessages.KernelDiagnosticDelegateReturned,
                method.GetDisplayName()));
    }

    /// <summary>
    /// Realizes a call instruction.
    /// </summary>
    /// <param name="instruction">The instruction to realize.</param>
    private void MakeCall(ILInstruction instruction)
    {
        if (_cfgBuilder.IsTailCall(CurrentInstructionIndex))
        {
            MakeTailCall();
            return;
        }

        var method = instruction.GetArgumentAs<MethodBase>();
        if (instruction.HasFlags(ILInstructionFlags.Constrained)
            && method is MethodInfo methodInfo)
        {
            var constrainedType = instruction.FlagsContext.Argument as Type;
            method = ResolveVirtualCallTarget(methodInfo, constrainedType);
            _isConstrainedCall = true;
        }
        MakeCall(method);
        _isConstrainedCall = false;
    }

    /// <summary>
    /// Realizes a call instruction.
    /// </summary>
    /// <param name="target">The target method to invoke.</param>
    private void MakeCall(MethodBase target)
    {
        if (target == null)
            throw Location.GetInvalidOperationException();
        if (target.CallingConvention.HasFlag(CallingConventions.VarArgs))
            MakeArgList(target);
        VerifyFunctionPointerSignature(target);
        VerifyDelegateMemberCall(target);

        // The constructor of System.Object has no effect: a base constructor call
        // (e.g. in a closure class constructor) only consumes the instance
        if (target is ConstructorInfo && target.DeclaringType == typeof(object))
        {
            Block.Pop();
            return;
        }

        // Delegates bound by ILGPUC to the targets registered at call sites
        if (KernelDelegateTargets.IsBind(target))
        {
            MakeKernelDelegateBinding();
            return;
        }

        // typeof(T) comparisons and type properties are folded to constants
        if (TryMakeReflectionCall(target) || TryMakeGetType(target, null))
            return;
        VerifyNoNumericOperation(target);
        VerifyArrayMemberIntrinsic(target);
        var delegateArguments = PeekDelegateArguments(target);
        var values = Block.PopMethodArgs(Location, target, null);
        CreateCall(target, ref values, delegateArguments);
    }

    /// <summary>
    /// Folds <c>GetType()</c> on a value type: on a value of a type parameter
    /// (a constrained call) or on a boxed value. The result is exactly that type,
    /// because value types are sealed.
    /// </summary>
    /// <remarks>
    /// As in .NET, the type of a <see cref="Nullable{T}"/> value is its underlying
    /// type, because <c>GetType()</c> boxes the value. .NET throws a
    /// <see cref="NullReferenceException"/> for a value without a value, which
    /// kernels do not detect: they return the underlying type as well.
    /// </remarks>
    /// <param name="target">The called method.</param>
    /// <param name="constrainedType">The constrained type, if any.</param>
    /// <returns>True if the call was folded.</returns>
    private bool TryMakeGetType(MethodBase target, Type? constrainedType)
    {
        if (target.DeclaringType != typeof(object) || target.Name != nameof(GetType))
            return false;

        var instance = Block.Pop();
        var exactType = constrainedType is { IsValueType: true }
            ? Nullable.GetUnderlyingType(constrainedType) ?? constrainedType
            : _boxedTypes.TryGetValue(instance, out var boxedType)
                ? boxedType
                : _boxedNullables.TryGetValue(instance, out var boxedNullable)
                    ? boxedNullable.Type
                    : null;
        if (exactType is null)
        {
            Block.Push(instance);
            return false;
        }

        Block.Push(Builder.CreateRuntimeHandle(Location, exactType));
        return true;
    }

    /// <summary>
    /// Resolves the virtual call target of the given virtual (or abstract) method.
    /// </summary>
    /// <param name="target">The virtual method to call.</param>
    /// <param name="constrainedType">
    /// The constrained type of the virtual call.
    /// </param>
    /// <returns>The resolved call target.</returns>
    private MethodInfo ResolveVirtualCallTarget(
        MethodInfo target,
        Type? constrainedType)
    {
        const BindingFlags ConstraintMethodFlags = BindingFlags.Instance |
            BindingFlags.Public | BindingFlags.NonPublic;

        if (!target.IsVirtual)
            return target;
        if (constrainedType == null)
        {
            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportedVirtualMethodCallToUnconstrainedInstance,
                target.Name);
        }
        var sourceGenerics = target.GetGenericArguments();
        // This can only happen in constrained generic cases like:
        // Val GetVal<T>(T instance) where T : IValProvider
        // {
        //      return instance.GetVal();
        // }

        // However, there are two special cases that are supported:
        // x.GetHashCode(), x.ToString()
        // where GetHashCode and ToString are defined in Object.
        MethodInfo? actualTarget = null;
        if (target.DeclaringType == typeof(object))
        {
            var @params = target.GetParameters();
            var types = new Type[@params.Length];
            for (int i = 0, e = @params.Length; i < e; ++i)
                types[i] = @params[i].ParameterType;
            actualTarget = constrainedType.GetMethod(
                target.Name,
                ConstraintMethodFlags,
                null,
                types,
                null);
            if (actualTarget != null &&
                actualTarget.DeclaringType != constrainedType)
            {
                throw Location.GetNotSupportedException(
                    ErrorMessages.NotSupportedVirtualMethodCallToObject,
                    target.Name,
                    actualTarget.DeclaringType.AsNotNull(),
                    constrainedType);
            }
        }
        else
        {
            // Resolve the actual call target
            if (sourceGenerics.Length > 0)
                target = target.GetGenericMethodDefinition();
            var interfaceMapping = constrainedType.GetInterfaceMap(
                target.DeclaringType.AsNotNull());
            for (
                int i = 0, e = interfaceMapping.InterfaceMethods.Length;
                i < e;
                ++i)
            {
                if (interfaceMapping.InterfaceMethods[i] != target)
                    continue;
                actualTarget = interfaceMapping.TargetMethods[i];
                break;
            }
        }
        if (actualTarget == null)
        {
            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportedVirtualMethodCall,
                target.Name);
        }
        if (sourceGenerics.Length > 0 && !actualTarget.IsGenericMethodDefinition)
            actualTarget = actualTarget.GetGenericMethodDefinition();
        return sourceGenerics.Length > 0
            ? actualTarget.MakeGenericMethod(sourceGenerics)
            : actualTarget;
    }

    /// <summary>
    /// Realizes a virtual-call instruction.
    /// </summary>
    /// <param name="instruction">The current IL instruction.</param>
    private void MakeVirtualCall(ILInstruction instruction)
    {
        var method = instruction.GetArgumentAs<MethodInfo>();
        if (instruction.HasFlags(ILInstructionFlags.Constrained))
        {
            _isConstrainedCall = true;
            MakeVirtualCall(
                method,
                instruction.FlagsContext.Argument as Type);
            _isConstrainedCall = false;
        }
        else
        {
            MakeVirtualCall(method, null);
        }
    }

    /// <summary>
    /// Realizes a virtual-call instruction.
    /// </summary>
    /// <param name="target">The target method to invoke.</param>
    /// <param name="constrainedType">
    /// The target type on which to invoke the method.
    /// </param>
    private void MakeVirtualCall(MethodInfo target, Type? constrainedType)
    {
        // Virtual members of Type (Equals, IsAssignableFrom, ...) are folded
        // before devirtualization, which would reject the unconstrained call
        if (TryMakeReflectionCall(target))
            return;

        if (TryMakeGetType(target, constrainedType))
            return;

        // Intercept delegate Invoke calls for static devirtualization
        if (target.Name == "Invoke" &&
            target.DeclaringType is not null &&
            target.DeclaringType.IsDelegate())
        {
            MakeDelegateInvoke(target);
            return;
        }
        VerifyDelegateMemberCall(target);
        VerifyArrayMemberIntrinsic(target);
        target = ResolveVirtualCallTarget(target, constrainedType);
        MakeCall(target);
    }

    /// <summary>
    /// Realizes a load-function-pointer instruction (ldftn).
    /// Registers the lambda body for IR generation and records it as the pending
    /// ldftn method (to be consumed by the subsequent newobj Delegate.ctor).
    /// </summary>
    /// <param name="method">The target method whose function pointer is loaded.</param>
    private void MakeLdFunction(MethodBase method)
    {
        VerifyNoStructMethodGroup(method);

        // A delegate of a remapped method, such as Math.Max, targets the
        // remapping, which every call of the method invokes, so that the body of
        // an intrinsic remapping is synthesized below
        method = Intrinsics.GetRemappedMethod(method);

        // Register the method so ILFrontend generates IR for it
        GetMethod(method);
        _pendingLdFunctionMethod = method;

        // If the target is an intrinsic method with a registered
        // generator, reify it into a one-block IR body so downstream
        // passes (e.g. TryRecognizeOperation, Inliner) can introspect
        // it. Direct-call sites still bypass the body via the inline
        // generator fast path in CreateCall.
        TrySynthesizeIntrinsicBody(method);

        // Push a null IntPtr placeholder — the delegate handle is made from the
        // closure pointer below it (see MakeNewDelegate)
        Block.Push(Builder.CreateNull(Location, ModuleBuilder.IntPointerType));
    }

    /// <summary>
    /// Rejects delegates created from instance methods of structs, whose
    /// targets are boxed copies of the struct instances.
    /// </summary>
    /// <param name="method">The target method of the delegate.</param>
    private void VerifyNoStructMethodGroup(MethodBase method)
    {
        if (method.IsStatic || method.DeclaringType?.IsValueType != true)
            return;
        throw new KernelCompilationException(
            KernelDiagnostic.StructMethodGroupId,
            string.Format(
                ErrorMessages.KernelDiagnosticStructMethodGroup,
                $"{method.DeclaringType.Name}.{method.Name}"),
            Location);
    }

    /// <summary>
    /// Attempts to synthesise a one-block IR body for an intrinsic
    /// <paramref name="method"/> by running its registered
    /// <c>IntrinsicGenerator</c>. Triggered from <see cref="MakeLdFunction"/>
    /// so only method-group delegate targets pay the synthesis cost —
    /// direct intrinsic call sites are untouched. Memoised via
    /// <see cref="MethodFlags.BodySynthesized"/>.
    /// </summary>
    /// <remarks>
    /// Failure cases (generator uses <c>CodeGenerator</c> state that isn't
    /// available during synthesis — e.g. <c>PullDelegateMethod</c> for
    /// Warp/Group collective intrinsics) are caught and leave the method
    /// bodiless. Direct-call sites for those methods still work via the
    /// inline generator path.
    /// </remarks>
    private void TrySynthesizeIntrinsicBody(MethodBase method)
    {
        if (!Intrinsics.HasIntrinsicGenerator(method))
            return;

        var declaration = ModuleBuilder.CreateMethodDeclaration(method);
        var methodBuilder = ModuleBuilder.GetOrCreateMethod(declaration);
        var irMethod = methodBuilder.Method;

        if (irMethod.HasFlags(MethodFlags.BodySynthesized))
            return;

        // Sealed methods have their bodies fixed — shouldn't happen for
        // intrinsics under normal flow, but guard anyway.
        if (irMethod.IsSealed)
            return;

        DisassembledMethod? disassembled;

        try
        {
            disassembled = Disassembler.TryDisassemble(method);
        }
        catch
        {
            // Disassembly failed (e.g. missing method body) — leave the
            // method bodiless and fall through to the direct-call path.
            return;
        }

        if (disassembled is null)
            return;

        try
        {
            var synth = new CodeGenerator(methodBuilder, disassembled);
            synth.GenerateIntrinsicBody(method);
            methodBuilder.Seal();
            irMethod.AddFlags(MethodFlags.BodySynthesized);
            irMethod.RemoveFlags(MethodFlags.Intrinsic);
        }
        catch
        {
            // Generator uses state unavailable during synthesis (e.g.
            // delegate pulling). The method stays bodiless — direct
            // calls still work via the inline generator path.
        }
    }

    /// <summary>
    /// Realizes a Delegate.Invoke callvirt by statically de-virtualizing it
    /// to a direct call to the lambda body method.
    /// </summary>
    /// <param name="invokeSig">The Invoke method signature.</param>
    private void MakeDelegateInvoke(MethodInfo invokeSig)
    {
        // Pop explicit arguments in reverse order (preserve left-to-right order)
        int numArgs = invokeSig.GetParameters().Length;
        var savedArgs = new Value[numArgs];
        for (int i = numArgs - 1; i >= 0; i--)
            savedArgs[i] = Block.Pop();

        // Pop the delegate handle (the closure pointer converted to the delegate
        // type, see MakeNewDelegate)
        var delegateHandle = Block.Pop();

        // Resolve lambda body via static devirtualization
        if (!TryResolveDelegateMethod(delegateHandle, out var lambdaMethodBase))
        {
            // A delegate that is not bound to a single target statically (e.g.
            // one selected at runtime) dispatches on its tag
            MakeSelectedDelegateInvoke(invokeSig, delegateHandle, savedArgs);
            return;
        }

        // Only re-push the closure pointer as 'this' when PopMethodArgs
        // expects it (i.e. GetParameterOffset > 0). For static methods
        // and non-capturing lambdas (instance methods on fieldless <>c),
        // GetParameterOffset returns 0 so 'this' is not expected.
        if (lambdaMethodBase.GetParameterOffset() > 0)
            Block.Push(delegateHandle);
        foreach (var arg in savedArgs)
            Block.Push(arg);

        // Emit a direct call to the lambda body (PopMethodArgs handles this+args)
        MakeCall(lambdaMethodBase);
    }

    /// <summary>
    /// Tries to resolve the lambda MethodBase behind a delegate handle value.
    /// Checks the direct value table (same-block resolution) and traces
    /// conversions and phi merges back to registered handles (cross-block
    /// resolution). The resolution fails for handles that cannot be traced,
    /// such as delegates returned from methods, and for handles selecting
    /// between several lambda bodies, which dispatch on their tags instead.
    /// </summary>
    internal bool TryResolveDelegateMethod(
        Value handle,
        [NotNullWhen(true)] out MethodBase? method)
    {
        // Direct lookup (same-block or after LoadVariable propagation)
        if (_delegateTable.TryGetValue(handle, out method))
            return true;

        // Trace converted handles and handles that crossed a block boundary on
        // the evaluation stack (phi values) back to registered handles,
        // ignoring the null constants of empty delegate caches. This succeeds
        // only when all incoming paths agree on a single lambda body.
        if (TryTraceDelegateHandle(handle, out method) && method is not null)
            return true;
        method = null;
        return false;
    }

    /// <summary>
    /// Resolves the delegate passed to an intrinsic method to its single
    /// lambda body, or reports it as a delegate that cannot be resolved.
    /// </summary>
    /// <param name="handle">The delegate handle.</param>
    /// <param name="intrinsic">The intrinsic method.</param>
    /// <param name="argumentIndex">
    /// The index of the argument, including the instance argument.
    /// </param>
    /// <returns>The resolved lambda body.</returns>
    internal MethodBase ResolveIntrinsicDelegate(
        Value handle,
        MethodBase intrinsic,
        int argumentIndex)
    {
        if (TryResolveDelegateMethod(handle, out var method))
            return method;
        throw GetUnresolvedDelegateException(
            intrinsic,
            argumentIndex - intrinsic.GetParameterOffset(),
            handle);
    }

    /// <summary>
    /// Traces a delegate handle through phi merges back to the handles
    /// registered in <see cref="_delegateTable"/> and succeeds if all of them
    /// agree on a single lambda body (see <see cref="TryCollectDelegateTargets"/>).
    /// </summary>
    /// <param name="handle">The delegate handle value to trace.</param>
    /// <param name="method">
    /// The resolved lambda body (null if the handle is always null).
    /// </param>
    private bool TryTraceDelegateHandle(Value handle, out MethodBase? method)
    {
        var targets = new List<MethodBase>(2);
        method = null;
        if (!TryCollectDelegateTargets(handle, [], targets) || targets.Count > 1)
            return false;
        method = targets.Count > 0 ? targets[0] : null;
        return true;
    }

    /// <summary>
    /// Recursively traces a delegate handle through phi merges and stored
    /// variables back to the handles registered in
    /// <see cref="_delegateTable"/> and collects their distinct lambda bodies.
    /// Null constants (the cache-miss branch of the static delegate-cache
    /// diamond) are ignored. Returns false as soon as the handle becomes
    /// untraceable.
    /// </summary>
    /// <param name="handle">The delegate handle value to trace.</param>
    /// <param name="visited">The set of already visited values.</param>
    /// <param name="targets">The collected lambda bodies.</param>
    /// <param name="closures">
    /// The closure of each lambda body, if all handles referring to it agree on
    /// a single closure value (null for ambiguous closures).
    /// </param>
    private bool TryCollectDelegateTargets(
        Value handle,
        HashSet<Value> visited,
        List<MethodBase> targets,
        Dictionary<MethodBase, Value?>? closures = null)
    {
        if (!visited.Add(handle))
        {
            // Cycle: this path is constrained by the remaining phi arguments
            return true;
        }

        if (_delegateTable.TryGetValue(handle, out var found))
        {
            if (!targets.Contains(found))
                targets.Add(found);
            if (closures is not null)
            {
                closures[found] = !closures.TryGetValue(found, out var closure) ||
                    closure == handle
                    ? handle
                    : null;
            }
            return true;
        }
        if (_delegateAliases.TryGetValue(handle, out var source))
            return TryCollectDelegateTargets(source, visited, targets, closures);

        switch (handle)
        {
            case NullValue:
                // The cache-miss branch of the static delegate-cache diamond
                return true;
            case PhiValue phi when phi.NumArguments > 0:
                foreach (var argument in phi.Arguments)
                {
                    if (!TryCollectDelegateTargets(
                        argument,
                        visited,
                        targets,
                        closures))
                    {
                        return false;
                    }
                }
                return true;
            default:
                // Unknown handle kind (or an incomplete phi of a loop header
                // that has not been sealed yet) — nothing can be proven about it
                return false;
        }
    }

    /// <summary>
    /// Realizes an indirect call instruction, which calls a function pointer
    /// that kernels do not support.
    /// </summary>
    private void MakeCalli() => throw GetFunctionPointerException();

    /// <summary>
    /// Creates the error for a function pointer in the current method, which
    /// kernels do not support.
    /// </summary>
    /// <param name="fieldPath">The fields holding the function pointer (if any).</param>
    private InternalCompilerException GetFunctionPointerException(
        string? fieldPath = null) =>
        fieldPath is null
        ? Location.GetNotSupportedException(
            ErrorMessages.NotSupportedIndirectMethodCall,
            FrontendDisplay.Format(Method))
        : Location.GetNotSupportedException(
            ErrorMessages.NotSupportedFunctionPointerField,
            FrontendDisplay.Format(Method),
            fieldPath);

    /// <summary>
    /// Rejects a call to a method that takes or returns a function pointer, which
    /// kernels do not support.
    /// </summary>
    /// <param name="target">The called method.</param>
    private void VerifyFunctionPointerSignature(MethodBase target)
    {
        bool usesFunctionPointer =
            target is MethodInfo { ReturnType.IsFunctionPointer: true };
        foreach (var parameter in target.GetParameters())
            usesFunctionPointer |= parameter.ParameterType.IsFunctionPointer;
        if (usesFunctionPointer)
        {
            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportedIndirectMethodCall,
                FrontendDisplay.Format(target));
        }
    }

    /// <summary>
    /// Realizes a jump instruction.
    /// </summary>
    /// <param name="target">The target method to invoke.</param>
    private void MakeJump(MethodBase target) =>
        throw Location.GetNotSupportedException(
            ErrorMessages.NotSupportedMethodJump,
            target.Name);

    /// <summary>
    /// Realizes an instruction that creates or reads a typed reference, which
    /// kernels do not support.
    /// </summary>
    private void MakeTypedReference() =>
        throw Location.GetNotSupportedException(
            ErrorMessages.NotSupportedTypedReference,
            FrontendDisplay.Format(Method));

    /// <summary>
    /// Realizes an instruction that accesses the variable argument list of the
    /// given method, or a call to it, which kernels do not support.
    /// </summary>
    /// <param name="method">The method with a variable argument list.</param>
    private void MakeArgList(MethodBase method) =>
        throw Location.GetNotSupportedException(
            ErrorMessages.NotSupportedArgList,
            FrontendDisplay.Format(method));
}

#pragma warning restore CA1031 // Do not catch general exception types

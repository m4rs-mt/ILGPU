// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2018-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CodeGenerator.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Util;
using ILGPUC.Frontend.Intrinsic;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues.Construction;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.ModuleValues.Construction;
using ILGPUC.IR.PureValues;
using ILGPUC.IR.Transformations;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Util;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace ILGPUC.Frontend;

/// <summary>
/// Represents an IR code generator for .Net methods.
/// </summary>
/// <remarks>Members of this class are not thread safe.</remarks>
sealed partial class CodeGenerator
{
    #region Instance

    /// <summary>
    /// Whether the method has irreducible control flow; computed on first use.
    /// </summary>
    private bool? _isIrreducible;

    /// <summary>
    /// Will be invoked once a new method has been called that could not be resolved.
    /// </summary>
    public event EventHandler<MethodBase>? OnNewMethodCalled;

    private readonly Block.CFGBuilder _cfgBuilder;
    private readonly HashSet<VariableRef> _variables = [];

    /// <summary>
    /// Locals whose types are not supported in kernels, with the reason. They are
    /// reported at their first use, so that locals that only exist for the message
    /// of a throw, such as the handler of an interpolated string, do not fail
    /// methods whose only problem are throws.
    /// </summary>
    private readonly Dictionary<int, NotSupportedException> _unsupportedLocals = [];
    private readonly Dictionary<VariableRef, (TypeValue Type, ConvertFlags Flags)>
        _variableTypes = [];

    /// <summary>
    /// Delegate de-virtualization state. Set by ldftn; consumed by newobj Delegate.ctor
    /// in MakeNewDelegate.
    /// </summary>
    private MethodBase? _pendingLdFunctionMethod;

    /// <summary>
    /// Maps a delegate handle Value to the underlying lambda MethodBase.
    /// Used for same-block resolution.
    /// </summary>
    private readonly Dictionary<Value, MethodBase> _delegateTable = [];

    /// <summary>
    /// The blocks that became unreachable when a branch was folded. Code
    /// generation skips them; see <see cref="PruneUnreachableBlocks"/>.
    /// </summary>
    private readonly HashSet<BasicBlock> _unreachableBlocks =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The error for the first reachable throw, raised after the whole method was
    /// generated unless another error is raised first.
    /// </summary>
    private InternalCompilerException? _pendingThrow;

    /// <summary>
    /// Records a reachable throw instead of failing right away.
    /// </summary>
    private void DeferThrow(InternalCompilerException exception) =>
        _pendingThrow ??= exception;

    /// <summary>
    /// Returns the error for the first reachable throw in the method, if any.
    /// Code generation continues after a throw, so that any other error in the
    /// method is raised instead: only methods that fail because of throws alone
    /// may be skipped.
    /// </summary>
    public InternalCompilerException? PendingThrow => _pendingThrow;

    /// <summary>
    /// Returns the location of the first reachable checked arithmetic operation
    /// or conversion in the method, if any, whose overflow check kernels do not
    /// perform.
    /// </summary>
    public Location? OverflowCheckLocation { get; private set; }

    /// <summary>
    /// True while generating the call of a constrained call instruction, which
    /// makes struct instance members eligible for constant evaluation.
    /// </summary>
    private bool _isConstrainedCall;

    /// <summary>
    /// The number of store instructions per local.
    /// </summary>
    private readonly Dictionary<int, int> _localStoreCounts = [];

    /// <summary>
    /// Locals that are stored exactly once, with a compile-time constant or a box
    /// reference; see <see cref="StoreVariable"/>.
    /// </summary>
    private readonly Dictionary<VariableRef, Value> _constantLocals = [];

    /// <summary>
    /// The pinned array locals of <c>fixed</c> statements on arrays; see
    /// <see cref="StoreVariable"/>.
    /// </summary>
    private readonly HashSet<VariableRef> _pinnedArrayLocals = [];

    /// <summary>
    /// The indices of the locals holding caught exceptions, which are never
    /// created.
    /// </summary>
    private readonly HashSet<int> _exceptionLocals = [];

    /// <summary>
    /// Maps the addresses of boxed values to the boxed value type; see
    /// <see cref="MakeBox"/>.
    /// </summary>
    private readonly Dictionary<Value, Type> _boxedTypes = [];

    /// <summary>
    /// The allocas of the local variables and parameters of this method whose address
    /// is taken.
    /// </summary>
    private readonly HashSet<Value> _variableAllocas = [];

    /// <summary>
    /// The allocas that hold the copies of static fields whose address is taken.
    /// </summary>
    private readonly HashSet<Value> _staticFieldAllocas = [];

    /// <summary>
    /// The blocks that return a value and the locations of their returns, which are
    /// verified for returned local addresses once all blocks are sealed.
    /// </summary>
    private readonly List<(BasicBlockBuilder Block, Location Location)> _returns = [];

    /// <summary>
    /// Maps the references of boxed <see cref="Nullable{T}"/> values to their
    /// underlying types and their <c>hasValue</c> fields; see
    /// <see cref="MakeNullableBox"/>.
    /// </summary>
    private readonly Dictionary<Value, (Type Type, Value HasValue)> _boxedNullables =
        [];

    /// <summary>
    /// Locals of the reference types that hold boxes, such as <c>object o = x</c>:
    /// the C# compiler keeps the box in such a local in Debug builds and when the
    /// local is used several times, and on the IL stack otherwise. Kernels have no
    /// objects, so these locals hold the box references as they are, as IL stack
    /// slots do, which keeps the boxed types known; see
    /// <see cref="IsBoxReferenceType"/>.
    /// </summary>
    private readonly HashSet<VariableRef> _boxReferenceLocals = [];

    /// <summary>
    /// The IL offset ranges of the loops of the method, which a backward branch
    /// spans from its target to the branch; see <see cref="IsInLoop"/>.
    /// </summary>
    private List<(int Start, int End)>? _loopRanges;

    /// <summary>
    /// Maps the arrays created in this method to their managed element types;
    /// see <see cref="InitializeArray"/>.
    /// </summary>
    private readonly Dictionary<Value, Type> _arrayElementTypes = [];

    /// <summary>
    /// Records why calls could not be evaluated at compile time.
    /// </summary>
    private readonly Dictionary<MethodBase, string> _evaluationFailures = [];

    /// <summary>
    /// The location of the first instruction taking the address of each
    /// address-taken variable.
    /// </summary>
    private readonly Dictionary<VariableRef, Location> _addressLocations = [];

    /// <summary>
    /// Maps converted values stored to variables to the delegate handles they
    /// were converted from, so that handles selecting between different
    /// delegates can be traced back to their sources.
    /// </summary>
    private readonly Dictionary<Value, Value> _delegateAliases = [];

    /// <summary>
    /// The values loaded from the static delegate caches that the C# compiler
    /// generates for lambdas and method groups (<c>&lt;&gt;9__*</c> and
    /// <c>&lt;&gt;O</c> fields). Kernels always take the path creating the
    /// delegate, as these caches are empty in kernel code.
    /// </summary>
    private readonly HashSet<Value> _delegateCacheLoads = [];

    /// <summary>
    /// Describes where delegate handles that cannot be traced to their targets
    /// come from, such as calls returning delegates, for diagnostics.
    /// </summary>
    private readonly Dictionary<Value, string> _delegateOrigins = [];

    /// <summary>
    /// The specializations of called methods for statically known delegate
    /// arguments (null if calls cannot be specialized).
    /// </summary>
    private readonly DelegateSpecializations? _specializations;

    /// <summary>
    /// The methods bound to the delegate parameters of the current method if it
    /// is a specialization (null otherwise).
    /// </summary>
    private readonly MethodBase?[]? _delegateTargets;

    /// <summary>
    /// Constructs a new code generator.
    /// </summary>
    /// <param name="methodBuilder">The current method builder.</param>
    /// <param name="disassembledMethod">
    /// The corresponding disassembled method.
    /// </param>
    /// <param name="backendType">
    /// Backend the IR is being generated for. Used by codegen-time
    /// intrinsic resolution to pick the backend-specific implementation.
    /// </param>
    /// <param name="isEntryPoint">
    /// True if the method is a kernel entry point, which is never inlined.
    /// </param>
    /// <param name="specializations">
    /// The specializations of called methods for statically known delegate
    /// arguments (null if calls cannot be specialized).
    /// </param>
    /// <param name="delegateTargets">
    /// The methods bound to the delegate parameters of the method if it is a
    /// specialization, indexed by parameter position.
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public CodeGenerator(
        MethodBuilder methodBuilder,
        DisassembledMethod disassembledMethod,
        Backends.BackendType backendType = default,
        bool isEntryPoint = false,
        DelegateSpecializations? specializations = null,
        MethodBase?[]? delegateTargets = null)
    {
        ModuleBuilder = methodBuilder.ModuleBuilder;
        MethodBuilder = methodBuilder;
        DisassembledMethod = disassembledMethod;
        BackendType = backendType;
        IsEntryPoint = isEntryPoint;
        _specializations = specializations;
        _delegateTargets = delegateTargets;

        _tailCallCandidates = FindTailCallCandidates();
        _cfgBuilder = new Block.CFGBuilder(this, methodBuilder);
        EntryBlock = _cfgBuilder.EntryBlock;
        Location = disassembledMethod.FirstLocation;

        SSABuilder = SSABuilder<VariableRef>.Create(methodBuilder, _cfgBuilder.Blocks);

        // Setup variables and inlining attributes. Variables of unsupported
        // types are reported at the start of the method.
        try
        {
            SetupVariables();
        }
        catch (DelegateFieldException exception)
        {
            throw GetDelegateStorageException(exception);
        }
        catch (ClassTypeException exception)
        {
            throw GetClassTypeException(exception.Message);
        }
        catch (FunctionPointerTypeException exception)
        {
            throw GetFunctionPointerException(exception.FieldPath);
        }
        catch (Exception exception) when (
            exception is not InternalCompilerException and
                not KernelCompilationException)
        {
            throw Location.GetException(exception);
        }
        Inliner.SetupInliningAttributes(
            Properties,
            methodBuilder.Method,
            disassembledMethod);

        // NB: Initialized during GenerateCode.
        Block = Utilities.InitNotNullable<Block>();
    }

    /// <summary>
    /// Setups all parameter and local bindings.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void SetupVariables()
    {
        var builder = EntryBlock.Builder;
        LambdaArgumentOffset = Method.IsNotCapturingLambda() ? 1 : 0;

        // Check for SSA variables
        for (int i = 0, e = DisassembledMethod.Count; i < e; ++i)
        {
            var instruction = DisassembledMethod[i];
            switch (instruction.InstructionType)
            {
                case ILInstructionType.Ldarga:
                    var argumentRef = new VariableRef(
                        instruction.GetArgumentAs<int>() - LambdaArgumentOffset,
                        VariableRefType.Argument);
                    _variables.Add(argumentRef);
                    _addressLocations.TryAdd(argumentRef, instruction.Location);
                    break;
                case ILInstructionType.Ldloca:
                    var localRef = new VariableRef(
                        instruction.GetArgumentAs<int>(),
                        VariableRefType.Local);
                    _variables.Add(localRef);
                    _addressLocations.TryAdd(localRef, instruction.Location);
                    break;
                case ILInstructionType.Stloc:
                    {
                        int index = instruction.GetArgumentAs<int>();
                        _localStoreCounts[index] =
                            _localStoreCounts.GetValueOrDefault(index) + 1;
                    }
                    break;
                case ILInstructionType.Call:
                case ILInstructionType.Callvirt:
                    VerifyNoLock(i);
                    break;
            }
        }

        // Initialize params
        if (!Method.IsStatic && !Method.IsNotCapturingLambda())
        {
            // The callers pass the address of a value type, and a class, closure
            // or delegate is already a pointer
            var declaringType = ModuleBuilder.CreateThisType(
                Method.DeclaringType.AsNotNull());
            var paramRef = new VariableRef(0, VariableRefType.Argument);
            EntryBlock.SetValue(
                paramRef,
                MethodBuilder.CreateParameter(declaringType, "this"));
            _variableTypes[paramRef] = (declaringType, ConvertFlags.None);
        }

        var methodParameters = Method.GetParameters();
        var parameterOffset = Method.GetParameterOffset();
        for (int i = 0, e = methodParameters.Length; i < e; ++i)
        {
            var parameter = methodParameters[i];
            var paramType = ModuleBuilder.CreateType(parameter.ParameterType);
            Value ssaValue = MethodBuilder.CreateParameter(paramType, parameter.Name);

            // Bind a specialized delegate parameter to its target method
            var delegateTarget = _delegateTargets?[i];
            if (delegateTarget is not null)
                _delegateTable[ssaValue] = delegateTarget;

            var argRef = new VariableRef(
                i + parameterOffset,
                VariableRefType.Argument);
            if (_variables.Contains(argRef))
            {
                // Address was taken... emit a temporary alloca and store
                // the argument value to it
                var alloca = CreateTempAlloca(paramType);
                _variableAllocas.Add(alloca);
                builder.CreateStore(
                    Location,
                    alloca,
                    ssaValue);
                ssaValue = alloca;
            }
            else if (parameter.ParameterType.IsDelegate())
            {
                SetupDelegateTag(argRef, delegateTarget);
            }
            EntryBlock.SetValue(argRef, ssaValue);
            _variableTypes[argRef] = (
                paramType,
                parameter.ParameterType.ToTargetUnsignedFlags());
        }

        // Initialize locals
        var localVariables = Method.GetMethodBody().AsNotNull().LocalVariables;
        for (int i = 0, e = localVariables.Count; i < e; ++i)
        {
            var variable = localVariables[i];
            if (variable.LocalType.IsFunctionPointer)
            {
                Location = FindLocalVariableLocation(i) ?? Location;
                throw GetFunctionPointerException();
            }

            // The variable of a catch clause holds the caught exception: it is
            // not created, and its first use reports the exception handling
            // instead of its unsupported class type. Code removed at compile
            // time never uses it, so it does not fail the compilation
            if (typeof(Exception).IsAssignableFrom(variable.LocalType) &&
                IsInCatchHandler(FindLocalVariableUse(i)))
            {
                _exceptionLocals.Add(i);
                continue;
            }

            var localRef = new VariableRef(i, VariableRefType.Local);
            TypeValue variableType;
            if (IsBoxReferenceType(variable.LocalType) &&
                !_variables.Contains(localRef))
            {
                // A local holding box references starts as the null reference
                // of ldnull, see _boxReferenceLocals
                variableType = ModuleBuilder.CreatePointerType(
                    ModuleBuilder.VoidType,
                    MemoryAddressSpace.Generic);
                _boxReferenceLocals.Add(localRef);
            }
            else
            {
                try
                {
                    variableType = ModuleBuilder.CreateType(variable.LocalType);
                }
                catch (DelegateFieldException exception)
                {
                    // Report variables of rejected types at their first use
                    Location = FindLocalVariableLocation(i) ?? Location;
                    throw GetDelegateStorageException(exception);
                }
                catch (FunctionPointerTypeException exception)
                {
                    Location = FindLocalVariableLocation(i) ?? Location;
                    throw GetFunctionPointerException(exception.FieldPath);
                }
                catch (NotSupportedException exception) when (
                    variable.LocalType.IsValueType && IsOnlyUsedInThrows(i))
                {
                    // Report variables of unsupported structure types that only
                    // exist for the message of a throw at their first use
                    _unsupportedLocals.Add(i, exception);
                    continue;
                }
            }
            Value initValue = builder.CreateNull(
                Location,
                variableType);
            _localInitialValues.Add((localRef, initValue));
            if (_variables.Contains(localRef))
            {
                // Address was taken... emit a temporary alloca and store
                // an empty value to it
                var alloca = CreateTempAlloca(variableType);
                _variableAllocas.Add(alloca);
                builder.CreateStore(
                    Location,
                    alloca,
                    initValue);
                initValue = alloca;
            }
            else if (variable.LocalType.IsDelegate())
            {
                SetupDelegateTag(localRef, target: null);
            }

            if (variable.IsPinned && variableType is ArrayType)
                _pinnedArrayLocals.Add(localRef);

            EntryBlock.SetValue(localRef, initValue);
            _variableTypes[localRef] = (
                variableType,
                variable.LocalType.ToTargetUnsignedFlags());
        }
    }

    /// <summary>
    /// Returns true if the local variable with the given index is used, and all of
    /// its uses are in blocks that end in a throw, such as the handler of an
    /// interpolated string that builds the message of an exception.
    /// </summary>
    /// <param name="index">The index of the local variable.</param>
    private bool IsOnlyUsedInThrows(int index)
    {
        bool isUsed = false;
        foreach (var basicBlock in _cfgBuilder.Blocks)
        {
            var block = _cfgBuilder[basicBlock];
            int end = block.InstructionOffset + block.InstructionCount;
            bool endsInThrow = block.InstructionCount > 0 &&
                DisassembledMethod[end - 1].InstructionType == ILInstructionType.Throw;
            for (int i = block.InstructionOffset; i < end; ++i)
            {
                var instruction = DisassembledMethod[i];
                if (instruction.InstructionType is not (
                    ILInstructionType.Ldloc or
                    ILInstructionType.Ldloca or
                    ILInstructionType.Stloc) ||
                    instruction.GetArgumentAs<int>() != index)
                {
                    continue;
                }
                if (!endsInThrow)
                    return false;
                isUsed = true;
            }
        }
        return isUsed;
    }

    /// <summary>
    /// Returns true if the given type is a reference type that boxes convert to
    /// and that has no representation in kernels: <see cref="object"/>,
    /// <see cref="ValueType"/> or <see cref="Enum"/>.
    /// </summary>
    /// <param name="type">The type to test.</param>
    private static bool IsBoxReferenceType(Type type) =>
        type == typeof(object) || type == typeof(ValueType) || type == typeof(Enum);

    /// <summary>
    /// Returns the location of the first instruction using the local variable
    /// with the given index (if any).
    /// </summary>
    /// <param name="index">The index of the local variable.</param>
    private Location? FindLocalVariableLocation(int index)
    {
        int instructionIndex = FindLocalVariableUse(index);
        return instructionIndex >= 0
            ? DisassembledMethod[instructionIndex].Location
            : null;
    }

    /// <summary>
    /// Returns the index of the first instruction with a known location using
    /// the local variable with the given index, or -1 if there is none.
    /// </summary>
    /// <param name="index">The index of the local variable.</param>
    private int FindLocalVariableUse(int index)
    {
        for (int i = 0, e = DisassembledMethod.Count; i < e; ++i)
        {
            var instruction = DisassembledMethod[i];
            if (instruction.InstructionType is ILInstructionType.Ldloc or
                    ILInstructionType.Ldloca or ILInstructionType.Stloc &&
                instruction.GetArgumentAs<int>() == index &&
                instruction.Location.IsKnown)
            {
                return i;
            }
        }
        return -1;
    }

    #endregion

    #region Properties

    /// <summary>
    /// Returns the current module builder.
    /// </summary>
    public ModuleBuilder ModuleBuilder { get; }

    /// <summary>
    /// Backend type for which IR is being generated. Read by
    /// <see cref="Intrinsic.Intrinsics.TryGenerateCode"/> when resolving
    /// backend-specific Implemented intrinsics that may be reached via the
    /// codegen-time on-the-fly disassembly path (round-3 lazy walk). Default
    /// is <see cref="Backends.BackendType.CPU"/> for legacy callers.
    /// </summary>
    public Backends.BackendType BackendType { get; }

    /// <summary>
    /// Gets or sets the evaluator that folds calls with constant arguments (see
    /// <see cref="TryEvaluateCall"/>), or <see langword="null"/> to compile all
    /// calls.
    /// </summary>
    public ConstantEvaluator? ConstantEvaluator { get; init; }

    /// <summary>
    /// Returns why calls of the given methods could not be evaluated at compile
    /// time. Used to explain errors about code that stayed reachable.
    /// </summary>
    public IReadOnlyDictionary<MethodBase, string> EvaluationFailures =>
        _evaluationFailures;

    /// <summary>
    /// Returns true if the current method is a kernel entry point. All other
    /// methods can be inlined into a loop of their caller.
    /// </summary>
    public bool IsEntryPoint { get; }

    /// <summary>
    /// Gets or sets the resolver of the names of local variables (if any),
    /// which diagnostics refer to.
    /// </summary>
    public Func<int, string?>? LocalVariableNames { get; set; }

    /// <summary>
    /// Gets or sets the collection of values captured by closures, which are
    /// verified once all methods of the module have been generated (if any).
    /// </summary>
    public ClosureCaptures? ClosureCaptures { get; set; }

    /// <summary>
    /// Gets or sets the collection of the compare-exchange operations passed to
    /// <see cref="ILGPU.Atomic.MakeAtomic{T}"/>, which are verified once all methods
    /// of the module have been generated (if any).
    /// </summary>
    public CompareExchangeOperations? CompareExchangeOperations { get; set; }

    /// <summary>
    /// Returns compilation properties.
    /// </summary>
    public CompilationProperties Properties => ModuleBuilder.Properties;

    /// <summary>
    /// Returns the current method builder.
    /// </summary>
    public MethodBuilder MethodBuilder { get; }

    /// <summary>
    /// Returns the current disassembled method.
    /// </summary>
    public DisassembledMethod DisassembledMethod { get; }

    /// <summary>
    /// Returns the current managed method.
    /// </summary>
    public MethodBase Method => DisassembledMethod.Method;

    /// <summary>
    /// Returns the current SSA builder.
    /// </summary>
    public SSABuilder<VariableRef> SSABuilder { get; }

    /// <summary>
    /// Returns the entry block.
    /// </summary>
    public Block EntryBlock { get; }

    #endregion

    #region Builder Properties

    /// <summary>
    /// Gets or sets the current block being processing.
    /// </summary>
    private Block Block { get; set; }

    /// <summary>
    /// Returns the current block builder.
    /// </summary>
    private BasicBlockBuilder Builder => Block.Builder;

    /// <summary>
    /// Returns the current location, such as the location of the call for which
    /// <see cref="OnNewMethodCalled"/> is invoked.
    /// </summary>
    public Location Location { get; private set; }

    /// <summary>
    /// Gets or sets the IL offset of the instruction being generated.
    /// </summary>
    private int CurrentInstructionOffset { get; set; }

    /// <summary>
    /// Gets or sets the index of the instruction being generated.
    /// </summary>
    private int CurrentInstructionIndex { get; set; }

    /// <summary>
    /// Gets or sets the offset for load/store argument instructions in a lambda.
    /// This is used to shift arguments because of the unused 'this' argument.
    /// </summary>
    private int LambdaArgumentOffset { get; set; }

    #endregion

    #region Methods

    /// <summary>
    /// Gets an internal method.
    /// </summary>
    /// <param name="methodBase">The method to declare.</param>
    /// <returns>The declared method.</returns>
    public Method GetMethod(MethodBase methodBase)
    {
        VerifyGenericNesting(methodBase);
        var declaration = ModuleBuilder.CreateMethodDeclaration(methodBase);
        var result = ModuleBuilder.GetOrCreateMethod(declaration);
        OnNewMethodCalled?.Invoke(this, methodBase);
        return result.Method;
    }

    /// <summary>
    /// Rejects a call of a method whose type arguments are nested more than
    /// <see cref="MethodExtensions.MaxTypeArgumentNesting"/> levels deep or have
    /// more than <see cref="MethodExtensions.MaxTypeArgumentFields"/> fields
    /// (see <see cref="MethodExtensions.HasExcessiveTypeArguments"/>), which
    /// would otherwise create new instantiations without end. All calls of
    /// methods are verified, including those of delegate specializations.
    /// </summary>
    /// <param name="methodBase">The called method.</param>
    private void VerifyGenericNesting(MethodBase methodBase)
    {
        if (!methodBase.HasExcessiveTypeArguments())
            return;
        throw new KernelCompilationException(
            KernelDiagnostic.GenericNestingId,
            string.Format(
                ErrorMessages.KernelDiagnosticGenericNesting,
                Method.GetDisplayName(),
                methodBase.GetDisplayName(),
                MethodExtensions.MaxTypeArgumentNesting,
                MethodExtensions.MaxTypeArgumentFields),
            Location);
    }

    /// <summary>
    /// Creates a temporary alloca for the given type.
    /// </summary>
    /// <param name="type">The type to allocate.</param>
    /// <returns>The created alloca.</returns>
    public Value CreateTempAlloca(TypeValue type) =>
        EntryBlock.Builder.CreateAlloca(Location, type).AsNotNull();

    /// <summary>
    /// Generates code for the current function.
    /// </summary>
    /// <returns>The created top-level function.</returns>
    public Method GenerateCode()
    {
        // Iterate over all blocks in reverse post order
        foreach (BasicBlock basicBlock in _cfgBuilder.Blocks)
        {
            Block = _cfgBuilder[basicBlock];
            Location = basicBlock.Location;

            GenerateCodeForBlock();
        }

        // Close any remaining back edges (no-op if the RPO walk already
        // sealed every block); Release builds would otherwise silently keep
        // incomplete phis, as AssertAllSealed is DEBUG-only.
        SSABuilder.SealRemainingBlocks();
        SSABuilder.AssertAllSealed();

        // Phis of returned values are complete now
        VerifyNoReturnedLocalAddresses();

        // All delegate handles can be traced now that all loops are closed
        ImplementPendingDispatchers();

        return MethodBuilder.Method;
    }

    /// <summary>
    /// Synthesizes a one-block IR body for an intrinsic method by
    /// invoking its registered <c>IntrinsicGenerator</c> with the method's
    /// own <see cref="ILGPUC.IR.MethodValues.Parameter"/> values as stack
    /// arguments. Used when the intrinsic is referenced via a delegate
    /// handle (<c>ldftn</c>) and downstream passes need to introspect
    /// its body (e.g. <c>TryRecognizeOperation</c>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The surrounding <see cref="CodeGenerator"/> was constructed against
    /// a real <see cref="Frontend.DisassembledMethod"/> so the entry block
    /// already exists and
    /// <see cref="SetupVariables"/> has bound <see cref="IR.MethodValues.Parameter"/>
    /// values to it — we simply pull those parameter values from the
    /// entry block, feed them into a synthetic
    /// <see cref="InvocationContext"/>, and run the intrinsic generator
    /// in place of the method's IL body.
    /// </para>
    /// <para>
    /// The generator writes an IR value (e.g. a
    /// <c>BinaryArithmeticValue</c>) directly to the entry block builder
    /// and returns it; we wrap it in a return terminator.
    /// </para>
    /// </remarks>
    /// <param name="methodBase">The intrinsic method to synthesize.</param>
    public void GenerateIntrinsicBody(MethodBase methodBase)
    {
        // Mirror GenerateCode's block iteration so the SSA builder sees
        // every block, but replace IL processing with a single generator
        // invocation on the first instruction-bearing block (the
        // CFG-builder-synthesized internal entry).
        bool synthesized = false;
        foreach (BasicBlock basicBlock in _cfgBuilder.Blocks)
        {
            Block = _cfgBuilder[basicBlock];
            Location = basicBlock.Location;

            if (!SSABuilder.ProcessAndSeal(Block.BasicBlock))
                continue;

            // The main entry has zero instructions and an
            // unconditional termination into the internal entry; skip
            // code emission for it.
            if (Block.InstructionCount == 0 || synthesized)
                continue;

            synthesized = true;

            // Pull parameter values bound by SetupVariables.
            var parameters = methodBase.GetParameters();
            int parameterOffset = methodBase.IsStatic ? 0 : 1;
            int numArgs = parameters.Length + parameterOffset;
            var argValues = ValueBuilderList.Create(
                MethodBuilder.Generation, numArgs);
            for (int i = 0; i < numArgs; i++)
            {
                var argRef = new VariableRef(i, VariableRefType.Argument);
                argValues.Add(Block.GetValue(argRef));
            }

            // Invoke the generator via the same dispatch path direct
            // calls use. The result is appended to this block's builder.
            var ctx = new InvocationContext(
                this,
                Location,
                Block,
                callerMethod: methodBase,
                method: methodBase,
                ref argValues);
            if (!Intrinsics.TryGenerateCode(ref ctx, out var result))
            {
                throw new InvalidOperationException(
                    $"No intrinsic generator registered for {methodBase.Name}");
            }

            // Replace the pending termination with a real return.
            var returnType = methodBase is MethodInfo mi
                ? mi.ReturnType
                : typeof(void);
            if (returnType == typeof(void) || result is null)
                Block.Builder.CreateReturnTermination(null);
            else
                Block.Builder.CreateReturnTermination(result);
        }

        if (!synthesized)
        {
            throw new InvalidOperationException(
                $"No instruction-bearing block found to synthesize " +
                $"body of {methodBase.Name}");
        }

        // See GenerateCode: close any remaining back edges before asserting.
        SSABuilder.SealRemainingBlocks();
        SSABuilder.AssertAllSealed();
    }

    /// <summary>
    /// The state of a value of the evaluation stack while the message of a throw
    /// is analyzed; see <see cref="TryDeferThrowMessageError"/>.
    /// </summary>
    /// <param name="IsFromError">
    /// Whether the value depends on the failed instruction.
    /// </param>
    /// <param name="Local">
    /// The local variable if the value is the address of a local.
    /// </param>
    private readonly record struct MessageValue(bool IsFromError, int? Local);

    /// <summary>
    /// Handles an error that is raised while the exception of a throw statement is
    /// built in the same block, such as <c>throw new X(typeof(T).Name)</c> or an
    /// interpolated message that reads reflection members, builds strings or uses
    /// an interpolated string handler. The message of an exception is never
    /// evaluated by a kernel, so the error belongs to the throw: the throw is
    /// recorded as reachable, like any other throw, so that an instantiation whose
    /// only problem are throws can be skipped. Generation resumes at the
    /// <c>throw</c> instruction.
    /// </summary>
    /// <remarks>
    /// The block is interpreted on an abstract evaluation stack to find out where
    /// the result of the failed instruction goes: through stack values, locals and
    /// the addresses of locals that calls fill in. The error belongs to the throw if
    /// the block ends in the throw of an exception that depends on it, and nothing
    /// that depends on it leaves the block, for example by being stored to a view.
    /// </remarks>
    /// <param name="exception">The error of the current instruction.</param>
    /// <param name="index">
    /// The index of the failed instruction. Set to the instruction before the
    /// <c>throw</c> if the error was deferred.
    /// </param>
    /// <param name="endOffset">The end of the current block.</param>
    /// <returns>
    /// <see langword="true"/> if the error was recorded as a reachable throw.
    /// </returns>
    private bool TryDeferThrowMessageError(
        InternalCompilerException exception,
        ref int index,
        int endOffset)
    {
        // Only unsupported constructs are part of a message; diagnostics with
        // identifiers and internal errors are reported as usual
        if (exception.InnerException is not NotSupportedException)
            return false;

        var stack = new List<MessageValue>();
        var errorLocals = new HashSet<int>(_unsupportedLocals.Keys);
        var exceptions = new List<(Type Type, Location Location)>();

        for (int i = Block.InstructionOffset; i < endOffset; ++i)
        {
            var instruction = DisassembledMethod[i];
            var instructionType = instruction.InstructionType;
            var (popCount, pushCount) = instruction.GetPushPopBehavior();

            // Values below the start of the block are not known
            var popped = new MessageValue[popCount];
            for (int j = popCount - 1; j >= 0; --j)
            {
                if (stack.Count < 1)
                    continue;
                popped[j] = stack[^1];
                stack.RemoveAt(stack.Count - 1);
            }

            int local = instructionType is ILInstructionType.Ldloc or
                ILInstructionType.Ldloca or ILInstructionType.Stloc
                ? instruction.GetArgumentAs<int>()
                : -1;
            bool isFromError = i == index;
            foreach (var value in popped)
                isFromError |= value.IsFromError;
            if (instructionType is ILInstructionType.Ldloc or
                ILInstructionType.Ldloca &&
                errorLocals.Contains(local))
            {
                isFromError = true;
            }

            // Values are consumed by the throw of the exception
            if (instructionType == ILInstructionType.Throw)
            {
                if (i > index &&
                    popped.Length > 0 &&
                    popped[0].IsFromError &&
                    exceptions.Count > 0)
                {
                    var (exceptionType, exceptionLocation) = exceptions[^1];
                    Location = exceptionLocation;
                    DeferThrow(GetReachableThrowException(
                        FrontendDisplay.Format(exceptionType)));
                    Block.Push(Builder.UndefinedValue);
                    index = i - 1;
                    return true;
                }
                return false;
            }

            // The last exception that is built from the failed value is thrown
            if (isFromError &&
                instructionType == ILInstructionType.Newobj &&
                instruction.GetArgumentAs<MethodBase>().DeclaringType is { } type &&
                typeof(Exception).IsAssignableFrom(type))
            {
                exceptions.Add((type, instruction.Location));
            }

            var result = new MessageValue(isFromError, null);
            switch (instructionType)
            {
                case ILInstructionType.Ldloca:
                    result = new MessageValue(isFromError, local);
                    break;
                case ILInstructionType.Ldflda:
                    result = new MessageValue(isFromError, popped[0].Local);
                    break;
                case ILInstructionType.Stloc:
                    if (isFromError)
                        errorLocals.Add(local);
                    break;
                case ILInstructionType.Dup:
                    stack.Add(popped[0]);
                    stack.Add(popped[0]);
                    continue;
                case ILInstructionType.Stfld:
                case ILInstructionType.Stobj:
                case ILInstructionType.Stind:
                    // Stores to locals stay in the message, stores to anything else
                    // leave it
                    if (popped[0].Local is { } target)
                    {
                        if (isFromError)
                            errorLocals.Add(target);
                    }
                    else if (isFromError)
                    {
                        return false;
                    }
                    break;
                case ILInstructionType.Call:
                case ILInstructionType.Callvirt:
                case ILInstructionType.Newobj:
                    // Calls fill in the locals they receive the address of, such as
                    // the handler of an interpolated string; a call that returns
                    // nothing and fills in no local has an effect elsewhere
                    bool hasLocal = false;
                    foreach (var value in popped)
                    {
                        if (value.Local is not { } address)
                            continue;
                        hasLocal = true;
                        if (isFromError)
                            errorLocals.Add(address);
                    }
                    if (isFromError && pushCount == 0 && !hasLocal)
                        return false;
                    break;
                default:
                    // Any other store has an effect elsewhere
                    if (isFromError && pushCount == 0 &&
                        instructionType is not (
                            ILInstructionType.Nop or
                            ILInstructionType.Pop))
                    {
                        return false;
                    }
                    break;
            }
            for (int j = 0; j < pushCount; ++j)
                stack.Add(result);
        }
        return false;
    }

    /// <summary>
    /// Generates code for the given block.
    /// </summary>
    private void GenerateCodeForBlock()
    {
        if (!SSABuilder.ProcessAndSeal(Block.BasicBlock))
            return;

        // Skip blocks that became unreachable after branch folding (e.g. the
        // dead target of a folded delegate-caching brtrue or type test) and
        // blocks without predecessors (dead IL). ProcessAndSeal above already
        // marked the block as processed so that SSA builder assertions pass,
        // but we must not generate code: the block may contain constructs that
        // are only valid because they are never executed, such as a throw.
        if (_unreachableBlocks.Contains(Block.BasicBlock) ||
            Block.BasicBlock.Predecessors.Length == 0 &&
            Block.BasicBlock != EntryBlock.BasicBlock)
        {
            return;
        }

        int endOffset = Block.InstructionOffset + Block.InstructionCount;
        for (int i = Block.InstructionOffset; i < endOffset; ++i)
        {
            var instruction = DisassembledMethod[i];
            CurrentInstructionOffset = instruction.Offset;
            CurrentInstructionIndex = i;

            // Setup debug information
            Location = instruction.Location;
            if (OverflowCheckLocation is null && IsSourceOverflowCheck(i))
                OverflowCheckLocation = Location;

            // Try to generate code for this instruction
            bool generated;
            try
            {
                generated = TryGenerateCode(instruction);
            }
            catch (InternalCompilerException exception) when (
                exception.InnerException is DelegateFieldException fieldException)
            {
                throw GetDelegateStorageException(fieldException);
            }
            catch (InternalCompilerException exception)
            {
                // An error in the message of a throw belongs to the throw; it was
                // recorded as a reachable throw and generation resumes there.
                // Any other internal compiler exception is re-thrown.
                if (!TryDeferThrowMessageError(exception, ref i, endOffset))
                {
                    if (exception.InnerException is ClassTypeException classException)
                        throw GetClassTypeException(classException.Message);
                    throw;
                }
                continue;
            }
            catch (DelegateFieldException exception)
            {
                throw GetDelegateStorageException(exception);
            }
            catch (ClassTypeException exception)
            {
                throw GetClassTypeException(exception.Message);
            }
            catch (FunctionPointerTypeException exception)
            {
                throw GetFunctionPointerException(exception.FieldPath);
            }
            catch (KernelCompilationException)
            {
                // Diagnostics already carry their locations
                throw;
            }
            catch (Exception e)
            {
                // Wrap generic exceptions with location information.
                throw Location.GetException(e);
            }
            if (!generated)
            {
                throw Location.GetNotSupportedException(
                    ErrorMessages.NotSupportedInstruction,
                    instruction,
                    Method.Name);
            }
        }

        // Handle implicit branches to successor blocks
        if (Block.BasicBlock.TerminationKind == BlockTerminationKind.Pending &&
            Block.BasicBlock.Successors.Length == 1)
        {
            Location = DisassembledMethod[endOffset].Location;
            Builder.CreateUnconditionalTermination(
                Block.BasicBlock.Successors[0]);
        }
        else if (Block.BasicBlock.TerminationKind == BlockTerminationKind.Pending &&
            Block.BasicBlock.Successors.Length == 0 &&
            _pendingThrow is not null)
        {
            // A block that ends in a reachable throw; the method fails anyway
            Builder.CreateReturnTermination(null);
        }

        // Try to seal successor back edges
        SSABuilder.TrySealSuccessors(Block.BasicBlock);
    }

    #endregion

    #region Verification

    /// <summary>
    /// Verifies a static-field load operation.
    /// </summary>
    /// <param name="field">The static field to load.</param>
    private void VerifyStaticFieldLoad(FieldInfo field)
    {
        Debug.Assert(field.IsStatic, "Invalid field");

        bool isMutable = (field.Attributes & FieldAttributes.InitOnly) !=
            FieldAttributes.InitOnly;
        if (isMutable &&
            Properties.StaticFieldMode < StaticFieldMode.MutableStaticFields)
        {
            // Allow all static fields in compiler-generated closure classes
            // (<>c). These include delegate caches (<>9__*) and closure
            // singletons (<>9). They're handled by CreateLoadStaticFieldValue
            // which returns a null pointer for the delegate devirtualization
            // mechanism.
            if (field.DeclaringType?.Name.StartsWith(
                "<>",
                StringComparison.Ordinal) == true)
            {
                return;
            }

            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportedLoadOfStaticField,
                field);
        }
    }

    /// <summary>
    /// Verifies a static-field store operation.
    /// </summary>
    /// <param name="field">The static field to store to.</param>
    private void VerifyStaticFieldStore(FieldInfo field)
    {
        Debug.Assert(field.IsStatic, "Invalid field");

        if (Properties.StaticFieldMode < StaticFieldMode.IgnoreStaticFieldStores)
        {
            // Allow stores to compiler-generated closure class fields.
            // These are no-ops in the IR (MakeStoreStaticField just pops).
            if (field.DeclaringType?.Name.StartsWith(
                "<>",
                StringComparison.Ordinal) == true)
            {
                return;
            }

            throw Location.GetNotSupportedException(
                ErrorMessages.NotSupportedStoreToStaticField,
                field);
        }
    }

    #endregion

    #region Code Generation

    /// <summary>
    /// Realizes a no-operation instruction.
    /// </summary>
    private static void MakeNop() { }

    /// <summary>
    /// Realizes a trap instruction.
    /// </summary>
    private static void MakeTrap() { }

    /// <summary>
    /// Converts the given value (already loaded) into its corresponding
    /// evaluation-stack representation.
    /// </summary>
    /// <param name="value">The source value to load (already loaded).</param>
    /// <param name="flags">The conversion flags.</param>
    private Value LoadOntoEvaluationStack(Value value, ConvertFlags flags)
    {
        Debug.Assert(value != null, "Invalid value to load");

        // Extent small basic types
        switch (value.BasicValueType)
        {
            case BasicValueType.Int8:
            case BasicValueType.Int16:
                return CreateConversion(
                    value,
                    ModuleBuilder.GetPrimitiveType(BasicValueType.Int32),
                    flags.ToSourceUnsignedFlags());
            default:
                return value;
        }
    }

    /// <summary>
    /// Realizes an indirect load instruction.
    /// </summary>
    /// <param name="address">The source address.</param>
    /// <param name="type">The target type.</param>
    /// <param name="flags">The conversion flags.</param>
    private Value CreateLoad(Value address, TypeValue type, ConvertFlags flags)
    {
        if (address.Type is not PointerType)
            throw Location.GetInvalidOperationException();

        address = CreateConversion(
            address,
            ModuleBuilder.CreatePointerType(type, MemoryAddressSpace.Generic),
            ConvertFlags.None);
        var value = Builder.CreateLoad(Location, address);
        return LoadOntoEvaluationStack(value, flags);
    }

    /// <summary>
    /// Realizes an indirect store instruction.
    /// </summary>
    /// <param name="address">The target address.</param>
    /// <param name="value">The value to store.</param>
    private void CreateStore(Value address, Value value)
    {
        if (address.Type is not PointerType)
            throw Location.GetInvalidOperationException();

        address = CreateConversion(
            address,
            ModuleBuilder.CreatePointerType(value.Type, MemoryAddressSpace.Generic),
            ConvertFlags.None);
        Builder.CreateStore(Location, address, value);
    }

    /// <summary>
    /// Realizes a duplicate operation.
    /// </summary>
    private void MakeDup() => Block.Dup();

    /// <summary>
    /// Realizes a pop operation.
    /// </summary>
    private void MakePop() => Block.Pop();

    /// <summary>
    /// Realizes an internal load-token operation.
    /// </summary>
    /// <param name="handleValue">The managed handle object.</param>
    private void MakeLoadToken(object handleValue)
    {
        var handle = Builder.CreateRuntimeHandle(
            Location,
            handleValue);
        Block.Push(handle);
    }

    #endregion
}

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GenerationContext.HelperScope.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System.Collections.Generic;
using System.Linq;

namespace ILGPUC.Backends;

/// <summary>
/// A parameter that passes a name from the scope of the kernel function on to a
/// helper method: a built-in parameter of the kernel or a global declared in the
/// kernel function.
/// </summary>
/// <param name="Declaration">The parameter declaration in the helper.</param>
/// <param name="Argument">The argument passed by callers.</param>
readonly record struct HelperScopeParameter(string Declaration, string Argument);

partial class GenerationContext
{
    private Dictionary<Method, HelperScopeParameter[]>? _helperScopeParameters;
    private Dictionary<Method, Global[]>? _helperScopeGlobals;
    private Dictionary<Method, HashSet<string>>? _helperScopeBuiltIns;

    /// <summary>
    /// Returns the globals declared in the kernel function that a helper method
    /// or one of its callees uses, ordered by their ids. Globals of address
    /// spaces the backend declares at file scope are not included.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <returns>The globals, empty for the entry point.</returns>
    public IReadOnlyList<Global> GetHelperScopeGlobals(Method method)
    {
        _helperScopeGlobals ??= ComputeHelperScopeGlobals();
        return _helperScopeGlobals.TryGetValue(method, out var globals)
            ? globals
            : [];
    }

    /// <summary>
    /// Returns the parameters a helper method takes in addition to its own to
    /// see the names that only exist in the kernel function: the built-in
    /// parameters of the kernel (Metal) and the globals the backend declares in
    /// the kernel function (e.g. threadgroup and thread memory on Metal, local
    /// memory on OpenCL), which the helper or one of its callees uses. Every
    /// caller has these names in scope and passes them on. Built-ins nobody in
    /// the call tree reads are not passed.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <returns>The parameters, empty for the entry point.</returns>
    public IReadOnlyList<HelperScopeParameter> GetHelperScopeParameters(Method method)
    {
        _helperScopeParameters ??= ComputeHelperScopeParameters();
        return _helperScopeParameters.TryGetValue(method, out var parameters)
            ? parameters
            : [];
    }

    /// <summary>
    /// Computes the kernel-scope globals and built-ins of all helper methods.
    /// </summary>
    private Dictionary<Method, Global[]> ComputeHelperScopeGlobals()
    {
        var entryPoint = Module.EntryPoint;
        var builtInNames = LanguageConfig.GetHelperBuiltInParameters()
            .Select(builtIn => builtIn.Argument)
            .ToArray();

        // Collect the function-scoped globals and built-ins each method uses and
        // its callees
        var globals = new Dictionary<Method, HashSet<Global>>();
        var builtIns = new Dictionary<Method, HashSet<string>>();
        var callees = new Dictionary<Method, HashSet<Method>>();
        foreach (var method in Module.Methods)
        {
            if (method == entryPoint || !method.HasImplementation)
                continue;
            var used = new HashSet<Global>();
            var usedBuiltIns = new HashSet<string>();
            var called = new HashSet<Method>();
            method.ForEachValue<Value<Method>>(value =>
            {
                if (value is MethodCall call && call.Target.HasImplementation)
                    called.Add(call.Target);
                if (builtInNames.Length > 0 &&
                    IntrinsicEmitter.TryEmitThreadBuiltIn(value) is { } builtIn)
                {
                    usedBuiltIns.Add(GetBuiltInName(builtIn, builtInNames));
                }
                foreach (var operand in value.Values)
                {
                    if (operand is Global global &&
                        !LanguageConfig.IsFileScopeAddressSpace(global.AddressSpace))
                    {
                        used.Add(global);
                    }
                }
            });
            globals[method] = used;
            builtIns[method] = usedBuiltIns;
            callees[method] = called;
        }

        // Propagate the globals and built-ins of callees to their callers
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var (method, called) in callees)
            {
                var used = globals[method];
                var usedBuiltIns = builtIns[method];
                int count = used.Count + usedBuiltIns.Count;
                foreach (var callee in called)
                {
                    if (globals.TryGetValue(callee, out var calleeGlobals))
                        used.UnionWith(calleeGlobals);
                    if (builtIns.TryGetValue(callee, out var calleeBuiltIns))
                        usedBuiltIns.UnionWith(calleeBuiltIns);
                }
                changed |= used.Count + usedBuiltIns.Count != count;
            }
        }

        _helperScopeBuiltIns = builtIns;
        var result = new Dictionary<Method, Global[]>();
        foreach (var (method, used) in globals)
            result[method] = [.. used.OrderBy(g => g.Id)];
        return result;
    }

    /// <summary>
    /// Returns the declared built-in that the expression of a thread or group
    /// device constant reads. The expressions the intrinsic emitter returns must
    /// start with exactly one declared built-in name, as in <c>name.x</c>, since
    /// helpers receive the built-ins by that name.
    /// </summary>
    /// <param name="expression">The built-in expression.</param>
    /// <param name="builtInNames">The names of the declared built-ins.</param>
    /// <exception cref="System.InvalidOperationException">
    /// The expression starts with no declared built-in or with several.
    /// </exception>
    internal static string GetBuiltInName(
        string expression,
        IReadOnlyList<string> builtInNames)
    {
        string? found = null;
        foreach (var name in builtInNames)
        {
            if (!IsBuiltInUse(expression, name))
                continue;
            if (found is not null)
            {
                throw new System.InvalidOperationException(
                    $"The built-in expression '{expression}' reads several " +
                    "declared built-ins");
            }
            found = name;
        }
        return found ?? throw new System.InvalidOperationException(
            $"The built-in expression '{expression}' does not start with a " +
            "declared built-in");
    }

    /// <summary>
    /// Returns true if an expression like <c>name.x</c> reads the built-in name.
    /// </summary>
    private static bool IsBuiltInUse(string expression, string name) =>
        expression.StartsWith(name, System.StringComparison.Ordinal) &&
        (expression.Length == name.Length || expression[name.Length] == '.');

    /// <summary>
    /// Returns the helper methods that read <c>Grid.Index</c> or
    /// <c>Grid.Dimension</c> or call a helper that does.
    /// </summary>
    private HashSet<Method> ComputeGridUsers()
    {
        var entryPoint = Module.EntryPoint;
        var users = new HashSet<Method>();
        var callers = new Dictionary<Method, HashSet<Method>>();
        foreach (var method in Module.Methods)
        {
            if (method == entryPoint || !method.HasImplementation)
                continue;
            method.ForEachValue<Value<Method>>(value =>
            {
                if (value is GridIndexValue or GridDimensionValue)
                    users.Add(method);
                foreach (var operand in value.Values)
                {
                    if (operand is GridIndexValue or GridDimensionValue)
                        users.Add(method);
                }
                if (value is MethodCall call && call.Target.HasImplementation)
                {
                    if (!callers.TryGetValue(call.Target, out var targetCallers))
                        callers[call.Target] = targetCallers = [];
                    targetCallers.Add(method);
                }
            });
        }

        // Propagate the users to their callers
        var pending = new Stack<Method>(users);
        while (pending.Count > 0)
        {
            if (!callers.TryGetValue(pending.Pop(), out var methodCallers))
                continue;
            foreach (var caller in methodCallers)
            {
                if (users.Add(caller))
                    pending.Push(caller);
            }
        }
        return users;
    }

    /// <summary>
    /// Computes the helper scope parameters of all helper methods.
    /// </summary>
    private Dictionary<Method, HelperScopeParameter[]> ComputeHelperScopeParameters()
    {
        var entryPoint = Module.EntryPoint;
        var builtIns = LanguageConfig.GetHelperBuiltInParameters().ToArray();

        var gridUsers = UsesChunkedGrid ? ComputeGridUsers() : [];
        var typeEmitter = new TypeEmitter(this);
        var result = new Dictionary<Method, HelperScopeParameter[]>();
        foreach (var method in Module.Methods)
        {
            if (method == entryPoint || !method.HasImplementation)
                continue;
            var globals = GetHelperScopeGlobals(method);
            var usedBuiltIns = _helperScopeBuiltIns!.GetValueOrDefault(method);
            var parameters = new List<HelperScopeParameter>(
                usedBuiltIns is null
                    ? []
                    : builtIns.Where(b => usedBuiltIns.Contains(b.Argument)));
            if (gridUsers.Contains(method))
            {
                // The group offset and grid dimension of the chunked launch
                foreach (var name in new[]
                {
                    EntryPointLaunch.GroupOffsetParameterName,
                    EntryPointLaunch.GridDimensionParameterName,
                })
                {
                    parameters.Add(new(
                        $"{LanguageConfig.LaunchExtentTypeName} {name}",
                        name));
                }
            }
            foreach (var global in globals)
            {
                var keyword = LanguageConfig.GetAddressSpaceKeyword(global.AddressSpace);
                var typeName = LanguageConfig.GetQualifiedTypeName(
                    typeEmitter.GetTypeName(global.AllocType),
                    keyword);
                var name = GetValueName(global);
                parameters.Add(new(
                    $"{typeName}* {name}",
                    global.ArrayLength.HasValue ? name : "&" + name));
            }
            if (parameters.Count > 0)
                result[method] = [.. parameters];
        }
        return result;
    }
}

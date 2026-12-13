// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: GenerationContext.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.CodeGeneration;
using ILGPU.Util;
using ILGPUC.IR;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace ILGPUC.Backends;

/// <summary>
/// Represents the context for code generation, maintaining state and helpers
/// during the source code emission process.
/// </summary>
/// <param name="module">The module being compiled.</param>
/// <param name="languageConfig">The language configuration.</param>
/// <param name="writer">The text writer for output.</param>
/// <param name="launch">How the entry point is launched.</param>
sealed partial class GenerationContext(
    Module module,
    LanguageConfiguration languageConfig,
    TextWriter writer,
    EntryPointLaunch launch)
{
    private readonly Stack<int> _indentStack = new();
    private int _currentIndent;
    private readonly GlobalValueMap<string> _valueNames =
        module.CreateGlobalMap<string>();
    private int _nextTempId;
    private readonly GlobalValueSet _variableAllocations = module.CreateGlobalSet();

    /// <summary>
    /// Returns the module being compiled.
    /// </summary>
    public Module Module { get; } = module;

    /// <summary>
    /// Returns the language-specific configuration.
    /// </summary>
    public LanguageConfiguration LanguageConfig { get; } = languageConfig;

    /// <summary>
    /// Returns true if thread-local arrays and allocations start one element
    /// into a longer array, which the language needs and the module allows.
    /// </summary>
    public bool OffsetsLocalArrays =>
        LanguageConfig.OffsetsLocalArrays && Module.EnableMetalNullSafeLocals;

    /// <summary>
    /// Returns how the entry point is launched.
    /// </summary>
    public EntryPointLaunch Launch { get; } = launch;

    /// <summary>
    /// Returns true if the entry point receives the hidden launch parameters
    /// (see <see cref="EntryPointLaunch.GetHiddenParameterNames"/>): on the
    /// backends that compute the index from thread built-ins.
    /// </summary>
    public bool UsesHiddenLaunchParameters =>
        LanguageConfig.SkipsIndexParameter
        && LanguageConfig.LaunchExtentTypeName is not null;

    /// <summary>
    /// Returns true if <c>Grid.Index</c> and <c>Grid.Dimension</c> come from
    /// the hidden group offset and grid dimension of a chunked launch instead
    /// of the built-ins, which only describe the current chunk.
    /// </summary>
    public bool UsesChunkedGrid => UsesHiddenLaunchParameters && Launch.IsChunked;

    /// <summary>
    /// Gets the intrinsic emitter for generating language-specific intrinsic calls.
    /// </summary>
    public IntrinsicEmitter IntrinsicEmitter { get; } =
        languageConfig.CreateIntrinsicEmitter();

    #region Writing

    /// <summary>
    /// Gets or sets the directive written in front of every non-empty line, such
    /// as a #line directive that maps each line to a source line, or null.
    /// </summary>
    public string? LineDirective { get; set; }

    /// <summary>
    /// Writes a line of text with the current indentation.
    /// </summary>
    public void WriteLine(string text = "")
    {
        if (!string.IsNullOrEmpty(text))
        {
            if (LineDirective is not null)
            {
                WriteIndent();
                writer.WriteLine(LineDirective);
            }
            WriteIndent();
            writer.WriteLine(text);
        }
        else
        {
            writer.WriteLine();
        }
    }

    /// <summary>
    /// Writes text without a newline.
    /// </summary>
    public void Write(string text) => writer.Write(text);

    /// <summary>
    /// Writes the current indentation.
    /// </summary>
    private void WriteIndent()
    {
        for (int i = 0; i < _currentIndent; i++)
            writer.Write("  ");
    }

    /// <summary>
    /// Increases the indentation level.
    /// </summary>
    public void PushIndent()
    {
        _indentStack.Push(_currentIndent);
        _currentIndent++;
    }

    /// <summary>
    /// Decreases the indentation level.
    /// </summary>
    public void PopIndent()
    {
        if (_indentStack.Count > 0)
            _currentIndent = _indentStack.Pop();
        else
            _currentIndent = Math.Max(0, _currentIndent - 1);
    }

    #endregion

    #region Naming

    /// <summary>
    /// Gets or creates a name for a value.
    /// </summary>
    public string GetValueName(Value value)
    {
        if (_valueNames.TryGetValue(value, out var name))
            return name.AsNotNull();

        // Generate a new name
        name = GenerateValueName(value);
        _valueNames[value] = name;
        return name;
    }

    /// <summary>
    /// Assigns a specific name to a value.
    /// </summary>
    public void SetValueName(Value value, string name) =>
        _valueNames[value] = name;

    /// <summary>
    /// Generates a name for a value based on its type.
    /// </summary>
    public string GenerateValueName(Value value) =>
        value switch
        {
            Method method => GetMethodName(method),
            Global global => $"global_{global.Id}",
            Parameter param => GetIdentifier($"param_{param.Index}_{param.Name}"),
            BasicBlock block => $"block_{block.Id}",
            _ => $"tmp_{_nextTempId++}"
        };

    /// <summary>
    /// Generates a name for a value based on its type. External methods with an
    /// <see cref="ExternalAttribute"/> are functions of the target language, such
    /// as the CUDA math functions of <c>CudaLibDevice</c>, and keep their name.
    /// </summary>
    public static string GetMethodName(Method method) =>
        method.ExternalName ?? GetIdentifier($"method_{method.Name}_{method.Id}");

    /// <summary>
    /// Generates a class name from a method (without the "method_" prefix).
    /// </summary>
    public static string GetClassName(Method method) =>
        GetIdentifier($"{method.Name}_{method.Id}");

    /// <summary>
    /// Sanitizes an identifier to be valid in the target language.
    /// </summary>
    private static string GetIdentifier(string identifier)
    {
        // Remove invalid characters and replace with underscores
        var result = SanitizeIdentifierRegex().Replace(identifier, "_");

        // Ensure it doesn't start with a digit
        if (char.IsDigit(result[0]))
            result = "_" + result;

        return result;
    }

    private readonly HashSet<string> _declaredNames = [];

    /// <summary>
    /// Returns "var " the first time a name is declared and "" afterwards,
    /// so statement emitters can re-emit a value (e.g. loop-header values
    /// re-emitted inside the loop body) as an assignment instead of an
    /// illegal duplicate declaration in the nested scope.
    /// </summary>
    public string DeclarePrefix(string name) =>
        _declaredNames.Add(name) ? "var " : "";

    #endregion

    #region Variable Tracking

    /// <summary>
    /// Marks a value as needing a variable allocation.
    /// </summary>
    public void MarkNeedsVariable(Value value) =>
        _variableAllocations.Add(value);

    /// <summary>
    /// Checks if a value has been allocated a variable.
    /// </summary>
    public bool NeedsVariable(Value value) =>
        _variableAllocations.Contains(value);

    #endregion

    #region Scopes

    /// <summary>
    /// Opens a new scope with curly braces.
    /// </summary>
    public void OpenScope()
    {
        WriteLine("{");
        PushIndent();
    }

    /// <summary>
    /// Closes the current scope.
    /// </summary>
    public void CloseScope()
    {
        PopIndent();
        WriteLine("}");
    }

    #region Helper Functions

    private SortedDictionary<string, string>? _helperFunctions;

    /// <summary>
    /// Returns the definitions of the helper functions the generated code
    /// calls, ordered by their names.
    /// </summary>
    public IEnumerable<string> HelperFunctions =>
        _helperFunctions?.Values ?? Enumerable.Empty<string>();

    /// <summary>
    /// Adds a helper function the generated code calls, which the code
    /// generator defines in the header of the source, unless it is added
    /// already.
    /// </summary>
    /// <param name="name">The name of the function.</param>
    /// <param name="definition">Creates the definition of the function.</param>
    /// <returns>The name of the function.</returns>
    public string AddHelperFunction(string name, Func<string> definition)
    {
        _helperFunctions ??= new(StringComparer.Ordinal);
        if (!_helperFunctions.ContainsKey(name))
            _helperFunctions.Add(name, definition());
        return name;
    }

    #endregion

    [GeneratedRegex(@"[^a-zA-Z0-9_]")]
    private static partial Regex SanitizeIdentifierRegex();

    #endregion
}

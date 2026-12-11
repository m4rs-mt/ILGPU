// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelDispatchRegistry.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;

namespace ILGPU.Runtime;

/// <summary>
/// Connects generic kernel launches in one assembly with kernels compiled by the
/// build of another assembly.
/// </summary>
/// <remarks>
/// A library that launches a kernel from public generic code only compiles the
/// instantiations it uses itself. An application that calls the library with other
/// type arguments compiles the missing instantiations in its own build and registers
/// a launcher for each of them here; the library's generated dispatch code looks the
/// launcher up when it has no kernel of its own. This class is used by code that
/// ILGPU generates and is not meant to be called directly.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class KernelDispatchRegistry
{
    /// <summary>
    /// Identifies a launcher by its dispatch point, the type arguments of the kernel
    /// it was compiled for, and its delegate type. The delegate type alone does not
    /// identify the instantiation: type arguments that do not occur in the kernel's
    /// parameters, such as an operation type, leave no trace in it.
    /// </summary>
    private readonly struct LauncherKey : IEquatable<LauncherKey>
    {
        private readonly string _key;
        private readonly Type[] _typeArguments;
        private readonly Type _delegateType;

        public LauncherKey(string key, Type[] typeArguments, Type delegateType)
        {
            _key = key;
            _typeArguments = typeArguments;
            _delegateType = delegateType;
        }

        public bool Equals(LauncherKey other)
        {
            if (!string.Equals(_key, other._key, StringComparison.Ordinal) ||
                _delegateType != other._delegateType ||
                _typeArguments.Length != other._typeArguments.Length)
            {
                return false;
            }
            for (int i = 0; i < _typeArguments.Length; ++i)
            {
                if (_typeArguments[i] != other._typeArguments[i])
                    return false;
            }
            return true;
        }

        public override bool Equals(object? obj) =>
            obj is LauncherKey other && Equals(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(_key, StringComparer.Ordinal);
            hash.Add(_delegateType);
            foreach (var typeArgument in _typeArguments)
                hash.Add(typeArgument);
            return hash.ToHashCode();
        }
    }

    private static readonly ConcurrentDictionary<LauncherKey, Delegate> _launchers =
        new();

    /// <summary>
    /// Registers a launcher for the dispatch point <paramref name="key"/> and the
    /// type arguments of the kernel it was compiled for. The first launcher
    /// registered for a combination is kept: assemblies that compile the same
    /// instantiation register equivalent launchers.
    /// </summary>
    /// <param name="key">The dispatch key, <c>{assembly}:{dispatch class}</c>.</param>
    /// <param name="typeArguments">
    /// The type arguments of the kernel, in the order of the dispatch method's type
    /// parameters.
    /// </param>
    /// <param name="launcher">The launcher.</param>
    public static void Register(string key, Type[] typeArguments, Delegate launcher)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(typeArguments);
        ArgumentNullException.ThrowIfNull(launcher);
        _launchers.TryAdd(
            new LauncherKey(key, typeArguments, launcher.GetType()),
            launcher);
    }

    /// <summary>
    /// Returns the launcher of type <typeparamref name="TDelegate"/> registered for
    /// the dispatch point <paramref name="key"/> and the given type arguments, if
    /// any.
    /// </summary>
    /// <typeparam name="TDelegate">The launcher type.</typeparam>
    /// <param name="key">The dispatch key.</param>
    /// <param name="typeArguments">The type arguments of the kernel.</param>
    /// <param name="launcher">The launcher, if one is registered.</param>
    /// <returns>True if a launcher is registered.</returns>
    public static bool TryGetLauncher<TDelegate>(
        string key,
        Type[] typeArguments,
        [NotNullWhen(true)] out TDelegate? launcher)
        where TDelegate : Delegate
    {
        launcher = _launchers.TryGetValue(
            new LauncherKey(key, typeArguments, typeof(TDelegate)),
            out var registered)
            ? (TDelegate)registered
            : null;
        return launcher is not null;
    }
}

/// <summary>
/// Describes, for the build of other assemblies, which kernel instantiations the
/// public generic methods of this assembly launch. Written by the ILGPU build and
/// read by the builds of assemblies that reference this one.
/// </summary>
/// <param name="summary">The description in the ILGPU build's JSON format.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public sealed class KernelDispatchSummaryAttribute(string summary) : Attribute
{
    /// <summary>
    /// Returns the description in the ILGPU build's JSON format.
    /// </summary>
    public string Summary { get; } = summary;
}

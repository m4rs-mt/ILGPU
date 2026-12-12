// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: KernelCompilationErrors.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPUC.IR;
using ILGPUC.Roslyn.Algorithms;
using ILGPUC.Roslyn.Analysis;
using Microsoft.CodeAnalysis.Text;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Reflection;
using RoslynLocation = Microsoft.CodeAnalysis.Location;

namespace ILGPUC.Roslyn.Generation;

/// <summary>
/// The exception that is thrown when compiling a kernel of an ilgpuc build
/// fails with an error that is reported as a diagnostic.
/// </summary>
/// <param name="diagnostic">The diagnostic to report.</param>
/// <param name="innerException">The compilation error.</param>
[SuppressMessage(
    "Design",
    "CA1032:Implement standard exception constructors",
    Justification = "Every error is reported as a diagnostic")]
sealed class KernelDiagnosticException(
    KernelDiagnostic diagnostic,
    Exception innerException)
    : Exception(diagnostic.ToString(), innerException)
{
    /// <summary>
    /// Returns the diagnostic to report.
    /// </summary>
    public KernelDiagnostic Diagnostic { get; } = diagnostic;
}

/// <summary>
/// Converts errors and warnings of the kernel compiler into diagnostics of ilgpuc
/// builds.
/// </summary>
static class KernelCompilationErrors
{
    /// <summary>
    /// Converts the given kernel compilation error into a diagnostic: errors
    /// thrown as <see cref="KernelCompilationException"/> keep their
    /// identifiers, and unsupported constructs reported by the compiler are
    /// reported as <see cref="KernelDiagnostic.UnsupportedConstructId"/>.
    /// Diagnostics without a source location are reported at the given
    /// launch site. Errors of the kernels of an ILGPU algorithm call are reported
    /// at the user's code (see <see cref="MapToAlgorithmCall"/>).
    /// </summary>
    /// <param name="exception">The compilation error.</param>
    /// <param name="launchSite">
    /// The location of the launch site whose kernel was compiled.
    /// </param>
    /// <param name="diagnostic">The created diagnostic.</param>
    /// <param name="algorithm">
    /// The algorithm call whose kernel was compiled, or null for user kernels.
    /// </param>
    /// <returns>True if the error is reported as a diagnostic.</returns>
    public static bool TryCreateDiagnostic(
        Exception exception,
        RoslynLocation launchSite,
        out KernelDiagnostic? diagnostic,
        AlgorithmKernelContext? algorithm = null)
    {
        if (exception is AggregateException { InnerExceptions.Count: 1 } aggregate)
            exception = aggregate.InnerExceptions[0];

        switch (exception)
        {
            case KernelCompilationException compilationException:
                diagnostic = new(
                    compilationException.Id,
                    compilationException.Message,
                    GetLocation(compilationException.Location, launchSite));
                break;
            case InternalCompilerException
            {
                InnerException: NotSupportedException notSupported,
            } internalException:
                diagnostic = new(
                    KernelDiagnostic.UnsupportedConstructId,
                    string.Format(
                        ErrorMessages.KernelDiagnosticUnsupportedConstruct,
                        notSupported.Message),
                    GetLocation(internalException.SourceLocation, launchSite));
                break;
            case NotSupportedException notSupported:
                diagnostic = new(
                    KernelDiagnostic.UnsupportedConstructId,
                    string.Format(
                        ErrorMessages.KernelDiagnosticUnsupportedConstruct,
                        notSupported.Message),
                    launchSite);
                break;
            default:
                diagnostic = null;
                return false;
        }
        if (algorithm is not null)
            diagnostic = MapToAlgorithmCall(exception, diagnostic, algorithm);
        return true;
    }

    /// <summary>
    /// Maps an error of a kernel of an ILGPU algorithm call to the user's code: an
    /// unsupported operation of a collective that is the target of one of the
    /// kernel's delegates becomes
    /// <see cref="KernelDiagnostic.UnsupportedAlgorithmOperationId"/> at the user's
    /// argument that passes it; every other error becomes
    /// <see cref="BuildDiagnosticCodes.AlgorithmNotCompilable"/> at the call, with
    /// the inner error and its location in the message.
    /// </summary>
    /// <param name="exception">The compilation error.</param>
    /// <param name="inner">The diagnostic of the error.</param>
    /// <param name="algorithm">The algorithm call.</param>
    /// <returns>The diagnostic at the user's code.</returns>
    public static KernelDiagnostic MapToAlgorithmCall(
        Exception exception,
        KernelDiagnostic inner,
        AlgorithmKernelContext algorithm)
    {
        if (exception is KernelCompilationException
            {
                UnsupportedOperation: { Operation: { } operation } unsupported,
            } &&
            algorithm.FindArgument(operation) is { } argument)
        {
            return new KernelDiagnostic(
                KernelDiagnostic.UnsupportedAlgorithmOperationId,
                string.Format(
                    CultureInfo.InvariantCulture,
                    ErrorMessages.KernelDiagnosticUnsupportedAlgorithmOperation,
                    algorithm.DisplayName,
                    argument.ParameterName,
                    unsupported.Collective),
                argument.Location);
        }
        return new KernelDiagnostic(
            BuildDiagnosticCodes.AlgorithmNotCompilable,
            $"ILGPU algorithm '{algorithm.DiagnosticName} cannot be compiled for " +
            $"this call: " +
            AlgorithmInstantiation.FormatInner(inner.Id, inner.Message, inner.Location),
            algorithm.CallLocation);
    }

    /// <summary>
    /// Converts the given warning about kernel code into a diagnostic. Warnings
    /// without a source location are reported at the given launch site, if any.
    /// Warnings about the kernels of an ILGPU algorithm call are reported at the
    /// call with their own id, and with the inner location in the message.
    /// </summary>
    /// <param name="warning">The warning.</param>
    /// <param name="launchSite">
    /// The location of the launch site whose kernel was compiled, if known.
    /// </param>
    /// <param name="algorithm">
    /// The algorithm call whose kernel was compiled, or null for user kernels.
    /// </param>
    /// <returns>The created diagnostic.</returns>
    public static BuildDiagnostic CreateWarning(
        KernelCompilationWarning warning,
        RoslynLocation? launchSite,
        AlgorithmKernelContext? algorithm = null)
    {
        var location = GetFileLocation(warning.Location) ?? launchSite;
        if (algorithm is null)
            return BuildDiagnostic.Warning(warning.Id, location, warning.Message);
        return BuildDiagnostic.Warning(
            warning.Id,
            algorithm.CallLocation,
            $"In ILGPU algorithm '{algorithm.DiagnosticName}: " +
            AlgorithmInstantiation.FormatInner(warning.Id, warning.Message, location));
    }

    /// <summary>
    /// Returns the source location of a diagnostic: the given location if it
    /// refers to a file, and the given launch site otherwise.
    /// </summary>
    /// <param name="location">The location of the error.</param>
    /// <param name="launchSite">The location of the launch site.</param>
    /// <returns>The source location to report the diagnostic at.</returns>
    private static RoslynLocation GetLocation(
        Location? location,
        RoslynLocation launchSite) =>
        GetFileLocation(location) ?? launchSite;

    /// <summary>
    /// Returns the source location of the given location if it refers to a file.
    /// </summary>
    /// <param name="location">The location.</param>
    /// <returns>The source location, or null.</returns>
    private static RoslynLocation? GetFileLocation(Location? location)
    {
        if (location is not FileLocation fileLocation)
            return null;

        // Sequence points use one-based lines and columns
        var start = new LinePosition(
            Math.Max(fileLocation.StartLine - 1, 0),
            Math.Max(fileLocation.StartColumn - 1, 0));
        var end = new LinePosition(
            Math.Max(fileLocation.EndLine - 1, start.Line),
            Math.Max(fileLocation.EndColumn - 1, 0));
        return RoslynLocation.Create(
            fileLocation.FileName,
            default,
            new LinePositionSpan(start, end < start ? start : end));
    }
}

/// <summary>
/// A user argument of an ILGPU algorithm call that passes a delegate to the call.
/// </summary>
/// <param name="Location">The location of the argument in the user's code.</param>
/// <param name="ParameterName">
/// The name of the parameter of the algorithm method that the argument binds to.
/// </param>
sealed record AlgorithmArgument(RoslynLocation Location, string ParameterName);

/// <summary>
/// The algorithm call whose kernel is compiled, with which the errors and warnings of
/// the kernel are reported at the user's code.
/// </summary>
/// <param name="DisplayName">The public name of the algorithm of the call.</param>
/// <param name="DiagnosticName">
/// The public name with the location of the call (see
/// <see cref="AlgorithmCall.DiagnosticName"/>).
/// </param>
/// <param name="CallLocation">The location of the call in the user's code.</param>
/// <param name="ResolveKey">
/// Resolves the key of a delegate target to the target method in the assembly the
/// kernel is compiled from.
/// </param>
/// <param name="DelegateKeys">The keys of the delegates the kernel binds.</param>
/// <param name="Arguments">
/// The user arguments registered under each key, sorted by their location.
/// </param>
sealed record AlgorithmKernelContext(
    string DisplayName,
    string DiagnosticName,
    RoslynLocation CallLocation,
    Func<string, MethodBase?> ResolveKey,
    IReadOnlyList<string> DelegateKeys,
    IReadOnlyDictionary<string, IReadOnlyList<AlgorithmArgument>> Arguments)
{
    /// <summary>
    /// Creates the context of a call.
    /// </summary>
    /// <param name="call">The algorithm call.</param>
    /// <param name="resolveKey">Resolves the key of a delegate target.</param>
    /// <param name="delegateKeys">The keys of the delegates the kernel binds.</param>
    /// <param name="arguments">The user arguments registered under each key.</param>
    public static AlgorithmKernelContext Create(
        AlgorithmCall call,
        Func<string, MethodBase?> resolveKey,
        IReadOnlyList<string> delegateKeys,
        IReadOnlyDictionary<string, IReadOnlyList<AlgorithmArgument>> arguments) =>
        new(
            call.DisplayName,
            call.DiagnosticName,
            call.Location,
            resolveKey,
            delegateKeys,
            arguments);

    /// <summary>
    /// Returns the first user argument, by location, that passes the given method
    /// as one of the delegates of the kernel, or null if there is none.
    /// </summary>
    /// <param name="operation">The method of an operation.</param>
    public AlgorithmArgument? FindArgument(MethodBase operation)
    {
        foreach (var key in DelegateKeys)
        {
            if (ResolveKey(key) is not { } target || !IsSameMethod(target, operation))
                continue;
            if (Arguments.TryGetValue(key, out var arguments) && arguments.Count > 0)
                return arguments[0];
        }
        return null;
    }

    /// <summary>
    /// Returns true if both methods are the same method of the same module.
    /// </summary>
    private static bool IsSameMethod(MethodBase first, MethodBase second) =>
        first == second ||
        first.Module == second.Module && first.MetadataToken == second.MetadataToken;
}

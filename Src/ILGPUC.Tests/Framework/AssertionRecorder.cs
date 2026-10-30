// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: AssertionRecorder.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.Framework;

/// <summary>
/// Records the <see cref="Debug.Assert(bool)"/> failures of the compiler code that runs
/// in the current asynchronous flow while the recorder is active. The test host does not
/// fail on assertions, so tests use it to check that compiling a kernel trips none.
/// </summary>
sealed class AssertionRecorder : IDisposable
{
    /// <summary>
    /// Forwards assertion failures to the recorder of the current flow, if any.
    /// </summary>
    private sealed class Listener : TraceListener
    {
        public override void Fail(string? message, string? detailMessage) =>
            s_current.Value?._failures.Add(
                string.IsNullOrEmpty(detailMessage)
                    ? message ?? string.Empty
                    : $"{message}: {detailMessage}");

        public override void Write(string? message) { }

        public override void WriteLine(string? message) { }
    }

    private static readonly AsyncLocal<AssertionRecorder?> s_current = new();
    private static readonly Lazy<Listener> s_listener = new(() =>
    {
        // First in line: the test host's own listener may throw on a failure,
        // which the compiler can catch before later listeners see it
        var listener = new Listener();
        Trace.Listeners.Insert(0, listener);
        return listener;
    });

    private readonly List<string> _failures = [];
    private readonly AssertionRecorder? _previous;

    private AssertionRecorder()
    {
        _ = s_listener.Value;
        _previous = s_current.Value;
        s_current.Value = this;
    }

    /// <summary>
    /// Starts recording the assertion failures of the current flow.
    /// </summary>
    public static AssertionRecorder Start() => new();

    /// <summary>
    /// Returns true if a recorder is active in the current flow.
    /// </summary>
    public static bool IsRecording => s_current.Value is not null;

    /// <summary>
    /// Runs <paramref name="compile"/> like <see cref="Run{T}(Func{T})"/>, unless a
    /// recorder is already active in the current flow, which then keeps the failures.
    /// </summary>
    public static T Record<T>(Func<T> compile) =>
        IsRecording ? compile() : Run(compile);

    /// <summary>
    /// Runs <paramref name="compile"/> like <see cref="RunAsync{T}(Func{Task{T}})"/>,
    /// unless a recorder is already active in the current flow, which then keeps the
    /// failures.
    /// </summary>
    public static Task<T> RecordAsync<T>(Func<Task<T>> compile) =>
        IsRecording ? compile() : RunAsync(compile);

    /// <summary>
    /// True if the compiler (the ILGPUC assembly) is built with assertions: the
    /// <see cref="Debug.Assert(bool)"/> calls of a Release build are compiled out, so
    /// that the recorder sees none of their failures.
    /// </summary>
    public static bool CompilerAssertionsEnabled { get; } =
        typeof(ILGPUC.Backends.Backend).Assembly
            .GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled
            ?? false;

    /// <summary>
    /// Skips the current test if the compiler is built without assertions, so that
    /// a test that checks that compiling trips none cannot pass without having
    /// checked anything. The test must be a <see cref="SkippableFactAttribute"/>.
    /// </summary>
    public static void SkipWithoutCompilerAssertions() =>
        Skip.IfNot(
            CompilerAssertionsEnabled,
            "The ILGPUC assembly is built without assertions (a Release build), " +
            "so the recorder cannot see its assertion failures; run the tests " +
            "with -c Debug.");

    /// <summary>
    /// The messages of the recorded assertion failures.
    /// </summary>
    public IReadOnlyList<string> Failures => _failures;

    /// <summary>
    /// Runs <paramref name="compile"/> and fails the current test if it tripped a
    /// compiler assertion, also when the compiler recovered from it or threw
    /// afterwards. Without assertions, an exception of the compilation propagates.
    /// </summary>
    public static T Run<T>(Func<T> compile)
    {
        using var recorder = Start();
        T result;
        try
        {
            result = compile();
        }
        catch (Exception exception)
        {
            recorder.AssertNoFailures(exception);
            throw;
        }
        recorder.AssertNoFailures();
        return result;
    }

    /// <summary>
    /// Runs <paramref name="compile"/> and fails the current test if it tripped a
    /// compiler assertion, also when the compiler recovered from it or threw
    /// afterwards. Without assertions, an exception of the compilation propagates.
    /// </summary>
    public static async Task<T> RunAsync<T>(Func<Task<T>> compile)
    {
        using var recorder = Start();
        T result;
        try
        {
            result = await compile().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            recorder.AssertNoFailures(exception);
            throw;
        }
        recorder.AssertNoFailures();
        return result;
    }

    /// <summary>
    /// Stops recording and fails the current test if an assertion failed.
    /// </summary>
    /// <param name="exception">
    /// The exception that the recorded code threw, if any, which the failure then
    /// includes, so that a test expecting it fails on the assertions.
    /// </param>
    public void AssertNoFailures(Exception? exception = null)
    {
        Dispose();
        if (_failures.Count > 0)
        {
            var thrown = exception is null
                ? string.Empty
                : Environment.NewLine +
                    $"The compilation then threw {exception.GetType()}: {exception}";
            Assert.Fail(
                "Compiler assertions failed:" + Environment.NewLine +
                string.Join(Environment.NewLine, _failures) + thrown);
        }
    }

    /// <summary>
    /// Stops recording.
    /// </summary>
    public void Dispose() => s_current.Value = _previous;
}

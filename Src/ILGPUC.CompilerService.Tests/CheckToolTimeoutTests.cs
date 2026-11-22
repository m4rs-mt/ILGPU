// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CheckToolTimeoutTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.Compilers;
using System.Diagnostics;

namespace ILGPUC.CompilerService.Tests;

/// <summary>
/// Pins that the check of a toolchain component gives up on a tool that does not
/// exit, instead of waiting for its output.
/// </summary>
public sealed class CheckToolTimeoutTests
{
    [UnixFact]
    public void ToolThatDoesNotExit_IsUnavailableAfterTheTimeout()
    {
        var directory = Directory.CreateTempSubdirectory("ilgpuc-check-tool").FullName;
        try
        {
            // The script prints a line and then keeps running without output
            var path = Path.Combine(directory, "tool");
            var temporary = path + ".tmp";
            File.WriteAllText(
                temporary,
                "#!/bin/sh\necho started\nexec sleep 60\n");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    temporary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite |
                    UnixFileMode.UserExecute);
            }
            File.Move(temporary, path);

            var stopwatch = Stopwatch.StartNew();
            var component = CompilerBase.CheckTool("tool", path, timeoutSeconds: 1);
            stopwatch.Stop();

            Assert.False(component.Available);
            Assert.Contains("Timed out", component.Error, StringComparison.Ordinal);
            Assert.True(
                stopwatch.Elapsed < TimeSpan.FromSeconds(20),
                $"The check took {stopwatch.Elapsed}");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

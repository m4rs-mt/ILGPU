// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: InvalidFlagsEndpointTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ILGPUC.Compilers;
using ILGPUC.CompilerService.Tests.Fixtures;

namespace ILGPUC.CompilerService.Tests;

/// <summary>
/// Pins that the compile endpoint rejects extra flags the native compiler may not get
/// with 400 <c>INVALID_FLAGS</c> before compiling or queueing anything, and that
/// <see cref="RemoteCompilerManager"/> reports the reason.
/// </summary>
public sealed class InvalidFlagsEndpointTests : IClassFixture<MockServiceFixture>
{
    private readonly MockServiceFixture _fixture;
    private readonly HttpClient _client;

    public InvalidFlagsEndpointTests(MockServiceFixture fixture)
    {
        _fixture = fixture;
        _client = fixture.CreateClient();
    }

    /// <summary>
    /// Requests whose flags write a file, read one, load a plugin or break the
    /// argument boundaries.
    /// </summary>
    public static TheoryData<CompilationTarget, string, bool> InvalidRequests
    {
        get
        {
            var data = new TheoryData<CompilationTarget, string, bool>();
            foreach (bool asyncMode in new[] { false, true })
            {
                data.Add(
                    CompilationTarget.Cuda,
                    "-gencode=arch=compute_80,code=compute_80 -o /tmp/x",
                    asyncMode);
                data.Add(
                    CompilationTarget.Hip,
                    "--offload-arch=gfx1100 -include /etc/hosts",
                    asyncMode);
                data.Add(CompilationTarget.Metal, "-fplugin=/tmp/x.so", asyncMode);
                data.Add(
                    CompilationTarget.OpenCLIntel,
                    "-cl-fast-relaxed-math\" -file \"/etc/hosts",
                    asyncMode);
                data.Add(CompilationTarget.OpenCLAmd, "@/etc/hosts", asyncMode);
            }
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Compile_WithInvalidFlags_Returns400(
        CompilationTarget target,
        string flags,
        bool asyncMode)
    {
        int compileCalls = _fixture.MockManager.CompileCallCount;
        var request = new CompileRequest
        {
            SourceCode = $"// invalid flags {Guid.NewGuid()}",
            Target = target,
            ExtraFlags = flags,
            AsyncMode = asyncMode,
        };

        var response = await _client.PostAsJsonAsync("/api/v1/compile", request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(json.GetProperty("success").GetBoolean());
        var error = json.GetProperty("error");
        Assert.Equal("INVALID_FLAGS", error.GetProperty("code").GetString());
        Assert.Matches(
            $"^(Compiler flag '[^ ]+' is not allowed for target {target}\\. " +
            "Allowed flags: .+|Compiler flags contain disallowed characters: U\\+0022)$",
            error.GetProperty("message").GetString());
        Assert.False(json.TryGetProperty("jobId", out _));

        // Neither compiled nor queued
        await Task.Delay(100);
        Assert.Equal(compileCalls, _fixture.MockManager.CompileCallCount);
    }

    /// <summary>
    /// The flags ILGPU's backends send are compiled as before.
    /// </summary>
    [Theory]
    [InlineData(CompilationTarget.Cuda, "-gencode=arch=compute_80,code=compute_80")]
    [InlineData(CompilationTarget.Hip, "--offload-arch=gfx1100 -ffp-contract=off")]
    [InlineData(CompilationTarget.Metal, "-fno-fast-math")]
    [InlineData(CompilationTarget.OpenCLIntel, "-cl-fast-relaxed-math")]
    [InlineData(CompilationTarget.OpenCLAmd, "-cl-denorms-are-zero")]
    public async Task Compile_WithAllowedFlags_Succeeds(
        CompilationTarget target,
        string flags)
    {
        var request = new CompileRequest
        {
            SourceCode = $"// allowed flags {Guid.NewGuid()}",
            Target = target,
            ExtraFlags = flags,
        };

        var response = await _client.PostAsJsonAsync("/api/v1/compile", request);

        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<CompilationResult>();
        Assert.True(result!.Success);
    }

    /// <summary>
    /// The remote compiler manager fails a rejected request with the reason of the
    /// service, not with a transport error.
    /// </summary>
    [Fact]
    public async Task RemoteManager_ReportsRejectedFlags()
    {
        var manager = new RemoteCompilerManager(_client.BaseAddress!, _client);
        var request = new CompileRequest
        {
            SourceCode = $"// remote invalid flags {Guid.NewGuid()}",
            Target = CompilationTarget.Hip,
            ExtraFlags = "--offload-arch=gfx1100 -o /tmp/x",
        };

        var result = await manager.CompileAsync(request, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(-1, result.ExitCode);
        Assert.Equal(
            "Remote compiler service rejected the request: INVALID_FLAGS: " +
            "Compiler flag '-o' is not allowed for target Hip. Allowed flags: " +
            "--offload-arch=gfx<ID>[:<feature>+|-]...; -ffast-math, -fno-fast-math; " +
            "-fgpu-flush-denormals-to-zero, -fno-gpu-flush-denormals-to-zero; " +
            "-ffp-contract=on|off|fast; -fwrapv, -fno-wrapv; -O0 to -O3; -S.",
            result.StdErr);
    }
}

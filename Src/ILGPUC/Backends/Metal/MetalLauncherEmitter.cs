// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalLauncherEmitter.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

namespace ILGPUC.Backends.Metal;

/// <summary>
/// Metal-specific launcher emitter using compute command encoder per-argument API.
/// </summary>
sealed class MetalLauncherEmitter : PerArgumentLauncherEmitter
{
    public override string[] RequiredUsings => ["using ILGPU.Runtime.Metal;"];

    protected override void EmitPreamble(LauncherEmissionContext ctx)
    {
        EmitGetCompiledKernel(ctx, "MetalKernel", "metalKernel");
        ctx.WriteLine("var metalStream = (MetalStream)stream;");
        EmitPrepareKernelLaunch(ctx, "metalKernel");
        ctx.WriteLine(
            "launchConfig = metalKernel" +
            ".GetCombinedSharedMemoryConfig(launchConfig);");
        if (UsesLinearGrid(ctx))
        {
            // thread_position_in_grid is a uint. Checked before any command
            // is encoded.
            EmitImplicitThreadCount(ctx, "uint.MaxValue");
        }
        // The command buffer, the encoder and the objects Metal creates while
        // encoding and committing are autoreleased: drain them at the end of the
        // launch instead of when the thread exits. The stream retains the
        // command buffer until it completes.
        ctx.WriteLine(
            "using var _autoreleasePool = MetalAutoreleasePool.Push();");
        ctx.WriteLine("var commandBuffer = metalStream.CreateCommandBuffer();");
        ctx.WriteLine(
            "var encoder = MetalAPI.NewComputeCommandEncoder(commandBuffer);");
        ctx.WriteLine("");
        ctx.WriteLine("");
        // Metal aborts the process when an encoder is released without being
        // ended, which the pool does at the end of a launch that throws while
        // encoding (for example for a view of another accelerator): end the
        // encoder before the exception leaves the launcher.
        ctx.WriteLine("try");
        ctx.OpenScope();
        ctx.WriteLine(
            "MetalAPI.SetComputePipelineState(encoder, metalKernel.PipelineState);");
        ctx.WriteLine("");
    }

    /// <summary>
    /// Returns true for implicitly grouped 2D and 3D launches, which dispatch
    /// a 1D grid over all threads of the extent.
    /// </summary>
    private static bool UsesLinearGrid(LauncherEmissionContext ctx) =>
        ctx.Launch.IsImplicit && ctx.Launch.IndexDimensions >= 2;

    protected override void EmitPrimitiveArg(
        LauncherEmissionContext ctx,
        string expression,
        string marshaledTypeName,
        int argIndex)
    {
        ctx.WriteLine(
            $"MetalAPI.SetBytes(encoder, {expression}, " +
            $"sizeof({marshaledTypeName}), {argIndex});");
    }

    protected override int EmitViewArg(
        LauncherEmissionContext ctx,
        string viewImplVar,
        string viewSourceExpr,
        int argIndex)
    {
        // Resolve the ArrayView's underlying MetalMemoryBuffer and byte offset
        // via IArrayView.Buffer, avoiding any global registry.
        ctx.WriteLine(
            $"MetalMemoryBuffer.ResolveView(" +
            $"(IArrayView){viewSourceExpr}, (IntPtr){viewImplVar}.Ptr, " +
            $"out var _mtlBuf_{argIndex}, out var _mtlOff_{argIndex});");
        ctx.WriteLine(
            $"MetalAPI.SetBuffer(encoder, " +
            $"_mtlBuf_{argIndex}, _mtlOff_{argIndex}, {argIndex});");
        argIndex++;
        ctx.WriteLine(
            $"MetalAPI.SetBytes(encoder, " +
            $"{viewImplVar}.Length, sizeof(long), {argIndex});");
        argIndex++;
        return argIndex;
    }

    protected override int EmitPointerArg(
        LauncherEmissionContext ctx,
        string expression,
        int argIndex)
    {
        // Raw pointer kernel arguments are not supported on Metal.
        // Metal requires MTLBuffer handles via [encoder setBuffer:offset:atIndex:],
        // which can only be obtained from an ArrayView's underlying buffer.
        ctx.WriteLine(
            "throw new System.NotSupportedException(" +
            "\"Raw pointer kernel arguments are not supported on Metal. " +
            "Use ArrayView<T> instead.\");");
        return argIndex + 1;
    }

    protected override void EmitPostamble(
        LauncherEmissionContext ctx,
        int nextArgIndex)
    {
        ctx.WriteLine("");
        ctx.WriteLine("if (launchConfig.UsesSharedMemory)");
        ctx.OpenScope();
        ctx.WriteLine(
            "MetalAPI.SetThreadgroupMemoryLength(encoder, " +
            $"(ulong)launchConfig.SharedMemoryBytes, {nextArgIndex});");
        ctx.CloseScope();
        ctx.WriteLine("");

        // Implicitly grouped 2D/3D launches run as a 1D grid over all threads
        // of the extent; the kernel turns its linear position back into the
        // index with the extent it receives as hidden trailing arguments.
        // Buffer indices and threadgroup memory indices are separate.
        var extents = UsesLinearGrid(ctx) ? GetLaunchExtentExpressions(ctx) : [];
        for (int i = 0; i < extents.Length; ++i)
        {
            ctx.WriteLine(
                $"MetalAPI.SetBytes(encoder, {extents[i]}, sizeof(long), " +
                $"{nextArgIndex + i});");
        }
        if (extents.Length > 0)
            ctx.WriteLine("");

        // Use DispatchThreads to dispatch exactly the user's extent,
        // avoiding extra threads that would cause incorrect results
        // (e.g., atomics adding too many times). Grouped launches dispatch
        // all groups of the launch configuration, whose group size
        // PrepareKernelLaunch resolves when the accelerator chooses it.
        ctx.WriteLine("MetalAPI.DispatchThreads(encoder,");
        ctx.IncrementIndent();
        if (ctx.Launch.IsGrouped)
        {
            ctx.WriteLine(
                "new Index3D(" +
                "(int)(launchConfig.GridSize * launchConfig.GroupSize), 1, 1), " +
                "new Index3D(launchConfig.GroupSize, 1, 1));");
        }
        else
        {
            ctx.WriteLine(
                extents.Length > 0
                    ? "_ilgpuc_extent, launchConfig.GroupSize);"
                    : "new Index3D((int)userExtent, 1, 1), " +
                        "new Index3D(launchConfig.GroupSize, 1, 1));");
        }
        ctx.DecrementIndent();
        ctx.CloseScope();
        ctx.WriteLine("catch");
        ctx.OpenScope();
        ctx.WriteLine("MetalAPI.EndEncoding(encoder);");
        ctx.WriteLine("throw;");
        ctx.CloseScope();
        ctx.WriteLine("");
        ctx.WriteLine("MetalAPI.EndEncoding(encoder);");
        ctx.WriteLine("metalStream.CommitCommandBuffer(commandBuffer);");
    }
}

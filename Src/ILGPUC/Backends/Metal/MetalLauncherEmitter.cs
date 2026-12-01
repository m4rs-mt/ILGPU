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
    /// <inheritdoc/>
    public override bool PassesLaunchExtents => true;

    /// <inheritdoc/>
    public override bool GuardsUnchunkedLaunches => false;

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
        if (ctx.Launch.Uses32BitIndices &&
            (ctx.Launch.IsLinear || ctx.Launch.IsGrouped))
        {
            // Launches beyond the threads of one launch are rejected before the
            // encoder exists: the exception of the check that BeginLaunches emits
            // after it would leave the encoder without EndEncoding, which aborts
            // the process
            const string threadsOfConfig =
                "(long)launchConfig.GridSize * " +
                "(launchConfig.GroupSize > 0 ? launchConfig.GroupSize : 1)";
            ctx.WriteLine(
                "stream.VerifyThreadsPerLaunch(" +
                (ctx.Launch.IsGrouped
                    ? threadsOfConfig
                    : $"userExtent > 0 ? userExtent : {threadsOfConfig}") +
                $", {ctx.KernelNameLiteral});");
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
    /// Returns true for implicitly grouped int 2D and 3D launches, which
    /// dispatch a single 1D grid over all threads of the extent. Long 2D and
    /// 3D launches are linear launches.
    /// </summary>
    private static bool UsesLinearGrid(LauncherEmissionContext ctx) =>
        ctx.Launch.IsImplicit
        && ctx.Launch.IndexDimensions >= 2
        && !ctx.Launch.IsLinear;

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

        // Hidden launch arguments, packed into one buffer: the extents of
        // implicitly grouped launches, which 2D and 3D launches run as a 1D
        // grid over all their threads and whose kernel turns its linear
        // position back into the index with the extents and their division
        // magics, and the offsets and grid dimension of chunked launches.
        // Buffer indices and threadgroup memory indices are separate.
        var hidden = GetHiddenArgumentExpressions(ctx);
        if (hidden.Length > 0)
            ctx.WriteLine($"long* _ilgpuc_launch = stackalloc long[{hidden.Length}];");
        // Group.Dimension reads the dispatched group size on Metal, which is the
        // automatic group size also for launches that fit in one group
        BeginLaunches(ctx, "metalKernel", singleBlockWhenFits: false);
        for (int i = 0; i < hidden.Length; ++i)
            ctx.WriteLine($"_ilgpuc_launch[{i}] = {hidden[i]};");
        if (hidden.Length > 0)
        {
            ctx.WriteLine(
                $"MetalAPI.SetBytes(encoder, _ilgpuc_launch, " +
                $"{hidden.Length * sizeof(long)}, {nextArgIndex});");
        }

        if (ctx.Launch.IsChunked && !ctx.Launch.IsGrouped)
        {
            // Exactly the threads of the chunk in groups of the same size in all
            // chunks, which are multiples of that size, so that the group
            // dimension, the grid index and the group offset do not change at
            // the end of a chunk and the last group is a partial group, as in
            // launches that are not chunked. Whole groups would run threads
            // beyond the extent, which leave at the guard of the kernel before
            // its group functions and make the kernel see a larger last group.
            // The grid is one-dimensional: the Y and Z extents are 1.
            EmitLaunchDimensions(ctx, "metalKernel");
            ctx.WriteLine(
                "MetalAPI.DispatchThreads(encoder, " +
                "new Index3D((int)_ilgpuc_count, _ilgpuc_gY, _ilgpuc_gZ), " +
                "new Index3D(_ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ));");
        }
        else if (ctx.Launch.IsChunked)
        {
            // Whole groups of the same size in all chunks, so that the group
            // dimension and the grid index do not change at the end of a
            // chunk; all threads are real threads of the groups of the launch
            EmitLaunchDimensions(ctx, "metalKernel");
            ctx.WriteLine(
                "MetalAPI.DispatchThreadgroups(encoder, " +
                "new Index3D(_ilgpuc_gX, _ilgpuc_gY, _ilgpuc_gZ), " +
                "new Index3D(_ilgpuc_bX, _ilgpuc_bY, _ilgpuc_bZ));");
        }
        else
        {
            // Use DispatchThreads to dispatch exactly the user's extent,
            // avoiding extra threads that would cause incorrect results
            // (e.g., atomics adding too many times). Grouped launches dispatch
            // all groups of the launch configuration, whose group size
            // PrepareKernelLaunch resolves when the accelerator chooses it.
            var threads = ctx.Launch switch
            {
                { IsLinear: true } => "(int)_ilgpuc_count, 1, 1",
                { IsGrouped: true } =>
                    "(int)(_ilgpuc_count * _ilgpuc_blockSize), 1, 1",
                _ => "(int)userExtent, 1, 1",
            };
            ctx.WriteLine("MetalAPI.DispatchThreads(encoder,");
            ctx.IncrementIndent();
            ctx.WriteLine(
                UsesLinearGrid(ctx)
                    ? "_ilgpuc_extent, launchConfig.GroupSize);"
                    : $"new Index3D({threads}), " +
                        "new Index3D(launchConfig.GroupSize, 1, 1));");
            ctx.DecrementIndent();
        }
        EndLaunches(ctx);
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

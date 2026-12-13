// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: MetalAPI.Logging.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.Runtime.InteropServices;

#pragma warning disable CA1031 // Do not catch general exception types

namespace ILGPU.Runtime.Metal;

unsafe partial class MetalAPI
{
    #region Nested Types

    /// <summary>
    /// The descriptor of an Objective-C block without copy and dispose helpers.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BlockDescriptor
    {
        public nuint Reserved;
        public nuint Size;
    }

    /// <summary>
    /// The layout of an Objective-C block literal without captured variables.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BlockLiteral
    {
        public IntPtr Isa;
        public int Flags;
        public int Reserved;
        public IntPtr Invoke;
        public BlockDescriptor* Descriptor;
    }

    #endregion

    #region Constants

    /// <summary>
    /// Marks a block that lives as long as the process (BLOCK_IS_GLOBAL).
    /// </summary>
    private const int BlockIsGlobal = 1 << 28;

    /// <summary>
    /// The <c>MTLLogLevelDebug</c> level, which receives the messages of all
    /// levels.
    /// </summary>
    private const nint LogLevelDebug = 1;

    /// <summary>
    /// The size of the buffer that collects the device output of the command
    /// buffers of a queue.
    /// </summary>
    private const nint LogBufferSize = 1 << 20;

    #endregion

    #region Selectors

    private static readonly IntPtr SelNewLogStateWithDescriptor =
        SelRegisterName("newLogStateWithDescriptor:error:");
    private static readonly IntPtr SelSetLevel = SelRegisterName("setLevel:");
    private static readonly IntPtr SelSetBufferSize =
        SelRegisterName("setBufferSize:");
    private static readonly IntPtr SelAddLogHandler =
        SelRegisterName("addLogHandler:");
    private static readonly IntPtr SelSetLogState = SelRegisterName("setLogState:");
    private static readonly IntPtr SelNewCommandQueueWithDescriptor =
        SelRegisterName("newCommandQueueWithDescriptor:");
    private static readonly IntPtr SelSetEnableLogging =
        SelRegisterName("setEnableLogging:");

    #endregion

    #region Methods

    // bool return, IntPtr arg (respondsToSelector:)
    [LibraryImport(ObjCLib, EntryPoint = "objc_msgSend")]
    internal static partial byte ObjcMsgSendBool(
        IntPtr receiver, IntPtr selector, IntPtr arg1);

    /// <summary>
    /// The block that writes the device output of kernels to the console.
    /// </summary>
    private static readonly Lazy<IntPtr> LogHandler = new(CreateLogHandler);

    /// <summary>
    /// Returns true if the given object responds to the given selector.
    /// </summary>
    private static bool RespondsToSelector(IntPtr obj, IntPtr selector) =>
        ObjcMsgSendBool(obj, SelRespondsToSelector, selector) != 0;

    /// <summary>
    /// Creates the global block that writes device output to the console.
    /// </summary>
    private static IntPtr CreateLogHandler()
    {
        var libSystem = NativeLibrary.Load(LibSystem);
        var descriptor = (BlockDescriptor*)NativeMemory.Alloc(
            (nuint)sizeof(BlockDescriptor));
        descriptor->Reserved = 0;
        descriptor->Size = (nuint)sizeof(BlockLiteral);

        var block = (BlockLiteral*)NativeMemory.Alloc((nuint)sizeof(BlockLiteral));
        block->Isa = NativeLibrary.GetExport(libSystem, "_NSConcreteGlobalBlock");
        block->Flags = BlockIsGlobal;
        block->Reserved = 0;
        block->Invoke = (IntPtr)(delegate* unmanaged<
            IntPtr, IntPtr, IntPtr, nint, IntPtr, void>)&OnLogMessage;
        block->Descriptor = descriptor;
        return (IntPtr)block;
    }

    /// <summary>
    /// Writes a log message of a kernel to the console.
    /// </summary>
    [UnmanagedCallersOnly]
    private static void OnLogMessage(
        IntPtr block,
        IntPtr subSystem,
        IntPtr category,
        nint level,
        IntPtr message)
    {
        try
        {
            Console.Out.Write(GetNSString(message));
            Console.Out.Flush();
        }
        catch (Exception)
        {
            // Exceptions must not leave the Metal runtime callback
        }
    }

    /// <summary>
    /// Creates a log state that writes the device output of kernels, which use
    /// <c>os_log</c>, to the console. Requires macOS 15 or later.
    /// </summary>
    /// <param name="device">The Metal device handle.</param>
    /// <returns>
    /// Handle to the log state, or <see cref="IntPtr.Zero"/> if the device does
    /// not support log states.
    /// </returns>
    public static IntPtr NewLogState(IntPtr device)
    {
        var descriptorClass = ObjcGetClass("MTLLogStateDescriptor");
        if (descriptorClass == IntPtr.Zero ||
            !RespondsToSelector(device, SelNewLogStateWithDescriptor))
        {
            return IntPtr.Zero;
        }

        var descriptor = ObjcMsgSend(ObjcMsgSend(descriptorClass, SelAlloc), SelInit);
        IntPtr logState;
        IntPtr error = IntPtr.Zero;
        try
        {
            ObjcMsgSendVoid(descriptor, SelSetLevel, LogLevelDebug);
            ObjcMsgSendVoid(descriptor, SelSetBufferSize, LogBufferSize);
            logState = ObjcMsgSend(
                device,
                SelNewLogStateWithDescriptor,
                descriptor,
                &error);
        }
        finally
        {
            Release(descriptor);
        }

        // As every NSError out parameter of Cocoa, the error is autoreleased
        // and must not be released here
        if (logState == IntPtr.Zero)
            return IntPtr.Zero;
        ObjcMsgSendVoid(logState, SelAddLogHandler, LogHandler.Value);
        return logState;
    }

    /// <summary>
    /// Creates a new command queue whose command buffers write their device
    /// output to the given log state.
    /// </summary>
    /// <param name="device">The Metal device handle.</param>
    /// <param name="logState">
    /// The log state (see <see cref="NewLogState(IntPtr)"/>), or
    /// <see cref="IntPtr.Zero"/> to create a command queue without one.
    /// </param>
    /// <returns>Handle to the new command queue.</returns>
    public static IntPtr NewCommandQueue(IntPtr device, IntPtr logState)
    {
        if (logState == IntPtr.Zero)
            return NewCommandQueue(device);

        var descriptor = ObjcMsgSend(
            ObjcMsgSend(ObjcGetClass("MTLCommandQueueDescriptor"), SelAlloc),
            SelInit);
        try
        {
            ObjcMsgSendVoid(descriptor, SelSetLogState, logState);
            return ObjcMsgSend(device, SelNewCommandQueueWithDescriptor, descriptor);
        }
        finally
        {
            Release(descriptor);
        }
    }

    /// <summary>
    /// Enables the device output of source compiled with the given compile
    /// options, if the Metal version supports it.
    /// </summary>
    /// <param name="options">The compile options.</param>
    private static void EnableLogging(IntPtr options)
    {
        if (RespondsToSelector(options, SelSetEnableLogging))
            ObjcMsgSendVoid(options, SelSetEnableLogging, 1);
    }

    #endregion
}

#pragma warning restore CA1031 // Do not catch general exception types

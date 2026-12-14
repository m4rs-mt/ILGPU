// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CompiledAtCallSiteAttribute.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using System;
using System.ComponentModel;

namespace ILGPU.CodeGeneration;

/// <summary>
/// Marks a public ILGPU algorithm method. ILGPUC compiles each direct call of it in
/// the project that makes the call: the call is the call site of the algorithm's
/// kernels, completed with the code the call supplies (its delegate and type
/// arguments). Calls that ILGPUC did not compile throw a
/// <see cref="Runtime.KernelNotCompiledException"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class CompiledAtCallSiteAttribute : Attribute;

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CUDALanguageConfiguration.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPUC.IR;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.ModuleValues;
using System.Collections.Generic;
using System.Text;

namespace ILGPUC.Backends.Cuda;

/// <summary>
/// CUDA-specific language configuration.
/// </summary>
class CudaLanguageConfiguration : LanguageConfiguration
{
    /// <inheritdoc/>
    /// <remarks>
    /// CUDA pointer types do NOT carry an address-space qualifier — only
    /// variable declarations do, and even then only for shared/constant
    /// (global memory uses <c>__device__</c> at file scope but plain
    /// pointers in kernel arguments and struct fields are unqualified).
    /// Returning <c>__global__</c> for <see cref="MemoryAddressSpace.Global"/>
    /// here is wrong: <c>__global__</c> in CUDA is the kernel-function
    /// attribute, not a storage class. nvcc translates it to
    /// <c>__attribute__((global))</c> and warns when it appears on a
    /// type/field. Local has no qualifier — it lowers to per-thread
    /// stack memory inside the kernel via
    /// <see cref="IsFileScopeAddressSpace"/>.
    /// </remarks>
    public override string GetAddressSpaceKeyword(MemoryAddressSpace addressSpace) =>
        addressSpace switch
        {
            MemoryAddressSpace.Shared => "__shared__",
            MemoryAddressSpace.Constant => "__constant__",
            _ => ""
        };

    /// <inheritdoc/>
    /// <remarks>
    /// Read-only tables that do not fit into constant memory are file-scope
    /// <c>__device__</c> variables in global memory.
    /// </remarks>
    public override string GetGlobalStorageKeyword(Global global) =>
        global.AddressSpace == MemoryAddressSpace.Global
            ? "__device__"
            : base.GetGlobalStorageKeyword(global);

    /// <inheritdoc/>
    public override bool StoresHalfTablesAsBits => true;

    /// <inheritdoc/>
    public override string? FormatGlobalAddress(Global global, string name) =>
        HoldsHalfTableAsBits(global)
            ? $"(__half*){name}"
            : null;

    /// <inheritdoc/>
    /// <remarks>
    /// Per-thread <see cref="MemoryAddressSpace.Local"/> globals (used by
    /// <c>LowerArrays</c> for stack-allocated <c>new T[N]</c>) must be
    /// emitted inside the kernel function body, not at file scope. nvcc
    /// treats unqualified file-scope variables as host variables and
    /// rejects any device-side reference to them with
    /// "identifier ... is undefined in device code". Constant and shared
    /// remain file-scope (file-scope <c>__shared__</c> is accepted by
    /// nvcc and shared by all blocks).
    /// </remarks>
    public override bool IsFileScopeAddressSpace(MemoryAddressSpace addressSpace) =>
        addressSpace != MemoryAddressSpace.Local;

    /// <inheritdoc/>
    public override string GetPrimitiveTypeName(BasicValueType basicType) =>
        basicType switch
        {
            BasicValueType.Int1 => "bool",
            BasicValueType.Int8 => "signed char",
            BasicValueType.Int16 => "short",
            BasicValueType.Int32 => "int",
            BasicValueType.Int64 => "long long",
            BasicValueType.Float16 => "__half",
            BasicValueType.Float32 => "float",
            BasicValueType.Float64 => "double",
            _ => "void"
        };

    /// <inheritdoc/>
    public override string GetPrimitiveTypeName(ArithmeticBasicValueType basicType) =>
        basicType switch
        {
            ArithmeticBasicValueType.UInt1 => "bool",
            ArithmeticBasicValueType.Int8 => "signed char",
            ArithmeticBasicValueType.Int16 => "short",
            ArithmeticBasicValueType.Int32 => "int",
            ArithmeticBasicValueType.Int64 => "long long",
            ArithmeticBasicValueType.Float16 => "__half",
            ArithmeticBasicValueType.Float32 => "float",
            ArithmeticBasicValueType.Float64 => "double",
            ArithmeticBasicValueType.UInt8 => "unsigned char",
            ArithmeticBasicValueType.UInt16 => "unsigned short",
            ArithmeticBasicValueType.UInt32 => "unsigned int",
            ArithmeticBasicValueType.UInt64 => "unsigned long long",
            _ => "void"
        };

    /// <inheritdoc/>
    /// <remarks>
    /// CUDA / HIP keywords such as <c>__shared__</c> specify the storage of
    /// the declared variable, and always precede its type, including
    /// pointer types.
    /// </remarks>
    public override string GetQualifiedTypeName(
        string typeName,
        string addressSpaceKeyword) =>
        string.IsNullOrEmpty(addressSpaceKeyword)
            ? typeName
            : $"{addressSpaceKeyword} {typeName}";

    /// <inheritdoc/>
    /// <remarks>
    /// CUDA / HIP pointer types do not take a pointee address-space
    /// qualifier (unlike Metal's <c>threadgroup T*</c> or OpenCL's
    /// <c>__local T*</c>). Prepending <c>__shared__</c> to a pointer
    /// variable declaration places the variable itself in shared memory,
    /// turning a per-thread pointer into a single shared cell that races
    /// on assignment from every thread. Always emit pointer types as the
    /// bare element-type + <c>*</c>; the address space is carried by
    /// the storage of the pointee (file-scope <c>__shared__</c> globals,
    /// kernel arguments, etc.) and tracked by nvcc automatically.
    /// </remarks>
    public override string GetPointerTypeName(
        string elementTypeName,
        string addressSpaceKeyword) =>
        elementTypeName + "*";

    /// <inheritdoc/>
    /// <remarks>
    /// Same rationale as <see cref="GetPointerTypeName"/>: view types are
    /// lowered to plain pointers on CUDA / HIP, so the local view variable
    /// must NOT inherit the pointee's address-space qualifier — that
    /// keyword would attach to the variable itself and turn the local
    /// pointer into a single shared cell. The pointee's storage already
    /// carries the address space; the local just holds an address.
    /// </remarks>
    public override string GetViewTypeName(
        string elementTypeName,
        string addressSpaceKeyword) =>
        elementTypeName + "*";

    /// <inheritdoc/>
    public override bool UsesCStyleStructLiterals => true;

    /// <inheritdoc/>
    /// <remarks>
    /// nvcc infers the local address space of a pointer to a thread-local
    /// array, whose first object is then at local address 0, the null pointer.
    /// </remarks>
    public override bool OffsetsLocalArrays => true;

    /// <inheritdoc/>
    /// <remarks>threadIdx, blockIdx and blockDim are unsigned int.</remarks>
    public override bool HasUnsignedThreadBuiltIns => true;

    /// <inheritdoc/>
    public override string? FormatFieldAlignment(int alignment) =>
        $" __attribute__((aligned({alignment})))";

    /// <inheritdoc/>
    public override bool SupportsFeature(LanguageFeature feature) =>
        feature switch
        {
            LanguageFeature.GenericAddressSpace => true,
            LanguageFeature.ConstantAddressSpace => true,
            LanguageFeature.LocalAddressSpace => true,
            LanguageFeature.Atomics => true,
            LanguageFeature.Barriers => true,
            LanguageFeature.InlineFunctions => true,
            LanguageFeature.Recursion => true,
            LanguageFeature.ExternalFunctions => true,
            _ => false
        };

    /// <inheritdoc/>
    public override IEnumerable<string> GetHeaderIncludes()
    {
        // nvcc includes the CUDA runtime implicitly, but not __half and its
        // conversions and intrinsics
        yield return "#include <cuda_fp16.h>";

        // The participation mask of the warp-level intrinsics (see
        // CudaIntrinsicEmitter.WarpMask)
        yield return "static __device__ __forceinline__ unsigned int "
            + CudaIntrinsicEmitter.WarpMaskFunction + "()";
        yield return "{";
        yield return "    unsigned int linear = (threadIdx.z * blockDim.y + threadIdx.y)"
            + " * blockDim.x + threadIdx.x;";
        yield return "    unsigned int count = blockDim.x * blockDim.y * blockDim.z;";
        yield return "    unsigned int lanes = count - (linear & 0xffffffe0u);";
        yield return
            "    return lanes >= 32u ? 0xffffffffu : 0xffffffffu >> (32u - lanes);";
        yield return "}";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Defines <see cref="LaneMaskLt"/> for the modules that count the lanes of
    /// warp ballots below the current lane.
    /// </remarks>
    public override IEnumerable<string> GetPragmas(Module module) =>
        UsesLaneMaskLt(module) ? LaneMaskLtDefinition : [];

    /// <summary>
    /// The function that returns the mask of the lanes below the current lane of
    /// its warp.
    /// </summary>
    public const string LaneMaskLt = "ilgpu_lanemask_lt";

    /// <summary>
    /// The definition of <see cref="LaneMaskLt"/>, which reads the
    /// <c>%lanemask_lt</c> register.
    /// </summary>
    /// <remarks>
    /// The warps of a block consist of consecutive linear thread indices, X
    /// fastest, so a mask of the lanes below the X thread index is wrong in
    /// blocks of several rows. The mask of the register is independent of the
    /// block shape. CUDA C has no built-in for the register, which costs no more
    /// than the X thread index.
    /// </remarks>
    private static readonly string[] LaneMaskLtDefinition =
    [
        $"static __device__ __forceinline__ unsigned int {LaneMaskLt}()",
        "{",
        "    unsigned int mask;",
        "    asm(\"mov.u32 %0, %%lanemask_lt;\" : \"=r\"(mask));",
        "    return mask;",
        "}",
    ];

    /// <summary>
    /// Returns true if a method of the module counts the lanes of a warp ballot
    /// below the current lane.
    /// </summary>
    private static bool UsesLaneMaskLt(Module module)
    {
        foreach (var method in module.Methods)
        {
            foreach (var block in method.Blocks)
            {
                foreach (var value in block)
                {
                    if (value.Value is PredicateBarrier
                        {
                            Kind: PredicateBarrierKind.WarpLevel,
                            PredicateKind:
                                PredicateBarrierPredicateKind.ExclusivePopCount,
                        })
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Apply <c>extern "C"</c> so the entry point keeps its plain C
    /// identifier. Without it the C++ front-end of <c>nvcc</c> mangles the
    /// symbol (e.g. <c>_Z29method_…i</c>), and the runtime kernel loader
    /// looks up the unmangled name passed via <c>KernelName</c> and fails
    /// with <c>named symbol not found</c>.
    /// </remarks>
    public override string KernelAttribute => "extern \"C\" __global__";

    /// <inheritdoc/>
    /// <remarks>
    /// CUDA / HIP non-entry methods need <c>__device__</c> so they are
    /// callable from <c>__global__</c> kernels. Without this qualifier,
    /// nvcc treats them as host-only and rejects the call site.
    /// </remarks>
    public override string DeviceFunctionAttribute => "__device__";

    /// <summary>
    /// Returns the CUDA / HIP built-in identifier for the block index
    /// along the given dimension axis (e.g. <c>blockIdx.x</c>).
    /// </summary>
    /// <remarks>
    /// Overridden by <c>ROCmLanguageConfiguration</c> to emit
    /// <c>hipBlockIdx_x</c> / <c>hipBlockIdx_y</c> / <c>hipBlockIdx_z</c>
    /// instead, matching the per-axis form HIP exposes.
    /// </remarks>
    protected virtual string GetBlockIndexExpr(char axis) =>
        $"blockIdx.{axis}";

    /// <summary>
    /// Returns the CUDA / HIP built-in identifier for the block dimension
    /// (group size) along the given dimension axis.
    /// </summary>
    protected virtual string GetBlockDimExpr(char axis) =>
        $"blockDim.{axis}";

    /// <summary>
    /// Returns the CUDA / HIP built-in identifier for the thread index
    /// within the block along the given dimension axis.
    /// </summary>
    protected virtual string GetThreadIndexExpr(char axis) =>
        $"threadIdx.{axis}";

    /// <inheritdoc/>
    /// <remarks>
    /// The IL frontend declares an explicit thread-index parameter on every
    /// kernel entry point (e.g. <c>Index1D index</c>). CUDA / HIP kernels
    /// receive the index via the <c>blockIdx</c> / <c>blockDim</c> /
    /// <c>threadIdx</c> built-ins instead, so we strip that parameter
    /// from the emitted C++ signature and reconstruct it at the top of
    /// the kernel body via <see cref="EmitIndexComputation"/>. Without
    /// this the kernel signature has one more parameter than the
    /// launcher passes, the kernel reads the views from garbage stack
    /// space, and the first device access produces
    /// <c>an illegal memory access was encountered</c>.
    /// </remarks>
    public override bool SkipsIndexParameter => true;

    /// <inheritdoc/>
    /// <remarks>
    /// The CUDA C++ Programming Guide limits the parameters of a
    /// <c>__global__</c> function to 4 KB, except for Volta and later devices
    /// (compute capability 7.0) with a CUDA 12.1 or later driver, which accept
    /// up to 32,764 bytes. Kernels with more than 32,764 bytes are errors, and
    /// kernels between 4 KB and 32,764 bytes are warnings, because the device
    /// that loads the kernel decides (the CUDA runtime throws when it loads
    /// such a kernel on a device or driver that is too old, see
    /// <see cref="CodeGenerationResult.LargeParameterBytes"/>). The ROCm
    /// configuration overrides this limit.
    /// </remarks>
    public override KernelParameterLimit? ParameterLimit =>
        new(
            32764,
            4096,
            CountsBuffers: false,
            PortableDetail: ErrorMessages.KernelDiagnosticParameterSizeCuda);

    /// <inheritdoc/>
    /// <remarks>
    /// Implicitly grouped launches round the thread count up to whole
    /// blocks; the extra threads are skipped by the guard against the hidden
    /// extent parameters.
    /// </remarks>
    public override string? LaunchExtentTypeName => "long long";

    /// <summary>
    /// True if the 1D grid of an implicitly grouped launch may have more than
    /// <see cref="uint.MaxValue"/> threads, so that 2D and 3D indices need a
    /// 64-bit rebuild for such extents.
    /// </summary>
    protected virtual bool HasWideLinearGrid => true;

    /// <inheritdoc/>
    public override string? EmitIndexComputation(
        string typeName,
        string paramName,
        TypeValue indexType,
        EntryPointLaunch launch)
    {
        const char xAxis = 'x';

        // Grouped launch: KernelIndex {long GridIndex, int GroupIndex} is
        // the block id and the thread id within the block.
        if (launch.HasKernelIndex)
        {
            var kernelIndex = new System.Text.StringBuilder();
            kernelIndex.AppendLine($"  {typeName} {paramName};");
            kernelIndex.AppendLine(
                $"  {paramName}.Field0 = {GetGroupOffsetPrefix(launch)}" +
                $"(long long){GetBlockIndexExpr(xAxis)};");
            kernelIndex.AppendLine(
                $"  {paramName}.Field1 = (int){GetThreadIndexExpr(xAxis)};");
            return kernelIndex.ToString().TrimEnd();
        }

        // 1D and long 2D / 3D indices: a linear thread id on the x axis in
        // 64 bits, offset by the launch chunk, so long indices do not wrap.
        if (launch.IsLinear)
        {
            return EmitLinearIndexComputation(
                launch,
                typeName,
                paramName,
                indexType,
                $"(long long){GetBlockIndexExpr(xAxis)} * " +
                $"{GetBlockDimExpr(xAxis)} + {GetThreadIndexExpr(xAxis)}");
        }

        // Multi-dim index (Index2D / Index3D): the launch is a 1D grid over
        // all threads of the extent, so the index is rebuilt from the linear
        // thread id.
        if (indexType is StructureType structType)
        {
            return EmitLinearIndexRebuild(
                typeName,
                paramName,
                structType,
                $"(unsigned long long){GetBlockIndexExpr(xAxis)} * " +
                $"{GetBlockDimExpr(xAxis)} + {GetThreadIndexExpr(xAxis)}",
                guarded: true,
                wide: HasWideLinearGrid);
        }
        return null;
    }

    /// <inheritdoc/>
    protected override string EmitUnsignedMultiplyHigh(string left, string right) =>
        $"__umulhi({left}, {right})";

    /// <inheritdoc/>
    public override IntrinsicEmitter CreateIntrinsicEmitter() => new
        CudaIntrinsicEmitter();
}

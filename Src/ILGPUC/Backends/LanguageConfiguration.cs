// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LanguageConfiguration.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ILGPUC.Backends;

/// <summary>
/// The limit of the parameters of a kernel.
/// </summary>
/// <param name="HardLimit">
/// The largest number of buffers or bytes any device of the backend accepts:
/// exceeding it is an error.
/// </param>
/// <param name="PortableLimit">
/// The largest number of buffers or bytes that every device of the backend
/// accepts: exceeding it, up to the <paramref name="HardLimit"/>, is a warning
/// that names the devices that cannot launch the kernel.
/// </param>
/// <param name="CountsBuffers">
/// True if the limits count buffer arguments, false if they count the bytes of
/// the parameter buffer.
/// </param>
/// <param name="PortableDetail">
/// The text of the warning that names what a device needs to launch kernels
/// with more parameters than the <paramref name="PortableLimit"/>.
/// </param>
readonly record struct KernelParameterLimit(
    int HardLimit,
    int PortableLimit,
    bool CountsBuffers,
    string? PortableDetail = null);

/// <summary>
/// Configuration for language-specific code generation features.
/// Different C-like languages (Metal, OpenCL, CUDA, HIP) have slightly different
/// syntax and capabilities that are configured here.
/// </summary>
/// <remarks>
/// This class abstracts away language-specific differences in:
/// - Address space qualifiers (device/global/__shared__, threadgroup/local, etc.)
/// - Primitive type names (long vs long long, half vs __half)
/// - Built-in function names (threadIdx vs get_local_id)
/// - Kernel entry point attributes (__global__ vs kernel vs __kernel)
/// </remarks>
abstract class LanguageConfiguration
{
    /// <summary>
    /// Returns the keyword for the given address space.
    /// </summary>
    /// <remarks>
    /// Address space keywords are used to qualify pointer types and variable declarations
    /// to specify which memory space they reside in. Each target language has different
    /// syntax for this:
    ///
    /// Metal:
    /// - Global -> "device" (GPU global memory)
    /// - Shared -> "threadgroup" (thread group local shared memory)
    /// - Local -> "thread" (thread-private memory)
    /// - Constant -> "constant" (read-only constant memory)
    /// - Generic -> "" (empty)
    ///
    /// OpenCL:
    /// - Global -> "global" (GPU global memory)
    /// - Shared -> "local" (work group local shared memory)
    /// - Local -> "private" (work item private memory)
    /// - Constant -> "constant" (read-only constant memory)
    /// - Generic -> "" (empty)
    ///
    /// CUDA/HIP:
    /// - Global -> "__global__" (GPU global memory)
    /// - Shared -> "__shared__" (block-shared memory)
    /// - Local -> "" (no qualifier, default is per-thread)
    /// - Constant -> "__constant__" (read-only constant memory)
    /// - Generic -> "" (empty)
    /// </remarks>
    public abstract string GetAddressSpaceKeyword(MemoryAddressSpace addressSpace);

    /// <summary>
    /// Returns the type name for a primitive type.
    /// </summary>
    public abstract string GetPrimitiveTypeName(BasicValueType basicType);

    /// <summary>
    /// Returns the type name for a primitive type.
    /// </summary>
    public abstract string GetPrimitiveTypeName(ArithmeticBasicValueType basicType);

    /// <summary>
    /// Returns the given type name qualified with an address-space keyword
    /// (possibly empty). Default implementation prefixes the keyword
    /// (<c>threadgroup int</c>), but appends it to a pointer type name
    /// (<c>device int* thread</c>): a leading keyword would qualify the
    /// element type of the pointer instead of the pointer itself.
    /// </summary>
    public virtual string GetQualifiedTypeName(
        string typeName,
        string addressSpaceKeyword) =>
        string.IsNullOrEmpty(addressSpaceKeyword)
            ? typeName
            : typeName.EndsWith('*')
                ? $"{typeName} {addressSpaceKeyword}"
                : $"{addressSpaceKeyword} {typeName}";

    /// <summary>
    /// Returns the type name for a view type given its element type name
    /// and address-space keyword (possibly empty).
    /// Default implementation returns pointer syntax with an optional
    /// leading address-space qualifier (e.g., <c>threadgroup int*</c>,
    /// <c>__local float*</c>).
    /// </summary>
    public virtual string GetViewTypeName(
        string elementTypeName,
        string addressSpaceKeyword) =>
        GetQualifiedTypeName(elementTypeName, addressSpaceKeyword) + "*";

    /// <summary>
    /// Returns the type name for a pointer type given its element type name
    /// and address-space keyword (possibly empty). Default implementation
    /// prefixes the keyword as a pointee qualifier (Metal/OpenCL semantics:
    /// <c>threadgroup int*</c> is a pointer-to-threadgroup-int).
    /// </summary>
    /// <remarks>
    /// CUDA / HIP must override to drop the keyword: in CUDA C++ pointer
    /// types do not carry an address-space qualifier. Emitting
    /// <c>__shared__ int* p;</c> for a local pointer variable would place
    /// the variable <c>p</c> itself in shared memory (single shared cell,
    /// races on assignment), instead of declaring a per-thread pointer
    /// that happens to point into shared memory.
    /// </remarks>
    public virtual string GetPointerTypeName(
        string elementTypeName,
        string addressSpaceKeyword) =>
        GetQualifiedTypeName(elementTypeName, addressSpaceKeyword) + "*";

    /// <summary>
    /// Returns true if this language supports a specific feature.
    /// </summary>
    public abstract bool SupportsFeature(LanguageFeature feature);

    /// <summary>
    /// Gets all required header includes/imports.
    /// </summary>
    public abstract IEnumerable<string> GetHeaderIncludes();

    /// <summary>
    /// Gets the header includes of kernels that write device output.
    /// </summary>
    public virtual IEnumerable<string> GetDeviceOutputIncludes() => [];

    /// <summary>
    /// Gets language-specific pragmas or attributes.
    /// </summary>
    /// <param name="module">
    /// The module to generate code for, whose properties and types determine
    /// the optional language features to enable, such as multiply-add fusion.
    /// </param>
    public virtual IEnumerable<string> GetPragmas(Module module) => [];

    /// <summary>
    /// Returns the optional device features that the types of the module
    /// require, such as 64-bit floating point values.
    /// </summary>
    /// <param name="module">The module to generate code for.</param>
    public virtual KernelFeatures GetRequiredTypeFeatures(Module module) =>
        KernelFeatures.None;

    /// <summary>
    /// Formats a constant in the target language, or returns null to use the
    /// default C-style literal syntax.
    /// </summary>
    public virtual string? FormatPrimitive(in PrimitiveValueBox value) => null;

    /// <summary>
    /// Returns the storage keyword of the declaration of the given global, such as
    /// <c>__constant__</c> or <c>constant</c>. Defaults to the address space keyword.
    /// </summary>
    /// <param name="global">The global to declare.</param>
    public virtual string GetGlobalStorageKeyword(Global global) =>
        GetAddressSpaceKeyword(global.AddressSpace);

    /// <summary>
    /// Formats the address of a global in the target language, or returns null
    /// to use the name of the global.
    /// </summary>
    public virtual string? FormatGlobalAddress(Global global, string name) => null;

    /// <summary>
    /// Returns true if the read-only tables of half values in constant or global
    /// memory hold the bit patterns of the values as 16-bit integers (the half
    /// literals of the language are calls, which cannot initialize program data).
    /// The address of such a table is cast to a pointer to half values, see
    /// <see cref="FormatGlobalAddress"/>.
    /// </summary>
    public virtual bool StoresHalfTablesAsBits => false;

    /// <summary>
    /// Returns true if the given global is a read-only table of half values whose
    /// declaration holds the bit patterns of the values, see
    /// <see cref="StoresHalfTablesAsBits"/>.
    /// </summary>
    /// <param name="global">The global to test.</param>
    public bool HoldsHalfTableAsBits(Global global) =>
        StoresHalfTablesAsBits &&
        global.IsTable &&
        global.AddressSpace != MemoryAddressSpace.Local &&
        global.AllocType is PrimitiveType { BasicValueType: BasicValueType.Float16 };

    /// <summary>
    /// Returns true if thread-local arrays and allocations must not start at
    /// address 0, as on Metal devices that place the first thread-private
    /// object of a kernel at address 0, where it compares equal to the null
    /// pointer, and as in CUDA, where nvcc infers the local address space of a
    /// pointer to the first thread-local object and the address is then 0 in
    /// that space. They then start one element into a longer array, unless
    /// <see cref="CompilationProperties.EnableMetalNullSafeLocals"/> is turned
    /// off.
    /// </summary>
    public virtual bool OffsetsLocalArrays => false;

    /// <summary>
    /// Formats a null literal of the given type.
    /// Default: a zero-initialized C-style compound literal. CPU override:
    /// <c>default</c>.
    /// </summary>
    /// <param name="type">The type of the null value.</param>
    /// <param name="typeName">The name of the type in the target language.</param>
    public virtual string FormatNullLiteral(TypeValue type, string typeName) =>
        $"(({typeName}){{}})";  // Zero-initialized struct/value

    /// <summary>
    /// Formats a null pointer for a given pointer type name.
    /// Default: C-style <c>((Type)0)</c>, as OpenCL C compilers reject empty
    /// initializers of scalars. CPU override: <c>default</c>.
    /// </summary>
    public virtual string FormatNullPointer(string typeName) =>
        $"(({typeName})0)";

    /// <summary>
    /// Returns the field name used to access a view's length.
    /// Default: <c>Field1</c> (lowered struct). CPU: <c>Length</c>.
    /// </summary>
    public virtual string ViewLengthFieldName =>
        StructureType.GetFieldName(1);

    /// <summary>
    /// Returns the syntax for declaring a structure.
    /// </summary>
    public virtual string StructKeyword => "struct";

    /// <summary>
    /// Returns the access modifier prefix for struct field declarations.
    /// C# structs require <c>public</c>; C/C++/Metal structs are public by default.
    /// </summary>
    public virtual string StructFieldModifier => "";

    /// <summary>
    /// Returns the suffix that raises the alignment of a struct field to the
    /// given number of bytes, or null if the language cannot express it.
    /// Flattened nested structures use it to keep the inner alignment so that
    /// the device layout matches the host layout.
    /// </summary>
    public virtual string? FormatFieldAlignment(int alignment) => null;

    /// <summary>
    /// Returns true if the language places struct fields at explicit byte
    /// offsets, which keeps the host layout of flattened nested structures.
    /// </summary>
    public virtual bool SupportsExplicitFieldOffsets => false;

    /// <summary>
    /// Returns the type name used to store bool struct fields, or null to use
    /// the regular bool type name. Languages whose bool has no defined size
    /// (OpenCL C) store bools as one byte to match the host layout.
    /// </summary>
    public virtual string? BoolStorageTypeName => null;

    /// <summary>
    /// Returns the type name used to store pointers in views and arrays, or
    /// null to use the regular pointer type name. C# cannot use pointer types
    /// as type arguments, and the CPU backend stores pointers as addresses.
    /// </summary>
    public virtual string? PointerStorageTypeName => null;

    /// <summary>
    /// Formats a default-initialized value for the given type name.
    /// C/C++/Metal: <c>(TypeName){}</c>, C#: <c>default(TypeName)</c>.
    /// </summary>
    public virtual string FormatDefaultValue(string typeName) =>
        $"(({typeName}){{}})";

    /// <summary>
    /// Returns true if a global variable with the given address space can be
    /// declared at file/program scope. When false, the global must be emitted
    /// inside the kernel function body instead.
    /// Metal requires <c>thread</c> and <c>threadgroup</c> variables to be
    /// function-scoped; only <c>constant</c> can be at program scope.
    /// </summary>
    public virtual bool IsFileScopeAddressSpace(MemoryAddressSpace addressSpace) => true;

    /// <summary>
    /// Returns the attribute/qualifier for the entry point function.
    /// </summary>
    public abstract string KernelAttribute { get; }

    /// <summary>
    /// Returns the attribute/qualifier for non-entry-point device
    /// functions. CUDA / HIP need <c>__device__</c> so the function is
    /// callable from the kernel; without it, nvcc treats unqualified
    /// functions as host-only and rejects calls from <c>__global__</c>.
    /// Metal, OpenCL, and CPU return empty (no per-function qualifier).
    /// </summary>
    public virtual string DeviceFunctionAttribute => string.Empty;

    /// <summary>
    /// Returns true if <c>LoadFieldAddress</c> values must be looked up
    /// by their pre-declared variable name (CPU C# emits an explicit
    /// <c>nint[]</c> via <c>CPUVectorIntrinsics.OffsetPointers</c>),
    /// false to inline as a C-style pointer cast (all GPU backends).
    /// </summary>
    /// <remarks>
    /// Replaces a <c>string.IsNullOrEmpty(addressSpaceKeyword)</c>
    /// heuristic that conflated CPU with CUDA's empty-keyword address
    /// spaces (Local, Generic, and — after the recent CUDA fix — Global)
    /// and caused undeclared <c>tmp_N</c> identifiers in CUDA fixed-buffer
    /// kernels.
    /// </remarks>
    public virtual bool LoadFieldAddressUsesVariable => false;

    /// <summary>
    /// Returns true if struct declarations should be followed by a
    /// matching <c>typedef struct &lt;name&gt; &lt;name&gt;;</c> alias so
    /// the bare struct name can be used to reference the type. C99 and
    /// OpenCL C require either the <c>struct</c> tag or a typedef alias
    /// at every reference site; C++ (CUDA, HIP, Metal, CPU) and C# do
    /// not. Defaults to false; OpenCL overrides to true.
    /// </summary>
    public virtual bool EmitStructTypedefAlias => false;

    /// <summary>
    /// Returns true if stores through pointers to local memory that are based
    /// on phis or parameters, such as pointers moved in loops, must be emitted
    /// as volatile stores. Defaults to false; Metal overrides to true.
    /// </summary>
    public virtual bool VolatileIndirectLocalStores => false;

    /// <summary>
    /// Returns true if integer additions, subtractions, multiplications,
    /// negations and left shifts are emitted through unsigned types if
    /// <see cref="CompilationProperties.SignedOverflowMode"/> requests them to
    /// wrap around, as signed overflow is undefined in the C-family languages.
    /// Defaults to true; CPU (C# wraps around) and ROCm (hipcc receives
    /// <c>-fwrapv</c>) override to false.
    /// </summary>
    public virtual bool WrapsSignedArithmeticThroughUnsignedTypes => true;

    /// <summary>
    /// Returns true if narrow integer loads and stores at constant offsets of
    /// wider integer locals, such as a byte of an int local, must be emitted
    /// as loads and stores of the whole local, which shift and mask the
    /// narrow part out of the local or into it. Defaults to false; Metal
    /// overrides to true.
    /// </summary>
    public virtual bool WidensNarrowLocalAccesses => false;

    /// <summary>
    /// Returns the intrinsic emitter for this language.
    /// </summary>
    public abstract IntrinsicEmitter CreateIntrinsicEmitter();

    /// <summary>
    /// Emits a kernel parameter declaration for the entry point.
    /// Override to append buffer index attributes (e.g., Metal's
    /// <c>[[buffer(n)]]</c>) or to wrap scalar types in <c>constant T&amp;</c>.
    /// </summary>
    /// <param name="type">The IR type of the parameter.</param>
    /// <param name="typeName">The target-language type name.</param>
    /// <param name="paramName">The generated parameter name.</param>
    /// <param name="bufferIndex">The current kernel argument/buffer slot index.</param>
    /// <returns>The full parameter declaration string to emit.</returns>
    public virtual string EmitNonFlattenedKernelParam(
        TypeValue type,
        string typeName,
        string paramName,
        int bufferIndex) =>
        $"{typeName} {paramName}";

    /// <summary>
    /// Returns a statement to emit at the start of the kernel entry point for
    /// the given entry point parameter (as declared by
    /// <see cref="EmitNonFlattenedKernelParam"/>), or <see langword="null"/>.
    /// </summary>
    public virtual string? EmitKernelParamPrologue(
        TypeValue type,
        string typeName,
        string paramName) =>
        null;

    /// <summary>
    /// The suffix of a kernel parameter that receives a buffer of pointers
    /// as a byte pointer, for languages that reject pointers to pointers as
    /// kernel parameter types (Metal, OpenCL C). The prologue converts it
    /// into the parameter of the pointer type.
    /// </summary>
    public const string PointerBufferSuffix = "_buffer";

    /// <summary>
    /// Returns true if the kernel entry point's first parameter (the thread index)
    /// should NOT be emitted as a buffer parameter. GPU backends return true and
    /// compute the index from built-in thread attributes instead.
    /// </summary>
    public virtual bool SkipsIndexParameter => false;

    /// <summary>
    /// Returns the code to compute the thread index from built-in
    /// thread attributes. Called at the start of the entry point body when
    /// <see cref="SkipsIndexParameter"/> is true and the entry point takes
    /// an index parameter.
    /// For 1D indices, computes a linear index. For 2D/3D struct indices,
    /// computes each component separately. For grouped launches, fills the
    /// <c>KernelIndex</c> from the group and thread-in-group ids.
    /// </summary>
    /// <param name="typeName">The target-language type name for the index.</param>
    /// <param name="paramName">The generated parameter name.</param>
    /// <param name="indexType">The IR type of the index parameter.</param>
    /// <param name="launch">How the entry point is launched.</param>
    /// <returns>Statement(s) to emit, or null if not applicable.</returns>
    public virtual string? EmitIndexComputation(
        string typeName,
        string paramName,
        TypeValue indexType,
        EntryPointLaunch launch) =>
        null;

    /// <summary>
    /// Returns the code that computes the index of an implicitly grouped 2D or
    /// 3D launch, which runs as a 1D grid over all threads of the extent. The
    /// linear thread id <c>i = (z * dimY + y) * dimX + x</c> is turned back
    /// into <c>x = i % dimX</c>, <c>y = (i / dimX) % dimY</c> and
    /// <c>z = i / (dimX * dimY)</c>, with the extent taken from the hidden
    /// launch-extent parameters. The 32-bit rebuild divides by multiplying with
    /// the magic number of the extent the launcher passes after the extents
    /// (see <see cref="EntryPointLaunch.GetDivisorMagicParameterName"/>).
    /// </summary>
    /// <param name="typeName">The target-language type name for the index.</param>
    /// <param name="paramName">The generated parameter name.</param>
    /// <param name="indexType">The IR type of the index.</param>
    /// <param name="linearIndex">
    /// The linear thread id: 64-bit if <paramref name="guarded"/>, otherwise
    /// 32-bit.
    /// </param>
    /// <param name="guarded">
    /// True if the launch rounds the thread count up to whole groups: the
    /// threads at or beyond the extent return before anything else runs. They
    /// are a suffix of the last group.
    /// </param>
    /// <param name="wide">
    /// True if the extent may have more than <see cref="uint.MaxValue"/>
    /// threads: the division then runs in 64 bits for such extents, behind a
    /// branch that is uniform for the whole launch, and in 32 bits otherwise.
    /// </param>
    /// <returns>The statements to emit.</returns>
    protected string EmitLinearIndexRebuild(
        string typeName,
        string paramName,
        StructureType indexType,
        string linearIndex,
        bool guarded,
        bool wide)
    {
        if (wide && !guarded)
            throw new ArgumentException("A wide rebuild needs the guard", nameof(wide));
        var narrowType = GetPrimitiveTypeName(ArithmeticBasicValueType.UInt32);
        var wideType = GetPrimitiveTypeName(ArithmeticBasicValueType.UInt64);
        int dimensions = Math.Min(indexType.NumFields, 3);
        string Extent(int dimension) =>
            EntryPointLaunch.GetExtentParameterName(dimension);
        var launch = EntryPointLaunch.Implicit(dimensions);

        var lines = new System.Text.StringBuilder();
        lines.AppendLine($"  {typeName} {paramName};");
        lines.AppendLine("  {");
        string indent = "    ";
        string linear = linearIndex;
        if (guarded)
        {
            var count = string.Join(
                " * ",
                Enumerable.Range(0, dimensions).Select(i =>
                    $"({wideType}){Extent(i)}"));
            lines.AppendLine($"    {wideType} _ilgpuc_i = {linearIndex};");
            lines.AppendLine($"    {wideType} _ilgpuc_n = {count};");
            lines.AppendLine("    if (_ilgpuc_i >= _ilgpuc_n) return;");
            linear = "_ilgpuc_i";
        }

        void EmitRebuild(string type, string indent)
        {
            bool magic = type == narrowType;
            lines.AppendLine($"{indent}{type} _ilgpuc_q0 = ({type}){linear};");
            for (int i = 0; i < dimensions; ++i)
            {
                var field = $"{paramName}.{StructureType.GetFieldName(i)}";
                var fieldType = indexType.Fields[i] is PrimitiveType primitive
                    ? GetPrimitiveTypeName(primitive.BasicValueType)
                    : GetPrimitiveTypeName(BasicValueType.Int32);
                var quotient = $"_ilgpuc_q{i}";
                if (i == dimensions - 1)
                {
                    lines.AppendLine($"{indent}{field} = ({fieldType}){quotient};");
                    break;
                }
                var divisor = $"_ilgpuc_d{i}";
                var next = $"_ilgpuc_q{i + 1}";
                lines.AppendLine($"{indent}{type} {divisor} = ({type}){Extent(i)};");
                if (magic)
                {
                    // q / d = (mulhi(q, m) + q) >> s in 33 bits (see
                    // AcceleratorStream.GetLaunchDivisorMagic)
                    var magicName = launch.GetDivisorMagicParameterName(i);
                    var high = EmitUnsignedMultiplyHigh(quotient, $"({type}){magicName}");
                    lines.AppendLine(
                        $"{indent}{type} {next} = ({type})((({wideType}){high} + " +
                        $"{quotient}) >> ({type})({magicName} >> 32));");
                }
                else
                {
                    lines.AppendLine($"{indent}{type} {next} = {quotient} / {divisor};");
                }
                lines.AppendLine(
                    $"{indent}{field} = ({fieldType})" +
                    $"({quotient} - {next} * {divisor});");
            }
        }

        if (wide)
        {
            // Uniform for the whole launch: 32-bit math below 2^32 threads
            lines.AppendLine("    if ((_ilgpuc_n >> 32) == 0)");
            lines.AppendLine("    {");
            EmitRebuild(narrowType, "      ");
            lines.AppendLine("    }");
            lines.AppendLine("    else");
            lines.AppendLine("    {");
            EmitRebuild(wideType, "      ");
            lines.AppendLine("    }");
        }
        else
        {
            EmitRebuild(narrowType, indent);
        }
        lines.Append("  }");
        return lines.ToString();
    }

    /// <summary>
    /// Returns the index computation of a linear launch (see
    /// <see cref="EntryPointLaunch.IsLinear"/>): the offset of the launch
    /// chunk, if chunked, plus the local linear thread id. 2D and 3D
    /// indices are rebuilt from this linear index with the hidden launch
    /// extents (see <see cref="EmitLinearIndexRebuild"/>), in the row-major
    /// order of <c>Stride2D/3D.ReconstructFromElementIndex</c>: the threads
    /// beyond the extent return first, and chunked launches of 2^32 threads or
    /// more divide in 64 bits.
    /// </summary>
    /// <param name="launch">How the entry point is launched.</param>
    /// <param name="typeName">The target-language type name for the index.</param>
    /// <param name="paramName">The generated parameter name.</param>
    /// <param name="indexType">The IR type of the index parameter.</param>
    /// <param name="localLinearId">
    /// The 64-bit linear id of the thread within the launch chunk.
    /// </param>
    /// <param name="nativeLinearId">
    /// The linear id built-in of the thread that 1D launches which are not
    /// chunked convert to their index, or <paramref name="localLinearId"/>.
    /// </param>
    protected string EmitLinearIndexComputation(
        EntryPointLaunch launch,
        string typeName,
        string paramName,
        TypeValue indexType,
        string localLinearId,
        string? nativeLinearId = null)
    {
        if (indexType is not StructureType structType)
        {
            return launch.IsChunked
                ? $"  {typeName} {paramName} = ({typeName})(" +
                    $"{EntryPointLaunch.OffsetParameterName} + {localLinearId});"
                : nativeLinearId is not null
                    ? $"  {typeName} {paramName} = ({typeName}){nativeLinearId};"
                    : $"  {typeName} {paramName} = ({typeName})({localLinearId});";
        }

        var linear = launch.IsChunked
            ? $"{EntryPointLaunch.OffsetParameterName} + {localLinearId}"
            : localLinearId;

        var wideType = GetPrimitiveTypeName(ArithmeticBasicValueType.UInt64);
        return EmitLinearIndexRebuild(
            typeName,
            paramName,
            structType,
            $"({wideType})({linear})",
            guarded: true,
            wide: launch.IsChunked);
    }

    /// <summary>
    /// Returns the prefix that offsets the group id of a <c>KernelIndex</c> by
    /// the first group of the launch chunk, empty if the launch is not
    /// chunked.
    /// </summary>
    /// <param name="launch">How the entry point is launched.</param>
    protected static string GetGroupOffsetPrefix(EntryPointLaunch launch) =>
        launch.IsChunked ? $"{EntryPointLaunch.GroupOffsetParameterName} + " : "";

    /// <summary>
    /// The target-language type of the hidden launch-extent parameters, or
    /// <see langword="null"/> if the backend launches exactly the requested
    /// number of threads. When set, the entry points of implicitly grouped
    /// launches receive one extra trailing parameter per index dimension
    /// (named by <see cref="EntryPointLaunch.GetExtentParameterName"/>) and
    /// return early for threads outside the extent. The launch rounds the
    /// thread count up to whole groups, so these threads exist whenever the
    /// extent is not a multiple of the group size. Chunked launches (see
    /// <see cref="EntryPointLaunch.IsChunked"/>) also receive the hidden
    /// offset parameter of this type.
    /// </summary>
    public virtual string? LaunchExtentTypeName => null;

    /// <summary>
    /// Returns the number of hidden launch-extent parameters of an entry point
    /// with the given launch: one per index dimension of implicitly grouped
    /// launches if <see cref="LaunchExtentTypeName"/> is set, otherwise none.
    /// </summary>
    /// <param name="launch">How the entry point is launched.</param>
    public virtual int GetNumLaunchExtents(EntryPointLaunch launch) =>
        LaunchExtentTypeName is not null && launch.IsImplicit
            ? launch.NumLaunchArguments
            : 0;

    /// <summary>
    /// Returns the declaration of a hidden launch-extent parameter of the
    /// entry point.
    /// </summary>
    /// <param name="paramName">The name of the parameter.</param>
    /// <param name="bufferIndex">
    /// The argument index of the parameter on backends that bind kernel
    /// arguments to explicit indices.
    /// </param>
    public virtual string EmitLaunchExtentParam(string paramName, int bufferIndex) =>
        $"{LaunchExtentTypeName} {paramName}";

    /// <summary>
    /// Returns the expression of the high 32 bits of the 64-bit product of two
    /// unsigned 32-bit values.
    /// </summary>
    protected virtual string EmitUnsignedMultiplyHigh(string left, string right) =>
        $"mulhi({left}, {right})";

    /// <summary>
    /// Returns true if implicitly grouped launches that are not chunked
    /// (launches with 32-bit launch indices) receive the hidden launch extents
    /// as well, because their launch rounds the threads up to whole groups.
    /// </summary>
    public virtual bool GuardsUnchunkedLaunches => true;

    /// <summary>
    /// The limit of the parameters of a kernel, counting the hidden launch
    /// parameters, or <see langword="null"/> if the backend has no limit to
    /// check at compile time.
    /// </summary>
    public virtual KernelParameterLimit? ParameterLimit => null;

    /// <summary>
    /// Returns the size and alignment of a kernel parameter of the given type
    /// in the parameter buffer, for limits that count bytes (see
    /// <see cref="ParameterLimit"/>). Pointers take 8 bytes, the views of
    /// languages that keep them take the 16 bytes of the view type.
    /// </summary>
    /// <param name="type">The IR type of the parameter.</param>
    public virtual (int Size, int Alignment) GetKernelParameterLayout(
        TypeValue type) =>
        type switch
        {
            PointerType => (8, 8),
            _ => (Math.Max(type.Size, 1), Math.Max(type.Alignment, 1)),
        };

    /// <summary>
    /// The name of the kernel parameter that packs the hidden launch
    /// parameters (see <see cref="FormatPackedLaunchParameter"/>).
    /// </summary>
    public const string PackedLaunchParameterName = "_ilgpuc_launch";

    /// <summary>
    /// Returns the declaration of the one kernel parameter that packs the
    /// hidden launch parameters into an array of longs, in the order of
    /// <see cref="EntryPointLaunch.GetHiddenParameterNames"/>, or
    /// <see langword="null"/> if each is a kernel parameter of its own.
    /// </summary>
    /// <param name="bufferIndex">The buffer index of the parameter.</param>
    public virtual string? FormatPackedLaunchParameter(int bufferIndex) => null;

    /// <summary>
    /// Returns true if struct literals should use C-style compound literal syntax:
    /// <c>(TypeName){ val0, val1, val2 }</c> instead of C# object initializer
    /// syntax: <c>new TypeName { Field0 = val0, ... }</c>.
    /// GPU backends (Metal, CUDA, OpenCL, ROCm) return true; CPU returns false.
    /// </summary>
    public virtual bool UsesCStyleStructLiterals => false;

    /// <summary>
    /// Returns true if the thread index and dimension built-ins are unsigned
    /// (e.g. <c>uint</c> or <c>size_t</c>), while the IR treats them as signed
    /// integers. Such built-ins are cast to their IR type so that comparisons
    /// and divisions with negative operands stay signed.
    /// </summary>
    public virtual bool HasUnsignedThreadBuiltIns => false;

    /// <summary>
    /// Returns true if the language is C#, whose conversions and arithmetic
    /// have the semantics of .NET: conversions of floating-point values to
    /// integers saturate, while they are undefined behavior in the C-family
    /// languages.
    /// </summary>
    public virtual bool HasDotNetIntegerSemantics => false;

    /// <summary>
    /// Returns the qualifiers of the helper functions the generated code calls
    /// (see <see cref="GenerationContext.AddHelperFunction"/>).
    /// </summary>
    public virtual string HelperFunctionQualifiers =>
        $"{DeviceFunctionAttribute} inline".TrimStart();

    /// <summary>
    /// Formats the conversion of a floating-point value to a 32- or 64-bit
    /// integer with the semantics of .NET: NaN converts to zero, and values
    /// beyond the range of the integer type convert to its minimum or maximum
    /// value. In the C-family languages, these conversions are undefined
    /// behavior. The default calls a helper function that checks the value
    /// before the cast. Languages with the semantics of .NET (see
    /// <see cref="HasDotNetIntegerSemantics"/>) convert as .NET does already.
    /// </summary>
    /// <param name="context">The generation context.</param>
    /// <param name="operand">The value to convert.</param>
    /// <param name="sourceType">The type of the value (Float32 or Float64).</param>
    /// <param name="targetType">The 32- or 64-bit integer type.</param>
    public virtual string FormatSaturatingConversion(
        GenerationContext context,
        string operand,
        ArithmeticBasicValueType sourceType,
        ArithmeticBasicValueType targetType)
    {
        var name = $"ilgpu_{GetHelperSuffix(sourceType)}_to_" +
            GetHelperSuffix(targetType);
        context.AddHelperFunction(name, () =>
        {
            bool isDouble = sourceType == ArithmeticBasicValueType.Float64;
            var source = GetPrimitiveTypeName(sourceType);
            var target = GetPrimitiveTypeName(targetType);
            string Bound(string value) => isDouble ? value + ".0" : value + ".0f";
            var check = targetType switch
            {
                ArithmeticBasicValueType.Int32 =>
                    $"isnan(x) ? 0 : x >= {Bound("2147483648")} ? 2147483647 : " +
                    $"x <= {Bound("-2147483648")} ? (-2147483647 - 1)",
                ArithmeticBasicValueType.UInt32 =>
                    $"isnan(x) || x <= 0 ? 0 : x >= {Bound("4294967296")} " +
                    "? 4294967295U",
                ArithmeticBasicValueType.Int64 =>
                    $"isnan(x) ? 0 : x >= {Bound("9223372036854775808")} " +
                    "? 9223372036854775807L : " +
                    $"x <= {Bound("-9223372036854775808")} " +
                    "? (-9223372036854775807L - 1)",
                _ =>
                    $"isnan(x) || x <= 0 ? 0 : " +
                    $"x >= {Bound("18446744073709551616")} " +
                    "? 18446744073709551615UL",
            };
            return string.Join(
                Environment.NewLine,
                $"{HelperFunctionQualifiers} {target} {name}({source} x) {{",
                $"    return {check} : ({target})x;",
                "}");
        });
        return $"{name}({operand})";
    }

    /// <summary>
    /// Formats a signed 32- or 64-bit integer division or remainder, whose
    /// operands may be the minimum value and -1, which overflow. .NET throws
    /// in this case, and the C-family languages leave it undefined. The
    /// default calls a helper function that gives the wrapped quotient, the
    /// minimum value, and the remainder zero for the divisor -1, which kernels
    /// compiled with <see cref="SignedOverflowMode.Wrap"/> call. Languages with
    /// the semantics of .NET (see <see cref="HasDotNetIntegerSemantics"/>)
    /// throw as .NET does.
    /// </summary>
    /// <param name="context">The generation context.</param>
    /// <param name="isRemainder">True for a remainder, false for a division.</param>
    /// <param name="dividend">The dividend.</param>
    /// <param name="divisor">The divisor.</param>
    /// <param name="type">The signed integer type (Int32 or Int64).</param>
    public virtual string FormatSignedDivision(
        GenerationContext context,
        bool isRemainder,
        string dividend,
        string divisor,
        ArithmeticBasicValueType type)
    {
        var name = $"ilgpu_{(isRemainder ? "rem" : "div")}_{GetHelperSuffix(type)}";
        context.AddHelperFunction(name, () =>
        {
            var signed = GetPrimitiveTypeName(type);
            var unsigned = GetPrimitiveTypeName(
                type == ArithmeticBasicValueType.Int32
                    ? ArithmeticBasicValueType.UInt32
                    : ArithmeticBasicValueType.UInt64);
            var result = isRemainder
                ? "y == -1 ? 0 : x % y"
                : $"y == -1 ? ({signed})-({unsigned})x : x / y";
            return string.Join(
                Environment.NewLine,
                $"{HelperFunctionQualifiers} {signed} {name}({signed} x, {signed} y) {{",
                $"    return {result};",
                "}");
        });
        return $"{name}({dividend}, {divisor})";
    }

    /// <summary>
    /// Returns the short name of a type in the names of helper functions.
    /// </summary>
    private static string GetHelperSuffix(ArithmeticBasicValueType type) => type switch
    {
        ArithmeticBasicValueType.Float32 => "f32",
        ArithmeticBasicValueType.Float64 => "f64",
        ArithmeticBasicValueType.Int32 => "i32",
        ArithmeticBasicValueType.UInt32 => "u32",
        ArithmeticBasicValueType.Int64 => "i64",
        ArithmeticBasicValueType.UInt64 => "u64",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    /// <summary>
    /// Returns additional built-in parameter declarations to append after all regular
    /// parameters in a kernel entry-point signature. Used by backends (Metal) where
    /// thread position, group index, etc. must be declared as explicit kernel parameters
    /// with attribute qualifiers rather than accessed as pre-declared globals.
    /// </summary>
    public virtual IEnumerable<string> GetKernelBuiltInParameters() => [];

    /// <summary>
    /// Returns the built-in parameter declarations of the given kernel entry point:
    /// those of <see cref="GetKernelBuiltInParameters"/>, which helper methods
    /// receive as well, and those that only the kernel function itself reads.
    /// </summary>
    /// <param name="entryPoint">The kernel entry point.</param>
    public virtual IEnumerable<string> GetEntryPointBuiltInParameters(
        Method entryPoint) =>
        GetKernelBuiltInParameters();

    /// <summary>
    /// Returns the kernel built-in parameters as parameters of helper methods,
    /// which receive them from their callers: the declaration of each built-in
    /// parameter without its attribute qualifier, and its name as the argument.
    /// </summary>
    public IEnumerable<HelperScopeParameter> GetHelperBuiltInParameters()
    {
        foreach (var builtIn in GetKernelBuiltInParameters())
        {
            int attribute = builtIn.IndexOf("[[", StringComparison.Ordinal);
            var declaration = (attribute < 0 ? builtIn : builtIn[..attribute]).Trim();
            var name = declaration[(declaration.LastIndexOf(' ') + 1)..];
            yield return new(declaration, name);
        }
    }
}

/// <summary>
/// Enumeration of language features that may or may not be supported.
/// </summary>
enum LanguageFeature
{
    /// <summary>
    /// Support for generic/private address space.
    /// </summary>
    GenericAddressSpace,

    /// <summary>
    /// Support for constant address space.
    /// </summary>
    ConstantAddressSpace,

    /// <summary>
    /// Support for local/thread-group shared memory.
    /// </summary>
    LocalAddressSpace,

    /// <summary>
    /// Support for atomic operations.
    /// </summary>
    Atomics,

    /// <summary>
    /// Support for barrier/fence operations.
    /// </summary>
    Barriers,

    /// <summary>
    /// Support for inline functions.
    /// </summary>
    InlineFunctions,

    /// <summary>
    /// Support for recursive function calls.
    /// </summary>
    Recursion,

    /// <summary>
    /// Support for calls to functions of the CUDA math API by their names, which
    /// external methods with an <c>[External]</c> name, such as the
    /// <c>CudaLibDevice</c> functions, call.
    /// </summary>
    ExternalFunctions,

    /// <summary>
    /// Support for atomic operations on generic pointers that can point to
    /// thread-local memory. Accelerators with generic pointers but without atomic
    /// instructions on thread-local memory (CUDA and ROCm) reject them: atomics
    /// on pointers into a single, local address space are lowered to plain
    /// read-modify-write operations instead.
    /// </summary>
    GenericLocalAtomics,
}

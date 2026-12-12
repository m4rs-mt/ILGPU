// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: Global.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC.IR.PureValues;
using ILGPUC.IR.Rewriting;

namespace ILGPUC.IR.ModuleValues;

/// <summary>
/// Specifies by what the array length of a global is multiplied on the target
/// accelerator.
/// </summary>
enum GlobalArrayScale
{
    /// <summary>
    /// The array length is the number of elements.
    /// </summary>
    None,

    /// <summary>
    /// The array length is the number of elements for every thread of the
    /// largest group of the target accelerator.
    /// </summary>
    GroupThreads,

    /// <summary>
    /// The array length is the number of elements for every warp of the largest
    /// group of the target accelerator.
    /// </summary>
    GroupWarps,
}

/// <summary>
/// Represents an allocation operation in local memory, shared, or global memory.
/// </summary>
sealed partial class Global :
    ModuleValue,
    IAllocationValue,
    IValueClassInformation
{
    /// <summary>
    /// Returns the global class.
    /// </summary>
    static ValueClass IValueClassInformation.ValueClass => ValueClass.Global;

    private readonly int _initializerMethodIndex;

    /// <summary>
    /// Constructs a new malloc node.
    /// </summary>
    /// <param name="initializer">The value initializer.</param>
    /// <param name="mallocType">The allocation type.</param>
    /// <param name="addressSpace">The target address space.</param>
    /// <param name="arrayLength">The optional array length.</param>
    /// <param name="valueInitializer">The optional value initializer.</param>
    /// <param name="rawArrayLength">The optional direct array length.</param>
    /// <param name="rawValueInitializer">The optional direct value initializer.</param>
    /// <param name="arrayScale">
    /// The scale of the direct array length on the target accelerator.
    /// </param>
    /// <param name="isAllocatedPerCopy">
    /// True if every copy of the code referring to the global allocates it.
    /// </param>
    /// <param name="tableData">
    /// The optional constant contents of a read-only table.
    /// </param>
    internal Global(
        in ModuleValueInitializer initializer,
        TypeValue mallocType,
        MemoryAddressSpace addressSpace,
        Method? arrayLength,
        Method? valueInitializer,
        PrimitiveValueBox? rawArrayLength = null,
        PrimitiveValueBox? rawValueInitializer = null,
        GlobalArrayScale arrayScale = GlobalArrayScale.None,
        bool isAllocatedPerCopy = false,
        StaticTableData? tableData = null)
        : base(
            initializer,
            initializer.Builder.CreatePointerType(
                mallocType,
                addressSpace))
    {
        this.Assert(
            addressSpace == MemoryAddressSpace.Local ||
            addressSpace == MemoryAddressSpace.Shared ||
            addressSpace == MemoryAddressSpace.Constant ||
            tableData is not null && addressSpace == MemoryAddressSpace.Global,
            $"Global requires Local/Shared/Constant address space (got {addressSpace})");
        this.Assert(
            tableData is null || rawArrayLength.HasValue,
            "A table requires a direct array length");
        this.Assert(
            tableData is null ||
            addressSpace != MemoryAddressSpace.Shared &&
            arrayScale == GlobalArrayScale.None,
            "A table cannot be shared or scaled memory");

        arrayLength = rawArrayLength.HasValue ? null : arrayLength;
        valueInitializer = rawValueInitializer.HasValue ? null : valueInitializer;

        var values = ValueBuilderList.Create(
            Generation,
            ((arrayLength is not null) ? 1 : 0) +
            (valueInitializer is not null ? 1 : 0));
        if (arrayLength is not null)
            values.Add(arrayLength);
        if (valueInitializer is not null)
        {
            values.Add(valueInitializer);
            _initializerMethodIndex = arrayLength is not null ? 1 : 0;
        }

        this.Assert(
            arrayScale == GlobalArrayScale.None || rawArrayLength.HasValue,
            "A scaled array length requires a direct array length");

        ArrayLength = rawArrayLength;
        ValueInitializer = rawValueInitializer;
        ArrayScale = arrayScale;
        IsAllocatedPerCopy = isAllocatedPerCopy;
        TableData = tableData;

        Seal(ref values);
    }

    /// <summary>
    /// Returns <see cref="ValueClass.Global"/>.
    /// </summary>
    public override ValueClass ValueClass => ValueClass.Global;

    /// <summary>
    /// Returns the allocation type.
    /// </summary>
    public TypeValue AllocType => GetTypeAs<PointerType>().ElementType;

    /// <summary>
    /// Returns the address space of this allocation.
    /// </summary>
    public MemoryAddressSpace AddressSpace => GetTypeAs<PointerType>().AddressSpace;

    /// <summary>
    /// Returns the array length method (if any)..
    /// </summary>
    public Method? ArrayLengthMethod => Count > 0 ? GetValue<Method>(0) : null;

    /// <summary>
    /// Returns the current <see cref="ArrayLengthMethod"/>.
    /// </summary>
    Value? IAllocationValue.ArrayLengthValue => ArrayLengthMethod;

    /// <summary>
    /// Returns the array length method (if any)..
    /// </summary>
    public Method? ValueInitializerMethod =>
        Count > 0 ? GetValue<Method>(_initializerMethodIndex) : null;

    /// <summary>
    /// Returns the array length box.
    /// </summary>
    public PrimitiveValueBox? ArrayLength { get; }

    /// <summary>
    /// Returns the initializer value box.
    /// </summary>
    public PrimitiveValueBox? ValueInitializer { get; }

    /// <summary>
    /// Returns the scale of the array length on the target accelerator. The
    /// array length of a scaled global is not the final number of elements
    /// until the accelerator specialization resolves the scale.
    /// </summary>
    public GlobalArrayScale ArrayScale { get; }

    /// <summary>
    /// Returns true if every method and every inlined copy of a method referring
    /// to this global allocates a buffer of its own, as the back buffer of an
    /// array created with <c>new</c>, so that every call of a helper returning a
    /// new array returns a different array. Other globals, such as shared memory,
    /// local memory per thread and the back buffer that the arrays of
    /// <see cref="System.Array.Empty{T}"/> share, are one buffer for the kernel
    /// and all its helpers.
    /// </summary>
    public bool IsAllocatedPerCopy { get; }

    /// <summary>
    /// Returns the constant contents of this global if it holds a read-only table,
    /// which is initialized with them in whatever address space it is placed in
    /// (see <see cref="Transformations.LowerStaticTables"/>), or null. Kernels must
    /// not store to a table.
    /// </summary>
    public StaticTableData? TableData { get; }

    /// <summary>
    /// Returns true if this global holds a read-only table.
    /// </summary>
    public bool IsTable => TableData is not null;

    /// <inheritdoc/>
    public Global? Rewrite<TRewriter>(in TRewriter rewriter)
        where TRewriter : IModuleRewriter, allows ref struct =>
        rewriter.Builder.CreateGlobalDirect(
            Location,
            rewriter.RewriteAs<TypeValue>(AllocType),
            AddressSpace,
            ArrayLengthMethod is not null
                ? rewriter.RewriteAs<Method>(ArrayLengthMethod)
                : null,
            ValueInitializerMethod is not null
                ? rewriter.RewriteAs<Method>(ValueInitializerMethod)
                : null,
            ArrayLength,
            ValueInitializer,
            ArrayScale,
            IsAllocatedPerCopy,
            TableData);

    /// <summary>
    /// Rewrites this global into the given address space, which keeps the
    /// contents of a table.
    /// </summary>
    /// <param name="rewriter">The rewriter to use.</param>
    /// <param name="addressSpace">The new address space.</param>
    /// <returns>The rewritten global.</returns>
    public Global? Rewrite<TRewriter>(
        in TRewriter rewriter,
        MemoryAddressSpace addressSpace)
        where TRewriter : IModuleRewriter, allows ref struct =>
        rewriter.Builder.CreateGlobalDirect(
            Location,
            rewriter.RewriteAs<TypeValue>(AllocType),
            addressSpace,
            null,
            null,
            ArrayLength,
            ValueInitializer,
            ArrayScale,
            IsAllocatedPerCopy,
            TableData);

    /// <summary>
    /// Rewrites this global with the given number of elements, resolving its
    /// array scale.
    /// </summary>
    /// <param name="rewriter">The rewriter to use.</param>
    /// <param name="arrayLength">The number of elements to allocate.</param>
    /// <returns>The rewritten global.</returns>
    public Global? Rewrite<TRewriter>(
        in TRewriter rewriter,
        PrimitiveValueBox arrayLength)
        where TRewriter : IModuleRewriter, allows ref struct =>
        rewriter.Builder.CreateGlobalDirect(
            Location,
            rewriter.RewriteAs<TypeValue>(AllocType),
            AddressSpace,
            null,
            null,
            arrayLength,
            ValueInitializer,
            isAllocatedPerCopy: IsAllocatedPerCopy);

    /// <inheritdoc cref="Value.ToPrefixString"/>
    protected override string ToPrefixString() => "global";

    /// <inheritdoc cref="Value.ToArgString()"/>
    protected override string ToArgString()
    {
        var scaleString = ArrayScale != GlobalArrayScale.None
            ? $" x {ArrayScale}"
            : string.Empty;
        var baseString = $"{Type} [{ArrayLengthMethod?.ToReferenceString() ??
            ArrayLength.ToString() ?? "?"}{scaleString}]";
        if (TableData is not null)
            return $"{baseString} -> table {TableData.Name}";
        var initializerString = $"-> {ValueInitializerMethod?.ToReferenceString() ??
            ValueInitializer.ToString() ?? "N/A"}";
        return $"{baseString} {initializerString}";
    }

    /// <summary>
    /// Returns the hash code of the value id.
    /// </summary>
    public override int GetHashCode() => Id.GetHashCode();

    /// <summary>
    /// Returns true if the given value is exactly this value.
    /// </summary>
    public sealed override bool Equals(object? obj) =>
        obj is Global global && global.Id == Id;
}

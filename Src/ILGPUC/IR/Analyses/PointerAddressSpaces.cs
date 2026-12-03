// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                        Copyright (c) 2020-2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: PointerAddressSpaces.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------


// disable: max_line_length
using ILGPU;
using ILGPU.Util;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace ILGPUC.IR.Analyses;

/// <summary>
/// Represents different address spaces that can coexist via flags.
/// </summary>
[Flags]
enum AddressSpaceFlags : int
{
    /// <summary>
    /// No specific address spaces.
    /// </summary>
    None = 0,

    /// <summary cref="MemoryAddressSpace.Generic"/>
    Generic = 1 << MemoryAddressSpace.Generic,

    /// <summary cref="MemoryAddressSpace.Global"/>
    Global = 1 << MemoryAddressSpace.Global,

    /// <summary cref="MemoryAddressSpace.Shared"/>
    Shared = 1 << MemoryAddressSpace.Shared,

    /// <summary cref="MemoryAddressSpace.Local"/>
    Local = 1 << MemoryAddressSpace.Local,

    /// <summary cref="MemoryAddressSpace.Constant"/>
    Constant = 1 << MemoryAddressSpace.Constant,
}

/// <summary>
/// An internal address-space information object used to manage
/// <see cref="AddressSpaceFlags"/> flags.
/// </summary>
/// <remarks>
/// Constructs a new address-space information object.
/// </remarks>
/// <param name="flags">The associated flags.</param>
readonly struct AddressSpaceInfo(AddressSpaceFlags flags) : IEquatable<AddressSpaceInfo>
{
    /// <summary>
    /// Determines an address-space information instance based on type
    /// information.
    /// </summary>
    /// <param name="type">The source type.</param>
    /// <returns>
    /// The resolved address-space information for the given type.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static AddressSpaceInfo FromType(TypeValue type)
    {
        // Check for address-space dependencies
        if (!type.HasFlags(TypeFlags.AddressSpaceDependent))
            return default;

        // Determine the unified address space of all elements
        if (type is AddressSpaceType addressSpaceType)
            return addressSpaceType.AddressSpace;

        // Unify all address space flags from each dependent field
        var structureType = type.AsNotNullCast<StructureType>();
        var result = new AddressSpaceInfo();
        foreach (var fieldType in structureType.Fields)
            result = Merge(result, FromType(fieldType));
        return result;
    }

    /// <summary>
    /// Creates an <see cref="AnalysisValue{T}"/> instance based on the given
    /// type information.
    /// information.
    /// </summary>
    /// <param name="type">The source type.</param>
    /// <returns>
    /// The resolved analysis value holding detailed address-space information
    /// for the given type.
    /// </returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static AnalysisValue<AddressSpaceInfo> AnalysisValueFromType(
        TypeValue type)
    {
        var unifiedAddressSpace = FromType(type);
        if (unifiedAddressSpace.Flags != AddressSpaceFlags.None &&
            type is StructureType structureType)
        {
            var childData = new AddressSpaceInfo[structureType.NumFields];
            for (int i = 0; i < structureType.NumFields; i++)
                childData[i] = FromType(structureType.Fields[i]);
            return new AnalysisValue<AddressSpaceInfo>(
                unifiedAddressSpace,
                childData);
        }
        return AnalysisValue.Create(unifiedAddressSpace, type);
    }

    /// <summary>
    /// Merges two information objects.
    /// </summary>
    /// <param name="first">The first info object.</param>
    /// <param name="second">The second info object.</param>
    /// <returns>
    /// Merged address space information based on both operands.
    /// </returns>
    public static AddressSpaceInfo Merge(
        AddressSpaceInfo first,
        AddressSpaceInfo second) =>
        new(first.Flags | second.Flags);

    /// <summary>
    /// Returns the underlying address-space flags.
    /// </summary>
    public AddressSpaceFlags Flags { get; } = flags;

    /// <summary>
    /// Returns the most generic address space that is compatible with all
    /// internally gathered address spaces.
    /// </summary>
    public MemoryAddressSpace UnifiedAddressSpace =>
        Flags == AddressSpaceFlags.None || !XMath.IsPowerOf2((int)Flags)
        ? MemoryAddressSpace.Generic
        : HasFlags(AddressSpaceFlags.Global)
        ? MemoryAddressSpace.Global
        : HasFlags(AddressSpaceFlags.Shared)
        ? MemoryAddressSpace.Shared
        : HasFlags(AddressSpaceFlags.Local)
        ? MemoryAddressSpace.Local
        : HasFlags(AddressSpaceFlags.Constant)
        ? MemoryAddressSpace.Constant
        : MemoryAddressSpace.Generic;

    /// <summary>
    /// Returns true if the given flags are set.
    /// </summary>
    /// <param name="flags">The flags to test.</param>
    /// <returns>True, if the given flags are set.</returns>
    public readonly bool HasFlags(AddressSpaceFlags flags) =>
        (Flags & flags) == flags;

    /// <summary>
    /// Returns true if the current instance is associated with the given
    /// address space.
    /// </summary>
    /// <param name="addressSpace">The address space to test.</param>
    /// <returns>
    /// True, if the current instance is associated with the given address space.
    /// </returns>
    public readonly bool HasAddressSpace(MemoryAddressSpace addressSpace) =>
        HasFlags((AddressSpaceFlags)(1 << (int)addressSpace));

    /// <summary>
    /// Returns true if the given info object is equal to the current instance.
    /// </summary>
    /// <param name="other">The other info object.</param>
    /// <returns>
    /// True, if the given info object is equal to the current instance.
    /// </returns>
    public readonly bool Equals(AddressSpaceInfo other) =>
        Flags == other.Flags;

    /// <summary>
    /// Returns true if the given object is equal to the current instance.
    /// </summary>
    /// <param name="obj">The other object.</param>
    /// <returns>
    /// True, if the given object is equal to the current instance.
    /// </returns>
    public override readonly bool Equals(object? obj) =>
        obj is AddressSpaceInfo info && Equals(info);

    /// <summary>
    /// Returns the hash code of this instance.
    /// </summary>
    /// <returns>The hash code of this instance.</returns>
    public override readonly int GetHashCode() => (int)Flags;

    /// <summary>
    /// Returns the string representation of this instance.
    /// </summary>
    /// <returns>The string representation of this instance.</returns>
    public override readonly string ToString() =>
        Flags == AddressSpaceFlags.None
        ? "<None>"
        : UnifiedAddressSpace.ToString();

    /// <summary>
    /// Converts nullable <see cref="MemoryAddressSpace"/> values to information
    /// instances.
    /// </summary>
    /// <param name="addressSpace">The address space to convert.</param>
    public static implicit operator AddressSpaceInfo(
        MemoryAddressSpace? addressSpace) =>
        !addressSpace.HasValue
        ? new AddressSpaceInfo()
        : new AddressSpaceInfo(
            (AddressSpaceFlags)(1 << (int)addressSpace.Value));

    /// <summary>
    /// Returns true if the first and second information instances are the same.
    /// </summary>
    /// <param name="first">The first instance.</param>
    /// <param name="second">The second instance.</param>
    /// <returns>True, if the first and second instances are the same.</returns>
    public static bool operator ==(
        AddressSpaceInfo first,
        AddressSpaceInfo second) =>
        first.Equals(second);

    /// <summary>
    /// Returns true if the first and second information instances are not the
    /// same.
    /// </summary>
    /// <param name="first">The first instance.</param>
    /// <param name="second">The second instance.</param>
    /// <returns>
    /// True, if the first and second instances are not the same.
    /// </returns>
    public static bool operator !=(
        AddressSpaceInfo first,
        AddressSpaceInfo second) =>
        !first.Equals(second);
}

/// <summary>
/// Stores address space information from an address space analysis run.
/// </summary>
/// <param name="result">The result mapping.</param>
/// <remarks>
/// Constructs a new address space analysis result.
/// </remarks>
readonly struct AddressSpaceResults(FixPointAnalysisResult<AddressSpaceInfo>? result)
{
    /// <summary>
    /// Empty address space information.
    /// </summary>
    public static readonly AddressSpaceResults Empty = new(null);

    /// <summary>
    /// Returns address space information for the given value.
    /// </summary>
    /// <param name="value">The value to get address space information for.</param>
    /// <returns>Address space information for the value.</returns>
    public AddressSpaceInfo this[Value value] => result?.GetResult(value).Data ?? default;

    /// <summary>
    /// Returns the unified address space for the given value.
    /// </summary>
    /// <param name="value">The value to get the unified address space for.</param>
    /// <returns>The unified address space.</returns>
    public MemoryAddressSpace GetUnifiedAddressSpace(Value value) =>
        this[value].UnifiedAddressSpace;

    /// <summary>
    /// Returns the full analysis value (including per-field information) for the given value.
    /// </summary>
    /// <param name="value">The value to get analysis information for.</param>
    /// <returns>The full analysis value for the value.</returns>
    public AnalysisValue<AddressSpaceInfo> GetAnalysisValue(Value value) =>
        result?.GetResult(value)
        ?? AnalysisValue.Create(default(AddressSpaceInfo), value.Type);
}

/// <summary>
/// An analysis to determine safe address-space information for all values.
/// </summary>
/// <remarks>
/// Constructs a new analysis implementation.
/// </remarks>
/// <param name="flags">The analysis flags.</param>
sealed class PointerAddressSpaces(PointerAddressSpaces.AnalysisFlags flags) :
    FixPointAnalysis<AddressSpaceInfo, Forwards>()
{
    /// <summary>
    /// The analysis flags.
    /// </summary>
    [Flags]
    internal enum AnalysisFlags : int
    {
        /// <summary>
        /// Performs a conservative analysis.
        /// </summary>
        None = 0 << 0,

        /// <summary>
        /// Ignores generic address-space types during the analysis.
        /// </summary>
        IgnoreGenericAddressSpace = 1 << 0,

        /// <summary>
        /// Gives the results of calls to methods with an implementation the
        /// address spaces of the values these methods return.
        /// </summary>
        TrackReturnValues = 1 << 1,
    }

    /// <summary>
    /// Creates a new pointer analysis instance.
    /// </summary>
    /// <param name="flags">The analysis flags.</param>
    /// <returns>The created analysis instance.</returns>
    public static PointerAddressSpaces Create(AnalysisFlags flags) => new(flags);

    /// <summary>
    /// Applies address space analysis to an entire module starting from an entry point.
    /// </summary>
    /// <param name="rootMethod">The root (entry) method.</param>
    /// <param name="flags">The analysis flags.</param>
    /// <param name="canTrack">
    /// Returns true if the loads from the given allocation may read the values
    /// stored into it (see <see cref="TryCollectAccesses"/>). If not provided,
    /// the loads from all allocations whose address does not escape do.
    /// </param>
    /// <returns>Address space analysis results for all methods in the module.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static AddressSpaceResults AnalyzeModule(
        Method rootMethod,
        AnalysisFlags flags = AnalysisFlags.None,
        Func<Alloca, bool>? canTrack = null)
    {
        var analysis = Create(flags);
        analysis.TrackAllocations(rootMethod.Module, canTrack);

        // Globals live in the address space of their type (shared, local or
        // constant memory)
        var globalMap = rootMethod.Module.CreateGlobalMap<
            AnalysisValue<AddressSpaceInfo>>();
        foreach (var global in rootMethod.Module.Globals)
        {
            globalMap.Add(
                global,
                AddressSpaceInfo.AnalysisValueFromType(global.Type));
        }

        // Kernel parameters point to global memory
        foreach (var parameter in rootMethod.Parameters)
        {
            globalMap.Add(parameter, AnalysisValue.Create(
                new AddressSpaceInfo(AddressSpaceFlags.Global), parameter.Type));
        }

        var result = analysis.AnalyzeModule(rootMethod, globalMap);
        return new AddressSpaceResults(result);
    }

    /// <summary>
    /// Maps all loads from tracked allocations to the stores into their
    /// allocation and to the first field of the allocated type they read.
    /// </summary>
    private readonly Dictionary<Load, (List<(Store Store, int Field)> Stores, int Field)>
        _trackedLoads = [];

    /// <summary>
    /// Returns the number of (flattened) fields of the given type.
    /// </summary>
    public static int GetNumFields(TypeValue type) =>
        type is StructureType structureType ? structureType.NumFields : 1;

    /// <summary>
    /// The loads and stores through the addresses of allocations of the same
    /// type whose addresses meet in phis or predicates, such as the pointer
    /// locals of <c>int** p = c ? &amp;q : &amp;r</c>, which hold values of
    /// the same type (see <see cref="TryCollectAccesses"/>).
    /// </summary>
    internal sealed class AllocationAccesses
    {
        /// <summary>
        /// Returns the allocations, which all have the same type.
        /// </summary>
        public List<Alloca> Allocations { get; } = [];

        /// <summary>
        /// Returns the stores into the allocations with the first (flattened)
        /// field of the allocated type they write.
        /// </summary>
        public List<(Store Store, int Field)> Stores { get; } = [];

        /// <summary>
        /// Returns the loads from the allocations with the first (flattened)
        /// field of the allocated type they read.
        /// </summary>
        public List<(Load Load, int Field)> Loads { get; } = [];

        /// <summary>
        /// Returns the phis and predicates merging the addresses of the
        /// allocations and the casts of these addresses from <c>void*</c> back
        /// to pointers, with the first (flattened) field they point to: unlike
        /// other addresses, their element types do not follow their sources.
        /// </summary>
        public Dictionary<Value, int> Merges { get; } = [];
    }

    /// <summary>
    /// Collects the accesses through the addresses of a group of allocations.
    /// </summary>
    /// <param name="allocType">The allocated type of all allocations.</param>
    private sealed class AccessCollector(TypeValue allocType)
    {
        /// <summary>
        /// The number of (flattened) fields of the allocated type.
        /// </summary>
        private readonly int _numFields = GetNumFields(allocType);

        /// <summary>
        /// Maps all addresses derived from the allocations to the first field
        /// they point to and to the element type they had before a cast to
        /// <c>void*</c> (or null).
        /// </summary>
        private readonly Dictionary<Value, (int Field, TypeValue? Void)> _addresses =
            [];

        /// <summary>
        /// The phis and predicates merging addresses, in the order found.
        /// </summary>
        private readonly List<Value> _merges = [];

        /// <summary>
        /// Returns the collected accesses.
        /// </summary>
        public AllocationAccesses Accesses { get; } = new();

        /// <summary>
        /// Collects the accesses through the addresses of the given allocation
        /// and of all allocations whose addresses meet them in phis or
        /// predicates. All other operands of these phis and predicates must be
        /// null pointers.
        /// </summary>
        public bool TryCollect(Alloca root)
        {
            var allocations = Accesses.Allocations;
            allocations.Add(root);
            for (int i = 0; i < allocations.Count; ++i)
            {
                if (!TryCollect(allocations[i], 0, null))
                    return false;

                // Continue with the allocations of the other operands
                foreach (var merge in _merges)
                {
                    foreach (var operand in GetOperands(merge))
                    {
                        if (operand is NullValue || _addresses.ContainsKey(operand))
                            continue;
                        if (FindAllocation(operand, []) is not Alloca other ||
                            !other.AllocType.Equals(allocType))
                        {
                            return false;
                        }
                        if (!allocations.Contains(other))
                            allocations.Add(other);
                    }
                }
            }

            // All operands of a merge are addresses pointing to the same field
            foreach (var merge in _merges)
            {
                var address = _addresses[merge];
                foreach (var operand in GetOperands(merge))
                {
                    if (operand is not NullValue &&
                        (!_addresses.TryGetValue(operand, out var other) ||
                        other.Field != address.Field ||
                        !Equals(other.Void, address.Void)))
                    {
                        return false;
                    }
                }
            }

            // Merges must point to elements whose types follow the allocated
            // type when it is specialized
            foreach (var (merge, field) in Accesses.Merges)
            {
                if (!IsMergedElement(merge.Type, field))
                    return false;
            }
            return true;
        }

        /// <summary>
        /// Returns true if the given type of a merge pointing to the given
        /// field is a pointer to <c>void</c>, to the allocated type, to the
        /// (flattened) field or to another pointer or view in the address space
        /// of the field. Pointers to other elements, such as a nested structure
        /// holding a pointer, would not follow the specialized allocated type.
        /// Such merges keep their allocations generic, which backends without
        /// generic pointers report as a generic pointer that is stored to memory;
        /// backends with generic pointers accept them.
        /// </summary>
        private bool IsMergedElement(TypeValue type, int field)
        {
            if (type is not PointerType { ElementType: var element })
                return false;
            if (element is VoidType || field == 0 && element.Equals(allocType))
                return true;
            return IsPointeeType(
                allocType is StructureType structureType
                    ? structureType[field]
                    : allocType,
                element);
        }

        /// <summary>
        /// Returns the merged operands of the given phi or predicate.
        /// </summary>
        private static ReadOnlySpan<Value> GetOperands(Value merge) =>
            merge is PhiValue phi ? phi.Arguments : merge.Values[1..];

        /// <summary>
        /// Returns an allocation the given address may be derived from.
        /// </summary>
        private static Alloca? FindAllocation(Value value, HashSet<Value> visited)
        {
            while (visited.Add(value))
            {
                switch (value)
                {
                    case Alloca alloca:
                        return alloca;
                    case BaseAddressSpaceCast or
                        LoadFieldAddress or
                        LoadElementAddress:
                        value = value.Values[0];
                        break;
                    case PhiValue or Predicate:
                        foreach (var operand in GetOperands(value))
                        {
                            if (FindAllocation(operand, visited) is { } alloca)
                                return alloca;
                        }
                        return null;
                    default:
                        return null;
                }
            }
            return null;
        }

        /// <summary>
        /// Collects all loads and stores through the given address, which
        /// points to the given field of the allocated type, possibly as a
        /// <c>void*</c> converted from a pointer to the given element type.
        /// </summary>
        private bool TryCollect(Value address, int field, TypeValue? voidSource)
        {
            _addresses[address] = (field, voidSource);
            foreach (var use in address.Uses)
            {
                switch (use.Target)
                {
                    case Store store when use.Index == 0:
                        if (field + GetNumFields(store.Value.Type) > _numFields)
                            return false;
                        Accesses.Stores.Add((store, field));
                        break;
                    case Load load:
                        if (field + GetNumFields(load.Type) > _numFields)
                            return false;
                        Accesses.Loads.Add((load, field));
                        break;
                    case CompareValue:
                        // Comparisons only read the address itself
                        break;
                    case PhiValue or Predicate when use.Target is PhiValue ||
                        use.Index > 0:
                        if (!TryMerge(use.Target, field, voidSource))
                            return false;
                        break;
                    case LoadFieldAddress fieldAddress when use.Index == 0 &&
                        voidSource is null:
                        if (!TryCollect(
                            fieldAddress,
                            field + fieldAddress.FieldSpan.Index,
                            null))
                        {
                            return false;
                        }
                        break;
                    case PointerCast cast when use.Index == 0 && IsPointeeCast(cast):
                        if (!TryCollect(cast, field, voidSource))
                            return false;
                        break;
                    case PointerCast cast when use.Index == 0 &&
                        voidSource is null &&
                        cast.TargetElementType is VoidType:
                        // Addresses of pointer locals are void* on the IL stack
                        if (!TryCollect(cast, field, cast.SourceElementType))
                            return false;
                        break;
                    case PointerCast cast when use.Index == 0 &&
                        voidSource is not null &&
                        IsPointeeType(voidSource, cast.TargetElementType):
                        Accesses.Merges[cast] = field;
                        if (!TryCollect(cast, field, null))
                            return false;
                        break;
                    case PointerCast cast when use.Index == 0:
                        // Reinterpreted addresses may only be read
                        if (!IsReadOnly(cast))
                            return false;
                        break;
                    case LoadElementAddress elementAddress when use.Index == 0 &&
                        (voidSource is not null ||
                        _numFields > 1 &&
                        (field != 0 ||
                        elementAddress.Type is not PointerType
                        {
                            ElementType: var type
                        } ||
                        !type.Equals(allocType))):
                        // Element addresses relative to a field can reach any field
                        return false;
                    case AddressSpaceCast or LoadElementAddress when use.Index == 0:
                        if (!TryCollect(use.Target, field, voidSource))
                            return false;
                        break;
                    default:
                        return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Collects the accesses through the given phi or predicate, which
        /// merges an address pointing to the given field.
        /// </summary>
        private bool TryMerge(Value merge, int field, TypeValue? voidSource)
        {
            if (_addresses.TryGetValue(merge, out var address))
                return address.Field == field && Equals(address.Void, voidSource);
            _merges.Add(merge);
            Accesses.Merges[merge] = field;
            return TryCollect(merge, field, voidSource);
        }
    }

    /// <summary>
    /// Collects all loads and stores through addresses derived from the given
    /// allocation, such as field addresses or the address of a pointer local
    /// taken by <c>int** pp = &amp;q</c>, with the first (flattened) field of
    /// the allocated type they access. Allocations of the same type whose
    /// addresses meet in phis or predicates are collected together, such as
    /// the pointer locals of <c>int** p = c ? &amp;q : &amp;r</c>.
    /// </summary>
    /// <returns>
    /// Null if an address escapes or is reinterpreted before writes, so that
    /// anything could be stored into the allocations.
    /// </returns>
    public static AllocationAccesses? TryCollectAccesses(Alloca alloca)
    {
        var collector = new AccessCollector(alloca.AllocType);
        return collector.TryCollect(alloca) ? collector.Accesses : null;
    }

    /// <summary>
    /// Returns true if the given pointer cast keeps its element type or casts a
    /// pointer to a pointer into a pointer to another pointer in the same
    /// address space (such as <c>int**</c> to <c>void**</c>), whose elements
    /// keep the address space of the source (see <see cref="PointerCast"/>).
    /// </summary>
    private static bool IsPointeeCast(PointerCast cast) =>
        IsPointeeType(cast.SourceElementType, cast.TargetElementType);

    /// <summary>
    /// Returns true if pointers to the given element types access the same
    /// values: both types are equal, or both are pointers or views into the
    /// same address space.
    /// </summary>
    private static bool IsPointeeType(TypeValue source, TypeValue target) =>
        source.Equals(target) ||
        source is AddressSpaceType sourceElement &&
        target is AddressSpaceType targetElement &&
        sourceElement.AddressSpace == targetElement.AddressSpace;

    /// <summary>
    /// Returns true if the given address is only read (loaded from), possibly
    /// through derived addresses.
    /// </summary>
    public static bool IsReadOnly(Value value)
    {
        foreach (var use in value.Uses)
        {
            switch (use.Target)
            {
                case Load:
                    break;
                case AddressSpaceCast or
                    PointerCast or
                    LoadElementAddress or
                    LoadFieldAddress when use.Index == 0:
                    if (!IsReadOnly(use.Target))
                        return false;
                    break;
                default:
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Tracks the loads from all allocations holding addresses that are stored
    /// into at least once, whose address does not escape and that the given
    /// predicate accepts: these loads read the values stored into the
    /// allocation, including values derived from earlier loads (such as a
    /// pointer field incremented in a loop), instead of addresses of unknown
    /// origin. Allocations whose addresses meet in phis or predicates are
    /// tracked together, and only if the predicate accepts all of them.
    /// </summary>
    private void TrackAllocations(Module module, Func<Alloca, bool>? canTrack)
    {
        var collected = new HashSet<Alloca>();
        foreach (var method in module.Methods)
        {
            if (!method.HasImplementation)
                continue;
            method.ForEachValue<Alloca>(alloca =>
            {
                if (!alloca.AllocType.HasFlags(TypeFlags.AddressSpaceDependent) ||
                    collected.Contains(alloca) ||
                    TryCollectAccesses(alloca) is not { } accesses)
                {
                    return;
                }
                collected.UnionWith(accesses.Allocations);
                if (accesses.Stores.Count < 1 ||
                    canTrack is not null &&
                    !accesses.Allocations.TrueForAll(canTrack.Invoke))
                {
                    return;
                }
                foreach (var (load, field) in accesses.Loads)
                    _trackedLoads[load] = (accesses.Stores, field);
            });
        }
    }

    /// <summary>
    /// Analyzes a load from a tracked allocation: it reads the fields of all
    /// values stored into the allocation that overlap the loaded fields.
    /// </summary>
    private AnalysisValue<AddressSpaceInfo> AnalyzeLoad(
        Load load,
        List<(Store Store, int Field)> stores,
        int field,
        GlobalValueMap<AnalysisValue<AddressSpaceInfo>> data)
    {
        var fields = new AddressSpaceInfo[GetNumFields(load.Type)];
        foreach (var (store, storeField) in stores)
        {
            var value = GetOperand(store.Value, data);
            int numFields = GetNumFields(store.Value.Type);
            for (int i = 0; i < numFields; ++i)
            {
                int index = storeField + i - field;
                if (index >= 0 && index < fields.Length)
                {
                    fields[index] = AddressSpaceInfo.Merge(
                        fields[index],
                        GetField(value, i));
                }
            }
        }
        return load.Type is StructureType
            ? CreateStructure(fields)
            : AnalysisValue.Create(fields[0], load.Type);
    }

    /// <summary>
    /// Returns true if the analysis has the given flags.
    /// </summary>
    /// <param name="otherFlags">The flags.</param>
    /// <returns>True, if the analysis has the given flags.</returns>
    private bool HasFlags(AnalysisFlags otherFlags) =>
        (flags & otherFlags) != AnalysisFlags.None;

    /// <summary>
    /// Pure values are analyzed: address chains (casts, element and field
    /// addresses, views) inherit the address spaces of their sources.
    /// </summary>
    protected override bool AnalyzesPureValues => true;

    /// <summary>
    /// Returned values are merged into the values of their methods if the
    /// results of calls take the address spaces of the returned values (see
    /// <see cref="AnalysisFlags.TrackReturnValues"/>).
    /// </summary>
    protected override bool TracksReturnValues =>
        HasFlags(AnalysisFlags.TrackReturnValues);

    /// <summary>
    /// Returns the initial value of all values that are not seeded explicitly.
    /// </summary>
    /// <remarks>
    /// When ignoring the generic address space, every value starts without any
    /// address space and receives its information from <see cref="Analyze"/>
    /// alone. This keeps casts to the generic address space and generic phi or
    /// parameter types from polluting values whose sources are all known.
    /// Otherwise, every value starts with the address spaces of its type.
    /// </remarks>
    protected override AnalysisValue<AddressSpaceInfo>?
        TryProvideForType(TypeValue type) =>
        HasFlags(AnalysisFlags.IgnoreGenericAddressSpace)
        ? AnalysisValue.Create(default(AddressSpaceInfo), type)
        : AddressSpaceInfo.AnalysisValueFromType(type);

    /// <summary>
    /// Returns the unified address-space flags.
    /// </summary>
    protected override AddressSpaceInfo Merge(
        AddressSpaceInfo first,
        AddressSpaceInfo second) =>
        AddressSpaceInfo.Merge(first, second);

    /// <summary>
    /// Returns the current analysis value of the given operand.
    /// </summary>
    private AnalysisValue<AddressSpaceInfo> GetOperand(
        Value operand,
        GlobalValueMap<AnalysisValue<AddressSpaceInfo>> data) =>
        data.TryGetValue(operand, out var result)
        ? result
        : CreateInitialValue(operand.Type);

    /// <summary>
    /// Returns the information of the given field of a structure value, or the
    /// information of a scalar value for all of its fields.
    /// </summary>
    public static AddressSpaceInfo GetField(
        in AnalysisValue<AddressSpaceInfo> value,
        int index) =>
        value.IsStructure && index < value.NumFields
        ? value[index]
        : value.Data;

    /// <summary>
    /// Creates a structure analysis value from the given field information.
    /// </summary>
    private static AnalysisValue<AddressSpaceInfo> CreateStructure(
        AddressSpaceInfo[] fields)
    {
        var data = new AddressSpaceInfo();
        foreach (var field in fields)
            data = AddressSpaceInfo.Merge(data, field);
        return new AnalysisValue<AddressSpaceInfo>(data, fields);
    }

    /// <summary>
    /// Analyzes a field load from a structure value.
    /// </summary>
    private AnalysisValue<AddressSpaceInfo> AnalyzeGetField(
        GetField getField,
        GlobalValueMap<AnalysisValue<AddressSpaceInfo>> data)
    {
        var source = GetOperand(getField.Source, data);
        var span = getField.FieldSpan;
        if (getField.Type is not StructureType structureType)
            return AnalysisValue.Create(GetField(source, span.Index), getField.Type);

        var fields = new AddressSpaceInfo[structureType.NumFields];
        for (int i = 0; i < fields.Length; ++i)
            fields[i] = GetField(source, span.Index + i);
        return CreateStructure(fields);
    }

    /// <summary>
    /// Analyzes a field store into a structure value.
    /// </summary>
    private AnalysisValue<AddressSpaceInfo> AnalyzeSetField(
        SetField setField,
        GlobalValueMap<AnalysisValue<AddressSpaceInfo>> data)
    {
        var source = GetOperand(setField.Source, data);
        var value = GetOperand(setField.Value, data);
        var span = setField.FieldSpan;

        var fields = new AddressSpaceInfo[setField.StructureType.NumFields];
        for (int i = 0; i < fields.Length; ++i)
        {
            fields[i] = i >= span.Index && i < span.Index + span.Span
                ? GetField(value, i - span.Index)
                : GetField(source, i);
        }
        return CreateStructure(fields);
    }

    /// <summary>
    /// Analyzes a structure value built from its (flattened) fields.
    /// </summary>
    private AnalysisValue<AddressSpaceInfo> AnalyzeStructure(
        StructureValue structureValue,
        GlobalValueMap<AnalysisValue<AddressSpaceInfo>> data)
    {
        var operands = structureValue.Values;
        var fields = new AddressSpaceInfo[structureValue.StructureType.NumFields];
        for (int i = 0; i < fields.Length; ++i)
        {
            fields[i] = i < operands.Length
                ? GetOperand(operands[i], data).Data
                : default;
        }
        return CreateStructure(fields);
    }

    /// <summary>
    /// Analyzes a value to compute its address space information.
    /// </summary>
    /// <remarks>
    /// Values that derive an address from another one point into the address
    /// spaces of their source, loads from tracked allocations into the
    /// address spaces of the values stored into them and, when tracking return
    /// values, the results of calls into the address spaces of the values
    /// their targets return. All other values point into the address spaces of
    /// their types, including the generic one: a pointer loaded from other
    /// memory or returned from a call may point anywhere.
    /// </remarks>
    protected override AnalysisValue<AddressSpaceInfo> Analyze(
        Value value,
        GlobalValueMap<AnalysisValue<AddressSpaceInfo>> data)
    {
        switch (value)
        {
            case PhiValue phiValue:
                return MergePhiValue(phiValue, data);

            // A cast into a specific address space asserts it; a cast into the
            // generic one keeps pointing into the source's address spaces.
            case AddressSpaceCast cast:
                return cast.TargetAddressSpace != MemoryAddressSpace.Generic
                    ? AddressSpaceInfo.AnalysisValueFromType(cast.Type)
                    : AnalysisValue.Create(
                        GetOperand(cast.Source, data).Data,
                        cast.Type);

            // Address computations and views preserve the address space
            case PointerCast:
            case ViewCast:
            case LoadElementAddress:
            case LoadFieldAddress:
            case NewView:
            case SubView:
            case BaseAlignOperationValue:
                return AnalysisValue.Create(
                    GetOperand(value.Values[0], data).Data,
                    value.Type);

            case Predicate predicate:
                return Merge(
                    GetOperand(predicate.TrueValue, data),
                    GetOperand(predicate.FalseValue, data));

            case StructureValue structureValue:
                return AnalyzeStructure(structureValue, data);
            case GetField getField:
                return AnalyzeGetField(getField, data);
            case SetField setField:
                return AnalyzeSetField(setField, data);

            // A load from a tracked allocation reads the values stored into it
            case Load load when _trackedLoads.TryGetValue(load, out var source):
                return AnalyzeLoad(load, source.Stores, source.Field, data);

            // A null pointer is compatible with every address space
            case NullValue:
                return AnalysisValue.Create(default(AddressSpaceInfo), value.Type);

            // A call returns the values its target returns
            case MethodCall call when TracksReturnValues &&
                call.Target.HasImplementation &&
                !call.Target.IsVoid:
                return GetOperand(call.Target, data);

            default:
                return AddressSpaceInfo.AnalysisValueFromType(value.Type);
        }
    }
}

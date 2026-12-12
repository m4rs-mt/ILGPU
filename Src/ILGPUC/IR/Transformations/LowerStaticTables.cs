// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LowerStaticTables.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU.Resources;
using ILGPU.Runtime;
using ILGPUC.IR.BasicBlockValues;
using ILGPUC.IR.MethodValues;
using ILGPUC.IR.ModuleValues;
using ILGPUC.IR.PureValues;
using ILGPUC.Roslyn.Analysis;
using ILGPUC.Util;
using System;
using System.Collections.Generic;

namespace ILGPUC.IR.Transformations;

/// <summary>
/// Places the read-only tables of static arrays (see <see cref="Global.TableData"/>)
/// in the memory of the target and rejects kernels that store to them.
/// </summary>
/// <remarks>
/// <para>
/// The frontend creates one table <see cref="Global"/> per static array in the
/// constant address space. This pass runs before <see cref="LowerArrays"/> and decides
/// where each table lives:
/// </para>
/// <list type="bullet">
/// <item><description>
/// A table that kernels only index and measure is emitted once per module as
/// read-only data, in the constant address space as long as the tables fit into the
/// constant memory of the target (<see cref="ArchitectureSpecification
/// .MaxConstantMemoryBytes"/>), smallest tables first, and in global memory
/// otherwise.
/// </description></item>
/// <item><description>
/// A table whose array or element addresses are used in other ways (merged with other
/// arrays, passed to methods whose parameters cannot take it, stored, ...) has to follow
/// the types of local arrays, which these uses require. It becomes a table in local
/// memory that every thread initializes from the read-only contents. Every GPU target
/// (Cuda, ROCm, Metal and OpenCL) rejects such a copy of more than
/// <see cref="MaxCopiedTableBytes"/> bytes.
/// </description></item>
/// </list>
/// <para>
/// A table that is only passed to methods that read it stays read-only data on the CPU,
/// Cuda and ROCm. The methods take the table as a view of a local array: the CPU passes
/// it as is, and Cuda and ROCm (whose generic pointers accept the pointers into
/// constant and global memory) pass a view that has the type of local arrays and points
/// to the read-only data (see <see cref="LowerArrays"/>). Cuda and ROCm also pass the
/// address of an element to the methods that take it as a reference, and keep tables of
/// half values read-only data, which they hold as bit patterns (see
/// <see cref="CanInitializeProgramData"/>). Metal and OpenCL C type every pointer with
/// its address space and copy the table per thread instead.
/// </para>
/// <para>
/// Stores to the elements of a table are rejected, since all threads share it. A
/// flow-insensitive, field-sensitive may-point-to analysis over all methods of the
/// module (see <see cref="TableFlow"/>) marks every value that may hold the table or
/// the address of an element: marks flow through calls in both directions (arguments
/// to parameters, returned values to the results of every call, whether or not the
/// table came in through a parameter), returns, phis and selects, element and field
/// addresses, views and casts, and memory (a value that is loaded from the field of
/// memory that a marked value was stored to is marked, see <see cref="AliasClasses"/>
/// and <see cref="FieldOffsets"/>). Structures, tuples and closures are followed
/// field by field, so a structure that holds a table and an output view marks the
/// field of the table only. A store, an atomic or a write of a language statement
/// through a marked value is reported at the store, on every target.
/// </para>
/// <para>
/// An address of a table that leaves these edges cannot be followed, so it is
/// reported as well, at the use, on every target:
/// </para>
/// <list type="bullet">
/// <item><description>
/// Its conversion to an integer or another value that is not a pointer (this covers
/// offset arithmetic, bit casts, floating-point round trips, integer fields of
/// structures, implicit flows of the bits and shuffles, which all start with the
/// conversion).
/// </description></item>
/// <item><description>
/// Passing it to an inline language statement (inline assembly) or to a method
/// without implementation (an external method, such as CudaLibDevice.Frexp with an
/// out argument), which may write through it or keep it.
/// </description></item>
/// <item><description>
/// Storing it to memory that the analysis cannot follow, which is memory that the
/// views of the kernel parameters may alias (the host can pass views of one buffer)
/// and memory that a statement or a method without implementation can read. The
/// classes of memory are not field-sensitive for values, so a local array or a local
/// structure that one structure, tuple or closure holds together with a view of a
/// kernel parameter counts as parameter memory (a known false rejection: pass the
/// view separately).
/// </description></item>
/// <item><description>
/// Reading it from memory as a value that is not a pointer, or as a view or an array
/// whose lowered length holds the next field, through a reinterpreted address (see
/// <see cref="FieldOffsets"/>): a cast to a type with other kinds of fields (a view,
/// an array of another rank, an array and a pointer are different kinds), a view
/// cast, pointer arithmetic that leaves a field, an integer converted to a pointer, or
/// an address loaded from memory or returned by a method without implementation.
/// </description></item>
/// </list>
/// <para>
/// Every address of a table is therefore either followed or an error, except for
/// comparisons of addresses, which yield a bool only (the bits that a kernel could
/// infer from many comparisons are not followed). An imprecise address, such as the
/// reference to one of two fields that meet in a phi, a select or a helper parameter,
/// never causes an error by itself: it has the type of the field that it points to.
/// </para>
/// <para>
/// The analysis is conservative, so it rejects some valid kernels: a variable or a
/// helper parameter that ever holds a table counts as the table everywhere (a local
/// array that is stored to through the same address-taken variable, <c>out</c> or
/// <c>ref</c> helper or identity helper as a table; use a separate variable or
/// helper), and so does every element of an array of structures. An address that is
/// loaded from memory, returned by a method without implementation, or made by
/// pointer arithmetic on a field or by a cast to a type with other kinds of fields may
/// point to any field, so reading an integer through it is reported when the memory
/// of its class also holds a table address. A local array or structure that one
/// structure, tuple or closure holds together with a view of a kernel parameter counts
/// as memory of the parameters (see above). Methods without implementation cannot be
/// analyzed: they give the table a copy per thread, and an address of it that is
/// passed to one is reported.
/// </para>
/// <para>
/// The cost per table is the size of the IR that the table reaches, plus, for every
/// (class of memory, field) pair that a marked value is stored to, a visit of every
/// load and atomic of the class: the number of fields stored to times the readers per
/// class, times the number of tables. It is polynomial and terminates (every value and
/// field is marked once, every pair is visited once and an offset changes at most
/// three times), but it is not linear in the size of the IR.
/// </para>
/// </remarks>
sealed class LowerStaticTables(
    TransformationArgs args,
    ArchitectureSpecification specification) : Transformation(args)
{
    /// <summary>
    /// The size in bytes above which the GPU targets reject the copy of a table in the
    /// local memory of every thread. The local initializers of Metal that hold more
    /// constants fail in the compiler of the Apple GPU drivers, and the private memory
    /// of the other devices is small, with a stack of every thread of the size of the
    /// copy.
    /// </summary>
    public const long MaxCopiedTableBytes = 16 * 1024;

    private readonly Dictionary<Global, MemoryAddressSpace> _placement = [];
    private readonly Dictionary<Global, CopyReason> _copyReasons = [];

    /// <summary>
    /// The reasons for which a table needs a copy in the local memory of every thread.
    /// </summary>
    private enum CopyReason
    {
        /// <summary>
        /// A method that is not inlined receives the table, and its parameters cannot
        /// take it on this target.
        /// </summary>
        Method,

        /// <summary>
        /// The table is merged with other arrays, stored or its element addresses
        /// escape.
        /// </summary>
        Escapes,

        /// <summary>
        /// The half values of the table cannot initialize program data.
        /// </summary>
        HalfValues,

        /// <summary>
        /// The table exceeds the constant memory and the target has no program-scope
        /// arrays in global memory.
        /// </summary>
        NoProgramGlobals,
    }

    /// <summary>
    /// Returns true if the given target passes the tables of static arrays that methods
    /// only read to them as views of the read-only data (Cuda and ROCm), and the
    /// addresses of their elements as pointers into it, instead of the arrays
    /// themselves (CPU) or a copy per thread (Metal and OpenCL).
    /// </summary>
    /// <param name="specification">The architecture specification.</param>
    public static bool UsesPointerViewsOfTables(
        ArchitectureSpecification specification) =>
        specification.AcceleratorType is AcceleratorType.Cuda or AcceleratorType.ROCm;

    /// <summary>
    /// Returns true if methods can receive tables in read-only memory. The parameters
    /// of a method have the type of local arrays, which the generic pointers of the
    /// CPU, Cuda and ROCm accept. Metal and OpenCL C type every pointer with its address
    /// space, so that a method cannot take a table there, which is copied for every
    /// thread instead.
    /// </summary>
    private bool PassesTablesToMethods =>
        specification.AcceleratorType == AcceleratorType.CPU ||
        UsesPointerViewsOfTables(specification);

    /// <summary>
    /// Maps all tables to their placement.
    /// </summary>
    protected override void OnMap(ModuleTransform transform)
    {
        base.OnMap(transform);

        MapModuleValue<Global>(Map);
    }

    /// <summary>
    /// Places the tables of the module before rewriting them.
    /// </summary>
    protected override Module TransformInternal(Module module)
    {
        var tables = new List<Global>();
        foreach (var global in module.Globals)
        {
            if (global.IsTable)
                tables.Add(global);
        }
        if (tables.Count < 1)
            return module;

        // Tables that are only indexed share the constant memory of the target
        var aliases = new AliasClasses(module);
        var indexedTables = new List<Global>();
        foreach (var table in tables)
        {
            if (!VerifyAndCheckIndexedOnly(table, aliases, out var reason))
            {
                _placement[table] = MemoryAddressSpace.Local;
                _copyReasons[table] = reason;
            }
            else
                indexedTables.Add(table);
        }
        indexedTables.Sort((first, second) =>
        {
            int result = GetNumBytes(first).CompareTo(GetNumBytes(second));
            return result != 0 ? result : first.Id.CompareTo(second.Id);
        });

        long usedBytes = 0;
        foreach (var table in indexedTables)
        {
            // The half constants of the C-like GPU languages are calls, which cannot
            // initialize read-only data at program scope
            if (!CanInitializeProgramData(table))
            {
                _placement[table] = MemoryAddressSpace.Local;
                _copyReasons[table] = CopyReason.HalfValues;
                continue;
            }
            // The native compilers align every table to its element alignment
            long numBytes = GetNumBytes(table);
            long alignedBytes = TypeValue.Align(
                usedBytes,
                Math.Max(1, table.AllocType.Alignment));
            if (specification.MaxConstantMemoryBytes is not long limit ||
                alignedBytes + numBytes <= limit)
            {
                usedBytes = alignedBytes + numBytes;
                _placement[table] = MemoryAddressSpace.Constant;
            }
            else
            {
                // Targets without program-scope arrays in global memory keep the
                // table in an initialized copy per thread
                if (specification.SupportsProgramScopeGlobals)
                {
                    _placement[table] = MemoryAddressSpace.Global;
                }
                else
                {
                    _placement[table] = MemoryAddressSpace.Local;
                    _copyReasons[table] = CopyReason.NoProgramGlobals;
                }
            }
        }
        VerifyCopiedTables(tables);
        return base.TransformInternal(module);
    }

    /// <summary>
    /// Rejects the tables that the GPU targets (Cuda, ROCm, Metal and OpenCL) would
    /// have to copy to the local memory of every thread and that are larger than
    /// <see cref="MaxCopiedTableBytes"/>.
    /// </summary>
    private void VerifyCopiedTables(List<Global> tables)
    {
        if (specification.AcceleratorType == AcceleratorType.CPU)
            return;
        foreach (var table in tables)
        {
            long numBytes = GetNumBytes(table);
            if (_placement[table] != MemoryAddressSpace.Local ||
                numBytes <= MaxCopiedTableBytes)
            {
                continue;
            }
            // Indexing the array differently only helps if the copy comes from the way in
            // which the array is used, not from its element type or from the target
            var copyReason = _copyReasons[table];
            string reason = copyReason switch
            {
                CopyReason.Method => ErrorMessages.StaticTableCopyReasonMethod,
                CopyReason.Escapes => ErrorMessages.StaticTableCopyReasonEscapes,
                CopyReason.HalfValues => ErrorMessages.StaticTableCopyReasonHalf,
                _ => ErrorMessages.StaticTableCopyReasonProgramGlobals,
            };
            string advice = copyReason is CopyReason.Method or CopyReason.Escapes
                ? ErrorMessages.StaticTableCopyAdviceIndex
                : ErrorMessages.StaticTableCopyAdviceView;
            var location = table.Location;
            if (!location.IsKnown)
            {
                foreach (var use in table.Uses)
                {
                    if (use.Target.Location.IsKnown)
                    {
                        location = use.Target.Location;
                        break;
                    }
                }
            }
            throw new KernelCompilationException(
                KernelDiagnostic.UnsupportedConstructId,
                string.Format(
                    ErrorMessages.NotSupportedStaticTableCopy,
                    table.TableData!.Name,
                    numBytes,
                    MaxCopiedTableBytes,
                    reason,
                    advice),
                location);
        }
    }

    /// <summary>
    /// Returns true if the target initializes the given table in program data: the
    /// literals of half values are conversion calls (such as <c>__ushort_as_half</c>)
    /// on the targets other than the CPU and Metal. Cuda and ROCm hold the bit patterns
    /// of a table of half values as 16-bit integers and view them as half values, which
    /// structures with half fields do not allow.
    /// </summary>
    private bool CanInitializeProgramData(Global table)
    {
        if (specification.AcceleratorType is AcceleratorType.CPU
            or AcceleratorType.Metal)
        {
            return true;
        }
        foreach (var type in GetFieldTypes(table.AllocType))
        {
            if (type.BasicValueType == BasicValueType.Float16 &&
                !(UsesPointerViewsOfTables(specification) &&
                    table.AllocType is PrimitiveType))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Returns the types of the fields of the given element type.
    /// </summary>
    private static ReadOnlySpan<TypeValue> GetFieldTypes(TypeValue type) =>
        type is StructureType structure ? structure.Fields : new[] { type };

    /// <summary>
    /// Returns the size of the given table in bytes.
    /// </summary>
    private static long GetNumBytes(Global table) =>
        table.ArrayLength.GetValueOrDefault().Int64Value * table.AllocType.Size;

    /// <summary>
    /// Moves a table to its address space.
    /// </summary>
    private Value? Map(ModuleTransform transform, Global global) =>
        global.IsTable &&
        _placement.TryGetValue(global, out var addressSpace) &&
        addressSpace != global.AddressSpace
            ? global.Rewrite(transform, addressSpace)
            : global;

    /// <summary>
    /// Rejects stores to the elements of the given table (see
    /// <see cref="TableFlow"/>) and returns true if all arrays of the table are only
    /// used to index and measure the table.
    /// </summary>
    private bool VerifyAndCheckIndexedOnly(
        Global table,
        AliasClasses aliases,
        out CopyReason reason)
    {
        var flow = new TableFlow(
            table,
            aliases,
            PassesTablesToMethods,
            UsesPointerViewsOfTables(specification),
            specification.AcceleratorType is AcceleratorType.Metal
                or AcceleratorType.OpenCL);
        flow.Run();
        flow.RejectStores();
        bool indexedOnly = flow.IsIndexedOnly();
        reason = flow.Reason ?? CopyReason.Escapes;
        return indexedOnly;
    }

    /// <summary>
    /// Returns true if values of the given type can hold or contain the address of
    /// a table: pointers, views, arrays and structures of them. Integers never do:
    /// kernels that convert the address of a table to an integer are rejected (see
    /// <see cref="TableFlow"/>).
    /// </summary>
    private static bool HasPointers(TypeValue type) =>
        type switch
        {
            AddressSpaceType or ArrayType => true,
            StructureType structure => ContainsPointers(structure),
            _ => false,
        };

    private static bool ContainsPointers(StructureType structure)
    {
        foreach (var field in structure.Fields)
        {
            if (field is AddressSpaceType or ArrayType)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns true if the given scalar type holds an address (a pointer, a view or
    /// an array).
    /// </summary>
    private static bool IsPointer(TypeValue type) =>
        type is AddressSpaceType or ArrayType;

    /// <summary>
    /// Returns the number of (flattened) fields of the given type.
    /// </summary>
    private static int GetNumFields(TypeValue type) =>
        type is StructureType structure ? structure.NumFields : 1;

    /// <summary>
    /// Returns the type of the given (flattened) field of a type.
    /// </summary>
    private static TypeValue GetFieldType(TypeValue type, int field) =>
        type is StructureType structure ? structure.Fields[field] : type;

    /// <summary>
    /// Returns true if the given field span contains the given flattened field.
    /// </summary>
    private static bool Contains(FieldSpan span, int field) =>
        field >= span.Index && field < span.Index + span.Span;

    /// <summary>
    /// The offsets of addresses inside the memory that they point to, measured in
    /// flattened fields of the structure that the memory holds: the address of a
    /// field of a structure (see <see cref="LoadFieldAddress"/>) adds the index of
    /// the field to the offset of the structure. Offsets follow the addresses through
    /// phis, selects, structures, helper parameters and helper results, like the
    /// native integers of <see cref="Analyses.IntegerAddresses"/>. An address has one
    /// of three kinds of offsets:
    /// <list type="bullet">
    /// <item><description>
    /// A known field (zero or more).
    /// </description></item>
    /// <item><description>
    /// <see cref="Merged"/>: the address is one of several addresses of different
    /// fields, merged in a phi, a select, a helper parameter or a result. It is
    /// imprecise, but it has the type of the fields that it points to, so it can
    /// never read a field as another type.
    /// </description></item>
    /// <item><description>
    /// <see cref="Unknown"/>: the address is reinterpreted: a pointer cast to another
    /// type, a view cast, an integer converted to an address, pointer arithmetic that
    /// leaves the field that the address derives from, or an address that is loaded
    /// from memory or returned by a method without implementation. It may point to
    /// any field and read it as any type.
    /// </description></item>
    /// </list>
    /// The rules follow <see cref="Analyses.PointerAddressSpaces"/>: the element
    /// address of a field and a cast that is not a pointee cast reinterpret an address.
    /// </summary>
    private sealed class FieldOffsets
    {
        /// <summary>
        /// The offset of a reinterpreted address that may point to any field.
        /// </summary>
        public const int Unknown = -1;

        /// <summary>
        /// The offset of an address of one of several fields (an imprecise address).
        /// </summary>
        public const int Merged = -2;

        /// <summary>
        /// The offset of an address, and whether it derives from the address of a
        /// field (see <see cref="LoadFieldAddress"/>), as opposed to the address of
        /// a whole object.
        /// </summary>
        private readonly Dictionary<Value, (int Field, bool FromField)> _offsets = [];
        private readonly Stack<Value> _work = new();

        public FieldOffsets(Module module)
        {
            foreach (var global in module.Globals)
                Join(global, 0, false);
            foreach (var parameter in module.EntryPoint.Parameters)
                Join(parameter, 0, false);
            foreach (var method in module.Methods)
            {
                if (!method.HasImplementation)
                    continue;
                method.ForEachValue<Value<Method>>(value =>
                {
                    switch (value)
                    {
                        case Alloca:
                            Join(value, 0, false);
                            break;
                        case Load or IntAsPointerCast or AtomicValue:
                            if (HasPointers(value.Type))
                                Join(value, Unknown, false);
                            break;
                        case MethodCall call when
                            !call.Target.HasImplementation &&
                            HasPointers(call.Type):
                            Join(call, Unknown, false);
                            break;
                    }
                });
            }
            while (_work.Count > 0)
            {
                var value = _work.Pop();
                var (field, fromField) = _offsets[value];
                foreach (var use in value.Uses)
                    Propagate(use, field, fromField);
            }
        }

        /// <summary>
        /// Returns the offset of the given address: a field, <see cref="Merged"/> or
        /// <see cref="Unknown"/>.
        /// </summary>
        public int Get(Value address) =>
            _offsets.TryGetValue(address, out var offset) ? offset.Field : Unknown;

        private void Join(Value value, int field, bool fromField)
        {
            if (value is Method or BasicBlock or TypeValue)
                return;
            if (!_offsets.TryGetValue(value, out var current))
            {
                _offsets.Add(value, (field, fromField));
                _work.Push(value);
                return;
            }
            int joined = current.Field == field
                ? field
                : current.Field == Unknown || field == Unknown
                    ? Unknown
                    : Merged;
            fromField |= current.FromField;
            if (joined != current.Field || fromField != current.FromField)
            {
                _offsets[value] = (joined, fromField);
                _work.Push(value);
            }
        }

        private void Propagate(Use use, int field, bool fromField)
        {
            var target = use.Target;
            switch (target)
            {
                case Method or TypeValue:
                    break;
                case BasicBlock block:
                    // Returned addresses are the results of all calls
                    if (block.TerminationKind == BlockTerminationKind.Return)
                    {
                        foreach (var caller in block.Method.Uses)
                        {
                            if (caller.Target is MethodCall result && caller.Index == 0)
                                Join(result, field, fromField);
                        }
                    }
                    break;
                case LoadFieldAddress address:
                    Join(
                        address,
                        field >= 0 ? field + address.FieldSpan.Index : field,
                        true);
                    break;
                case LoadElementAddress address when use.Index == 0:
                    // The elements of the address of a field can be any field
                    Join(address, fromField ? Unknown : field, fromField);
                    break;
                case LoadArrayElementAddress address when use.Index == 0:
                    Join(address, field, fromField);
                    break;
                case PointerCast cast:
                    // Only casts that keep the kind of the pointee keep the field
                    Join(cast, IsPointeeCast(cast) ? field : Unknown, fromField);
                    break;
                case ViewCast or AlignTo:
                    Join(target, Unknown, fromField);
                    break;
                case AddressSpaceCast or ArrayToViewCast or ArrayValue or GCInit or
                    NewView or SubView or PhiValue or StructureValue or
                    GetField or SetField:
                    if (use.Index == 0 || target is not (NewView or SubView))
                        Join(target, field, fromField);
                    break;
                case Predicate when use.Index > 0:
                    Join(target, field, fromField);
                    break;
                case MethodCall call when
                    use.Index > 0 &&
                    call.Target.HasImplementation &&
                    use.Index - 1 < call.Target.NumParameters:
                    Join(call.Target.Parameters[use.Index - 1], field, fromField);
                    break;
                case Load or Store or CompareValue or Predicate or MethodCall or
                    GetArrayLength or GetViewLength or Alloca or AtomicValue or
                    LanguageEmitValue:
                    break;
                default:
                    if (HasPointers(target.Type))
                        Join(target, Unknown, fromField);
                    break;
            }
        }

        /// <summary>
        /// Returns true if the given cast keeps the layout of the element type, so that
        /// the flattened fields of the memory keep their indices: the element types
        /// are equal, or they have the same number of flattened fields of the same
        /// kinds (a pointer, a view, an array or a primitive type of the same basic
        /// type), such as a pointer to a pointer in another address space or a
        /// structure of views in another address space. A cast between a view, an
        /// array and a pointer reinterprets the memory, since a view and an array
        /// have two fields once they are lowered and a pointer has one (the rule of
        /// <see cref="Analyses.PointerAddressSpaces"/>).
        /// </summary>
        private static bool IsPointeeCast(PointerCast cast)
        {
            var source = cast.SourceElementType;
            var target = cast.TargetElementType;
            if (source.Equals(target))
                return true;
            int numFields = GetNumFields(source);
            if (numFields != GetNumFields(target))
                return false;
            for (int i = 0; i < numFields; ++i)
            {
                if (!HaveSameKind(GetFieldType(source, i), GetFieldType(target, i)))
                    return false;
            }
            return true;
        }

        private static bool HaveSameKind(TypeValue first, TypeValue second) =>
            first switch
            {
                PointerType => second is PointerType,
                ViewType => second is ViewType,
                ArrayType array =>
                    second is ArrayType other &&
                    array.NumDimensions == other.NumDimensions,
                PrimitiveType primitive =>
                    second is PrimitiveType other &&
                    primitive.BasicValueType == other.BasicValueType,
                _ => false,
            };
    }

    /// <summary>
    /// The classes of values that may point to the same memory, for the whole module
    /// (flow-insensitive and context-insensitive). Addresses that derive from each
    /// other (element and field addresses, casts, views, arrays, phis and selects),
    /// the arguments and parameters of calls and the results and returned values of
    /// methods share a class. Pointers that come from memory, integers and unknown
    /// calls, and pointers that are stored to memory or passed to unknown calls, are
    /// all in one class of unknown origin. A class of memory is not split into the
    /// fields of its structures, but every load and store knows the (flattened)
    /// field that it accesses (see <see cref="FieldOffsets"/>), so that a pointer
    /// that is stored to a field makes only the loads of that field yield the
    /// pointer.
    /// </summary>
    private sealed class AliasClasses
    {
        private readonly Dictionary<Value, int> _nodes = [];
        private readonly List<int> _parent = [];
        private readonly int _unknown;
        private readonly int _parameters;
        private readonly FieldOffsets _offsets;
        private bool _hasOpaqueReaders;
        private readonly List<(Value Reader, Value Address)> _readers = [];
        private readonly Dictionary<int, List<(Value Reader, int Offset)>>
            _readersByClass = [];

        public AliasClasses(Module module)
        {
            _offsets = new FieldOffsets(module);
            _unknown = _parent.Count;
            _parent.Add(_unknown);

            // The views that the host passes to the kernel may refer to the same
            // memory, and so do the other arrays in global memory
            _parameters = _parent.Count;
            _parent.Add(_parameters);
            foreach (var parameter in module.EntryPoint.Parameters)
            {
                if (HasPointers(parameter.Type))
                    Union(parameter, _parameters);
            }
            foreach (var global in module.Globals)
            {
                if (!global.IsTable && global.AddressSpace == MemoryAddressSpace.Global)
                    Union(global, _parameters);
            }

            // All returned values of a method share a class with its call results
            var returned = new Dictionary<Method, Value>();
            foreach (var method in module.Methods)
            {
                if (!method.HasImplementation || method.IsVoid)
                    continue;
                foreach (var block in method.Blocks)
                {
                    if (block.TerminationKind != BlockTerminationKind.Return ||
                        block.TerminationValue is not { } value ||
                        !HasPointers(value.Type))
                    {
                        continue;
                    }
                    if (returned.TryGetValue(method, out var first))
                        Union(first, value);
                    else
                        returned.Add(method, value);
                }
            }
            foreach (var method in module.Methods)
            {
                if (method.HasImplementation)
                    method.ForEachValue<Value<Method>>(value => Visit(value, returned));
            }
            foreach (var (reader, address) in _readers)
            {
                int root = Find(GetNode(address));
                if (!_readersByClass.TryGetValue(root, out var readers))
                {
                    readers = [];
                    _readersByClass.Add(root, readers);
                }
                readers.Add((reader, _offsets.Get(address)));
            }
        }

        /// <summary>
        /// Returns the loads and atomics whose address may point into the memory
        /// that the given address points to, with the (flattened) field that they
        /// read first.
        /// </summary>
        public List<(Value Reader, int Offset)>? GetReaders(Value address) =>
            _readersByClass.TryGetValue(Find(GetNode(address)), out var readers)
                ? readers
                : null;

        /// <summary>
        /// Returns the class of memory that the given address points to.
        /// </summary>
        public int GetClass(Value address) => Find(GetNode(address));

        /// <summary>
        /// Returns true if the given address points to memory that the analysis cannot
        /// follow: memory that the views of the kernel parameters (and the other
        /// arrays in global memory) may alias, since the host may pass views of the
        /// same buffer, and memory of unknown origin that inline assembly or a method
        /// without implementation may read, which no load of the module represents.
        /// </summary>
        public bool IsOpaqueMemory(Value address)
        {
            int root = Find(GetNode(address));
            return root == Find(_parameters) ||
                _hasOpaqueReaders && root == Find(_unknown);
        }

        /// <summary>
        /// Returns the (flattened) field that the given address points to, or
        /// <see cref="FieldOffsets.Unknown"/>.
        /// </summary>
        public int GetOffset(Value address) => _offsets.Get(address);

        private void Visit(Value value, Dictionary<Method, Value> returned)
        {
            switch (value)
            {
                case Method or BasicBlock or TypeValue:
                    break;
                case Load load:
                    if (HasPointers(load.Type))
                        Union(load, _unknown);
                    _readers.Add((load, load.Source));
                    break;
                case Store store:
                    if (HasPointers(store.Value.Type))
                        UnionUnknown(store.Value);
                    break;
                case AtomicValue atomic:
                    _readers.Add((atomic, atomic.Target));
                    break;
                case MethodCall call:
                    VisitCall(call, returned);
                    break;
                case LanguageEmitValue emit:
                    _hasOpaqueReaders |= emit.Values.Length > 0;
                    foreach (var argument in emit.Values)
                        UnionUnknown(argument);
                    break;
                case IntAsPointerCast:
                    Union(value, _unknown);
                    break;
                case PointerAsIntCast cast:
                    UnionUnknown(cast.Source);
                    break;
                default:
                    if (!HasPointers(value.Type))
                        break;
                    foreach (var operand in value.Values)
                    {
                        if (operand is not (Method or BasicBlock or TypeValue) &&
                            HasPointers(operand.Type))
                        {
                            Union(value, operand);
                        }
                    }
                    break;
            }
        }

        private void VisitCall(MethodCall call, Dictionary<Method, Value> returned)
        {
            var target = call.Target;
            var arguments = call.Arguments;
            for (int i = 0; i < arguments.Length; ++i)
            {
                if (!HasPointers(arguments[i].Type))
                    continue;
                if (target.HasImplementation && i < target.NumParameters)
                {
                    Union(arguments[i], target.Parameters[i]);
                }
                else
                {
                    _hasOpaqueReaders = true;
                    UnionUnknown(arguments[i]);
                }
            }
            if (!HasPointers(call.Type))
                return;
            if (target.HasImplementation && returned.TryGetValue(target, out var value))
                Union(call, value);
            else
                Union(call, _unknown);
        }

        private void UnionUnknown(Value value)
        {
            if (value is not (Method or BasicBlock or TypeValue) &&
                HasPointers(value.Type))
            {
                Union(value, _unknown);
            }
        }

        private int GetNode(Value value)
        {
            if (!_nodes.TryGetValue(value, out int node))
            {
                node = _parent.Count;
                _parent.Add(node);
                _nodes.Add(value, node);
            }
            return node;
        }

        private void Union(Value first, Value second) =>
            Union(GetNode(first), GetNode(second));

        private void Union(Value first, int second) => Union(GetNode(first), second);

        private void Union(int first, int second)
        {
            first = Find(first);
            second = Find(second);
            if (first != second)
                _parent[first] = second;
        }

        private int Find(int node)
        {
            while (_parent[node] != node)
            {
                _parent[node] = _parent[_parent[node]];
                node = _parent[node];
            }
            return node;
        }
    }

    /// <summary>
    /// The ways in which the address of a table leaves the analysis.
    /// </summary>
    private enum EscapeKind
    {
        /// <summary>
        /// The address is converted to an integer or another non-pointer value.
        /// </summary>
        Integer,

        /// <summary>
        /// The address is passed to an inline language statement.
        /// </summary>
        Statement,

        /// <summary>
        /// The address is passed to a method without implementation.
        /// </summary>
        External,

        /// <summary>
        /// The address is read from memory as a non-pointer value, through a
        /// reinterpreted address (see <see cref="FieldOffsets"/>).
        /// </summary>
        Reinterpreted,

        /// <summary>
        /// The address is stored to memory that the analysis cannot follow.
        /// </summary>
        Memory,

        /// <summary>
        /// The address of an element is returned by a method on a target that has
        /// no pointers into read-only data that a method can return.
        /// </summary>
        Returned,
    }

    /// <summary>
    /// A flow-insensitive, field-sensitive may-point-to analysis of one table over
    /// all methods of the module. It marks the values that may hold the table or the
    /// address of an element, until the marks do not change. Marks are kept per
    /// value and, for structures, per (flattened) field, as in
    /// <see cref="Analyses.IntegerAddresses"/>: the operands of a
    /// <see cref="StructureValue"/> are its fields, and the fields of a structure
    /// that do not hold the table are not marked.
    /// <list type="bullet">
    /// <item><description>
    /// Seeds are the arrays of the table (the loads of the static field) and all other
    /// users of the table.
    /// </description></item>
    /// <item><description>
    /// Marks flow from the arguments of calls to the parameters of the callee, from
    /// returned values to the results of all calls of the method (whether or not the
    /// table came in through a parameter), through phis, selects, structures and
    /// their fields, element and field addresses, views and casts.
    /// </description></item>
    /// <item><description>
    /// A marked value that is stored to memory marks the values that are loaded from
    /// the same field of the memory that the target of the store may alias (see
    /// <see cref="AliasClasses"/>), so a table that is stored to an <c>out</c> or
    /// <c>ref</c> parameter, to the field of a structure or to an address-taken
    /// variable is marked wherever it is loaded from there.
    /// </description></item>
    /// </list>
    /// Every store, atomic or write of a language statement through a marked value is
    /// rejected. So is every use that takes the address out of the analysis: its
    /// conversion to an integer or another non-pointer value, passing it to an inline
    /// language statement, storing it to memory that cannot be followed and reading it
    /// from memory through a reinterpreted address as a non-pointer value (an escape).
    /// With this, every address of a table is either followed or an error. The
    /// analysis marks every (value, field) pair once and visits every (class, field)
    /// pair that a marked value is stored to once, with all readers of the class, so
    /// its cost is the size of the IR that the table reaches plus the number of such
    /// pairs times the readers of their class (not linear in the size of the IR).
    /// </summary>
    private sealed class TableFlow(
        Global table,
        AliasClasses aliases,
        bool passesTablesToMethods,
        bool passesAddressesToMethods,
        bool rejectsReturnedAddresses)
    {
        /// <summary>
        /// A value and the (flattened) field of it that is marked, or -1 for values
        /// that are no structures.
        /// </summary>
        private readonly HashSet<(Value Value, int Field)> _marked = [];
        private readonly List<(Value Value, int Field)> _order = [];
        private readonly Dictionary<(Value Value, int Field), MethodCall?> _via = [];
        private readonly Stack<(Value Value, int Field)> _work = [];
        private readonly HashSet<(int Class, int Field)> _tainted = [];
        private readonly HashSet<(Method Method, int Field)> _returning = [];
        private readonly List<(Value Value, EscapeKind Kind, MethodCall? Call)>
            _escapes = [];
        private readonly List<(Value Value, MethodCall? Call)> _returned = [];

        /// <summary>
        /// The first reason found for which the table cannot stay read-only data.
        /// </summary>
        public CopyReason? Reason { get; private set; }

        private bool _seedsEscape;

        /// <summary>
        /// Marks the values that may hold the table until nothing changes.
        /// </summary>
        public void Run()
        {
            foreach (var use in table.Uses)
            {
                if (use.Target is ArrayValue && use.Index == 0)
                {
                    Mark(use.Target, -1, null);
                }
                else
                {
                    _seedsEscape = true;
                    Reason ??= CopyReason.Escapes;
                    Mark(use.Target, -1, null);
                }
            }
            while (_work.Count > 0)
            {
                var entry = _work.Pop();
                foreach (var use in entry.Value.Uses)
                    Propagate(entry.Value, entry.Field, use);
            }
        }

        /// <summary>
        /// Marks the given field of a structure, or the value if it is no structure.
        /// A negative field of a structure marks all of its fields that hold
        /// addresses.
        /// </summary>
        private void Mark(Value value, int field, MethodCall? call)
        {
            if (value is Method or BasicBlock or TypeValue)
                return;
            if (value.Type is StructureType structure)
            {
                if (field < 0)
                {
                    for (int i = 0; i < structure.NumFields; ++i)
                        Mark(value, i, call);
                    return;
                }
                if (!IsPointer(structure.Fields[field]))
                    return;
            }
            else
            {
                if (!IsPointer(value.Type))
                    return;
                field = -1;
            }
            var key = (value, field);
            if (!_marked.Add(key))
                return;
            _via[key] = call;
            _order.Add(key);
            _work.Push(key);
        }

        private void Propagate(Value value, int field, Use use)
        {
            var target = use.Target;
            int index = use.Index;
            var call = _via[(value, field)];
            switch (target)
            {
                case Method:
                    break;
                case BasicBlock block:
                    // The callers get the value back
                    if (block.TerminationKind == BlockTerminationKind.Return &&
                        rejectsReturnedAddresses &&
                        GetFieldType(value.Type, field) is PointerType)
                    {
                        // Metal and OpenCL C return arrays as copies, which a
                        // pointer to an element of read-only data cannot be
                        _returned.Add((value, call));
                    }
                    if (block.TerminationKind == BlockTerminationKind.Return &&
                        _returning.Add((block.Method, field)))
                    {
                        foreach (var caller in block.Method.Uses)
                        {
                            if (caller.Target is MethodCall result && caller.Index == 0)
                                Mark(result, field, null);
                        }
                    }
                    break;
                case GetArrayLength or GetViewLength or CompareValue or Load:
                    break;
                case Alloca:
                    break;
                case Store store:
                    // The stored value is loaded from the memory of the target
                    if (index == 1)
                        Taint(store, store.Target, field);
                    break;
                case AtomicValue atomic:
                    if (index != 0)
                        Taint(atomic, atomic.Target, field);
                    break;
                case LanguageEmitValue:
                    _escapes.Add((target, EscapeKind.Statement, call));
                    break;
                case PointerAsIntCast:
                    _escapes.Add((target, EscapeKind.Integer, call));
                    break;
                case MethodCall callSite:
                    if (index < 1)
                        break;
                    if (callSite.Target.HasImplementation &&
                        index - 1 < callSite.Target.NumParameters)
                    {
                        Mark(
                            callSite.Target.Parameters[index - 1],
                            field,
                            call ?? callSite);
                    }
                    else
                    {
                        // A method without implementation cannot be analyzed: it may
                        // write through the address (an out parameter) or keep it
                        if (!callSite.Target.HasImplementation)
                            _escapes.Add((target, EscapeKind.External, call));
                        if (HasPointers(callSite.Type))
                        {
                            // Methods without implementation may return it
                            Mark(callSite, -1, null);
                        }
                    }
                    break;
                case Predicate when index == 0:
                    break;
                case LoadArrayElementAddress or LoadElementAddress or
                    LoadFieldAddress or NewView or SubView or AlignTo when index != 0:
                    break;
                case GetField getField:
                    if (Contains(getField.FieldSpan, field))
                    {
                        Mark(
                            getField,
                            getField.FieldSpan.HasSpan
                                ? field - getField.FieldSpan.Index
                                : -1,
                            call);
                    }
                    break;
                case SetField setField when index == 0:
                    if (!Contains(setField.FieldSpan, field))
                        Mark(setField, field, call);
                    break;
                case SetField setField:
                    Mark(setField, setField.FieldSpan.Index + Math.Max(field, 0), call);
                    break;
                case StructureValue:
                    Mark(target, index, call);
                    break;
                case PhiValue or Predicate:
                    Mark(target, field, call);
                    break;
                default:
                    if (HasPointers(target.Type))
                        Mark(target, -1, call);
                    else if (target.Type is PrimitiveType primitive &&
                        primitive.BasicValueType != BasicValueType.Int1)
                    {
                        _escapes.Add((target, EscapeKind.Integer, call));
                    }
                    break;
            }
        }

        /// <summary>
        /// A marked value (a field of a marked structure) is stored to the memory of
        /// the given address: the values loaded from the same field of that memory
        /// are marked, and loads that read the address as another type through a
        /// reinterpreted address are escapes. The address of memory that the analysis
        /// cannot follow (see <see cref="AliasClasses.IsOpaqueMemory"/>) is an escape
        /// at the store. An imprecise address (<see cref="FieldOffsets.Merged"/>)
        /// matches every field, but never reads the address as another type, since it
        /// has the type of the field that it points to.
        /// </summary>
        private void Taint(Value site, Value address, int field)
        {
            if (aliases.IsOpaqueMemory(address))
            {
                _escapes.Add((site, EscapeKind.Memory, null));
                return;
            }
            int offset = aliases.GetOffset(address);
            int memoryField = offset >= 0 ? offset + Math.Max(field, 0) : offset;
            if (!_tainted.Add((aliases.GetClass(address), memoryField)))
                return;
            var readers = aliases.GetReaders(address);
            if (readers is null)
                return;
            foreach (var (reader, readerOffset) in readers)
            {
                int numFields = GetNumFields(reader.Type);
                for (int i = 0; i < numFields; ++i)
                {
                    if (readerOffset >= 0 &&
                        memoryField >= 0 &&
                        readerOffset + i != memoryField)
                    {
                        continue;
                    }
                    // Only a reinterpreted address can read an address as another type:
                    // the classes of memory join the objects of different types that
                    // helpers receive, so the equal offset of a known address does
                    // not make a value an address
                    bool reinterpreted = offset == FieldOffsets.Unknown ||
                        readerOffset == FieldOffsets.Unknown;
                    var fieldType = GetFieldType(reader.Type, i);
                    if (IsPointer(fieldType))
                    {
                        Mark(reader, reader.Type is StructureType ? i : -1, null);

                        // A view or an array has a second field once it is lowered,
                        // which holds the bits of the next field of the memory
                        if (reinterpreted && fieldType is not PointerType)
                            _escapes.Add((reader, EscapeKind.Reinterpreted, null));
                    }
                    else if (reinterpreted)
                    {
                        _escapes.Add((reader, EscapeKind.Reinterpreted, null));
                    }
                }
            }
        }

        /// <summary>
        /// Rejects the first store, atomic or write of a language statement through a
        /// value that may hold the table, and the first use that takes the address
        /// of the table out of the analysis.
        /// </summary>
        public void RejectStores()
        {
            Value? first = null;
            MethodCall? firstCall = null;
            var firstEscape = default(EscapeKind?);
            foreach (var key in _order)
            {
                foreach (var use in key.Value.Uses)
                {
                    bool writes = use.Target switch
                    {
                        Store => use.Index == 0,
                        AtomicValue => use.Index == 0,
                        _ => false,
                    };
                    if (writes &&
                        (first is null || use.Target.Id.CompareTo(first.Id) < 0))
                    {
                        first = use.Target;
                        firstCall = _via[key];
                        firstEscape = null;
                    }
                }
            }
            foreach (var (value, kind, call) in _escapes)
            {
                if (first is null || value.Id.CompareTo(first.Id) < 0)
                {
                    first = value;
                    firstCall = call;
                    firstEscape = kind;
                }
            }
            if (first is null)
            {
                // A returned reference is reported only if no store or other
                // escape explains the rejection better
                foreach (var (value, call) in _returned)
                {
                    if (first is null || value.Id.CompareTo(first.Id) < 0)
                    {
                        first = value;
                        firstCall = call;
                        firstEscape = EscapeKind.Returned;
                    }
                }
            }
            if (first is null)
                return;
            throw firstEscape is { } escape
                ? CreateEscapeException(first, escape)
                : CreateStoreException(first, firstCall);
        }

        /// <summary>
        /// Returns true if the values that may hold the table are only used to index
        /// and measure it, in this method and in the methods that receive it.
        /// </summary>
        public bool IsIndexedOnly()
        {
            bool indexedOnly = !_seedsEscape;
            foreach (var (value, _) in _order)
            {
                // Structures hold the table only after one of its addresses was
                // merged into them, which is a use of that address
                if (value.Type is StructureType)
                    continue;
                foreach (var use in value.Uses)
                {
                    switch (use.Target)
                    {
                        case GetArrayLength or GetViewLength or Method or Load:
                            break;
                        case LoadArrayElementAddress or LoadFieldAddress or
                            BaseAddressSpaceCast or LoadElementAddress
                            when use.Index == 0:
                            break;
                        case BasicBlock block when
                            block.TerminationKind == BlockTerminationKind.Return:
                            // The return types of methods have the types of local
                            // memory, so that a returned table is a read-only view
                            // only on the targets that pass tables to methods;
                            // the others return a copy
                            if (!passesTablesToMethods)
                            {
                                Reason ??= CopyReason.Method;
                                indexedOnly = false;
                            }
                            break;
                        case MethodCall call when use.Index > 0:
                            // Targets with pointer views of the table pass element
                            // addresses to the callee without a copy, the others
                            // keep the types of local memory
                            if (!call.Target.HasImplementation ||
                                use.Index - 1 >= call.Target.NumParameters ||
                                !passesTablesToMethods)
                            {
                                Reason ??= CopyReason.Method;
                                indexedOnly = false;
                            }
                            else if (value.Type is not ArrayType &&
                                !passesAddressesToMethods)
                            {
                                Reason ??= CopyReason.Escapes;
                                indexedOnly = false;
                            }
                            break;
                        default:
                            // Merged with other arrays, stored, converted, ...
                            Reason ??= CopyReason.Escapes;
                            indexedOnly = false;
                            break;
                    }
                }
            }
            return indexedOnly;
        }

        /// <summary>
        /// Creates the exception for a store to the table.
        /// </summary>
        private KernelCompilationException CreateStoreException(
            Value store,
            MethodCall? callSite) =>
            new(
                KernelDiagnostic.UnsupportedConstructId,
                callSite is null
                    ? string.Format(
                        ErrorMessages.NotSupportedStoreToStaticArray,
                        table.TableData!.Name)
                    : string.Format(
                        ErrorMessages.NotSupportedStoreToStaticArrayInCallee,
                        table.TableData!.Name,
                        callSite.Target.Name,
                        callSite.Location.IsKnown
                            ? callSite.Location.ToString()
                            : "an unknown location"),
                store.Location);

        /// <summary>
        /// Creates the exception for an address of the table that leaves the analysis.
        /// </summary>
        private KernelCompilationException CreateEscapeException(
            Value value,
            EscapeKind kind) =>
            new(
                KernelDiagnostic.UnsupportedConstructId,
                string.Format(
                    kind == EscapeKind.Returned
                        ? ErrorMessages.NotSupportedStaticArrayReturnedAddress
                        : ErrorMessages.NotSupportedStaticArrayAddressEscape,
                    table.TableData!.Name,
                    kind switch
                    {
                        EscapeKind.Integer =>
                            ErrorMessages.StaticArrayEscapeReasonInteger,
                        EscapeKind.Statement =>
                            ErrorMessages.StaticArrayEscapeReasonStatement,
                        EscapeKind.External =>
                            ErrorMessages.StaticArrayEscapeReasonExternal,
                        EscapeKind.Memory =>
                            ErrorMessages.StaticArrayEscapeReasonMemory,
                        EscapeKind.Returned => string.Empty,
                        _ => ErrorMessages.StaticArrayEscapeReasonReinterpreted,
                    }),
                value.Location);
    }
}

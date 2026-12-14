## General Information

Kernels are `static` functions that can work on value types and can invoke other functions that work on value types.
`class` (reference) types are currently **not supported** in the scope of kernels.
Note that exception handling and boxing are also **not supported** and will be rejected by the ILGPU compiler.
`Int128`, `UInt128` and `decimal` values can only be stored and copied in kernels: arithmetic, comparisons and
conversions with them are rejected by the ILGPU compiler.
Throwing an exception is fine in a branch that is removed at compile time, as described in
[Type-Specialized Generic Code](#type-specialized-generic-code).
Overflow checks are not supported either: `checked` operations compute like unchecked ones and never throw an
`OverflowException`, on every accelerator including the CPU.
A checked integer conversion that overflows wraps around like the unchecked C# cast, such as `checked((byte)x)`, which
yields 44 for `x = 300`, and checked additions, subtractions and multiplications compute like unchecked ones.
A conversion of a floating-point value outside of the range of the integer type saturates, as without `checked`.
A kernel that uses checked arithmetic or conversions builds with warning `ILGPU1220` at its first checked operation, or
at the call of a method of the .NET libraries that uses them, such as `int.CreateChecked`.
The checks that C# inserts in unchecked code, such as the conversions of `long` array indices, cause no warning.
Likewise, an explicit `checked((nint)x)` that is used directly as an element index or as the length of an allocation
is not reported, as the C# compiler emits the same instruction for the implicit conversions of indices and lengths.
Methods that call themselves, directly or through other methods, are compiled as recursive functions instead of being
inlined, and the build reports each of them with warning `ILGPU1210`.
Every recursive call uses stack memory of its thread, so keep the depth of the recursion small.
The CPU, Cuda and ROCm backends run recursive calls; the Metal and OpenCL backends reject them with error `ILGPU1211`,
unless optimization removes the calls.
A kernel must not call itself, directly or through other methods; every backend rejects this with error `ILGPU1212`.
Move the code that calls itself into a helper method that the kernel calls.
Two kinds of recursion are removed at compile time and run on every backend:
- A static method that calls itself in tail position, returning the result of the call right away (as in
  `Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b)`), compiles to a loop. This requires that its parameters and its
  result are value types other than pointers and ref structs (no `ref` parameters, pointers, delegates or classes),
  that it declares no delegate variables, handles no exceptions and allocates no arrays or `stackalloc` memory. A
  method that takes the address of one of its variables or parameters stays recursive if it converts a value to a
  pointer or `nint`, calls a method returning one, passes an address to a method that converts one (directly or through
  the methods it calls), or has an `nint`, `nuint` or pointer-holding structure parameter, as its next call could then
  read the variable of the calling one.
- A call with constant arguments, such as `Factorial(5)`, is evaluated at compile time if the called method calls other
  methods and accesses no memory, and if its evaluation nests at most 256 calls and executes at most 100,000 IL
  instructions.
Kernels and the functions they call must also be able to return: a function in which every path loops forever, such as
a `while (true)` loop without a `return` or `break`, is rejected with the error "'X' never returns".
Such a kernel could only be stopped by resetting the device.
Loops like `while (true)` that are left through a `return` or `break` are supported.

Assertions (`Debug.Assert`, `Debug.Fail` and `Trace.Assert`) are not checked in kernels on any backend, including the
CPU accelerator: a failing assertion neither stops the kernel nor reports an error.
When kernels are compiled with assertions enabled (the `--debug` or `--assertions` option of `ilgpuc`), the build
reports each kernel whose code contains assertions with warning `ILGPU1221`, once per kernel and at one of its
assertions; the index checks of ILGPU's own views are not reported.
Check the results of a kernel on the host instead.
The checks that an index size, a view length or a stride fits into 32 bits (`AssertIntIndex` and
`AssertIntIndexRange`) throw an `OverflowException` when they run on the host; in kernels they are such assertions.

Arrays created in kernels, such as `new int[4]`, can be `null` (e.g. `c ? new int[4] : null` or `a ?? b`) and can be
tested for `null` like in .NET.
Arrays are compared by their buffers, and every allocation site has a single buffer per thread, which every iteration of
a loop reuses.
A loop that uses the array of an iteration after its allocation has run again, such as an array kept in a variable, a
structure or memory for the next iteration, or compared with the array of a later iteration, is rejected with error
`ILGPU1200` at the allocation, also for the arrays that a helper method called in the loop returns or stores.
Arrays used in their iteration and the array of the last iteration used after the loop are supported, also when a
helper method returns them through an `out` parameter.
Arrays allocated in a loop with a size that is only known at runtime or with more than 1024 elements are reused without
being cleared, and the build does not diagnose it.
Kernels do not clear the arrays they allocate outside of loops, so the build cannot see where such an array is
allocated: it assumes that the allocation can run anywhere in the blocks that dominate all uses of the array, up to its
first use, which includes the loop header if only the loop uses the array.
An array that a kernel allocates before a loop and passes between iterations, such as the second array of a double
buffer that only the loop references through a select, is therefore rejected like an array allocated in the loop.
Using the array before the loop, for example by initializing an element there, makes the build accept it.
Every inlined copy of a helper method has buffers of its own, so a helper method that is inlined returns a new array
from every call.
A helper method that is not inlined, such as one marked with `[MethodImpl(MethodImplOptions.NoInlining)]`, uses the same
buffers in every call: it is rejected with error `ILGPU1200` at the allocation if it returns or stores an array that it
allocates and can be called more than once per thread, or if it calls itself, directly or through other methods, and
passes such an array to the call or accesses it after the call.
`Array.Empty<T>()` returns the same array for the same `T` and different arrays for different types, also for `int` and
`uint`, as in .NET.
Unlike in .NET, the `Length` of a `null` array is 0, and accessing an element of a `null` array is undefined behavior on
GPUs (the CPU accelerator throws a `NullReferenceException`).
Element access of an array that is statically `null`, such as `((int[])null)[0]`, is not diagnosed.
Accesses to the elements of arrays created in kernels are not bounds-checked: accessing an element outside of an array
is undefined behavior on every accelerator.

Jagged arrays, such as `int[][]`, are not supported: loading or storing one of their elements, which C# does with an
instruction typed as `object`, is rejected with error `ILGPU1200`. Use a single array indexed by `row * columns + column`
or an `ArrayView2D` instead. The rejection does not cover every use of an array of arrays: the lengths of jagged
arrays, and rows that generic helpers or element references load and store (such as `Get<int[]>(rows, 0)`), build where
optimization removes the array of arrays, and are not guaranteed to work otherwise.

Integer arithmetic in kernels wraps around on overflow, like unchecked arithmetic in .NET, on the CPU accelerator and,
on GPUs, with `--signed-overflow Wrap`: for example, `int.MaxValue + 1` is `int.MinValue`.
With the default `--signed-overflow Fast`, signed overflow is undefined on GPUs (see
[Integer Overflow](04_Math-Functions.md#integer-overflow)).
Conversions of floating-point values to integers saturate as in .NET (on x64 and Arm64 since .NET 9): `NaN` converts to
0, and values beyond the range of the integer type convert to its minimum or maximum value, such as `(int)1e20f`, which
is `int.MaxValue`.
These conversions saturate in every `--signed-overflow` mode, whereas the signed overflow modes only affect integer
arithmetic.
On Metal, ROCm and OpenCL, the fast math modes assume that there are no NaNs, so the conversion of `NaN` to 0 is only
guaranteed without fast math there (see [Fast Math](04_Math-Functions.md#fast-math)); the CPU and CUDA keep it in every
math mode.
Conversions to `sbyte`, `byte`, `short`, `ushort` and `char` convert to `int` first and keep the low bits of the
result, so `(short)70000.5f` is 4464.
Dividing the minimum value of `int` or `long` by -1 throws an `OverflowException` in .NET, and the CPU accelerator
throws the exception; on GPUs, the quotient is the minimum value and the remainder is 0 with `--signed-overflow Wrap`,
and the result is undefined otherwise.
Dividing an integer by zero gives values that differ between GPUs (the CPU accelerator throws a
`DivideByZeroException`).

The type of the first parameter must always be a supported index type in the case of implicitly grouped kernels (see
below).
In the case of explicitly grouped kernels, the first parameter is manually defined by the programmer (see below)
All other parameters are always uniform constants that are passed from the CPU to the GPU via constant memory (in the
parameter address space).
All parameter types must be value types and must not be passed by reference (e.g. via `out` or `ref` keywords in C#).
Parameters passed by reference (`ref`, `out`, `in` or `ref readonly`) are reported at build time (`ILGPU1103`), as
parameters of a kernel method called by a launch lambda.
Nullable value types such as `int?` and structs with nullable fields are passed like other values on Cuda, ROCm, Metal
and OpenCL, as parameters, captured variables and through the type arguments of a generic method that launches the
kernel (`Run<int?>(...)` launching a kernel with a `T` parameter); the CPU accelerator, whose launcher cannot access the
fields of `Nullable<T>`, reports them with `ILGPU1200`: pass the value and a separate `bool` flag instead.
Delegates and structs with delegate fields (see below), and classes, strings, arrays and buffers captured by an inline
kernel, are reported in the same way when only the type arguments of a generic launching method make them kernel
arguments, for example `Run<Func<int, int>>(...)`; the error names the type arguments.
Classes (also sealed classes), strings, arrays and interfaces passed to a kernel method by a launch lambda, and structs
with fields of such types (also in nested structs) passed to a kernel method or captured by an inline kernel, are
reported at the argument or the capture (`ILGPU1103`), also through the type arguments of a generic launching method;
pass a view or the value fields instead. Kernel code that creates, boxes or declares objects of class types the
compiler does not support is reported with `ILGPU1200` at its location, naming the method.

Structures are laid out like the .NET runtime lays out sequential structures, with every field at its natural
alignment and the size of every structure rounded up to its alignment.
The `Pack` and `Size` fields of a `StructLayout` attribute are therefore only supported if they leave this layout
unchanged: a `Pack` that moves no field and does not change the size of the structure, for example a `Pack` that is not
smaller than the alignment of any field, such as `[StructLayout(LayoutKind.Sequential, Pack = 8)]` on a structure of an
`int` and a `float`, and a `Size` that is either not larger than the natural size of the structure or a multiple of its
alignment. A smaller `Pack` is rejected when it moves a field or changes the size, also inside an outer structure.
A structure whose layout the runtime changes in another way, such as `[StructLayout(LayoutKind.Sequential, Pack = 1)]`
on a structure of a `byte` and an `int`, or a `Size` that is larger than the natural size and not a multiple of the
alignment, is rejected with error `ILGPU1200`, also if it is nested in another structure, as the offsets of its fields
would differ between the host and the kernel.
The CPU accelerator passes structure parameters to its kernels field by field, so a structure parameter whose fields the
launcher cannot read is rejected there with error `ILGPU1200` at the parameter, while the GPU backends accept it: a
structure with private fields (the fields of other assemblies must be public, and those of the assembly of the kernel
at least internal; properties are read through their getters), a structure with fields that have no name in the source,
such as the parameters of primary constructors, and nested structures with fixed buffers, inline arrays or `Int128`,
`UInt128` and `decimal` fields.
Structures that hold views are rejected for this reason on every backend.

Memory allocation is performed via so called `memory buffers`, which are classes that are allocated and disposed on the
CPU.
Since they cannot be passed directly to kernels, you can pass `views` (`Span<T>` like data structures) to these buffers
by value as kernel arguments.
Indexing a `Span<T>` or `ReadOnlySpan<T>` in a kernel, such as the spans that C# uses to index inline arrays with
non-constant indices, does not check the index, like indexing an `ArrayView` or an array: an index outside of the span
is undefined behavior instead of throwing an `IndexOutOfRangeException`.

Note that you must not pass pointers to non-accessible memory regions since these are also passed by value and cannot be
marshalled automatically by ILGPU when launching kernels.

Arrays created in kernels, such as `new int[4]`, can be pinned with `fixed` statements, such as
`fixed (int* p = array)`; the pointer of an empty array is `null`, as in .NET.
Leaving such a `fixed` statement through `break`, `continue` or `goto` is not supported.

The first thread-private object of a kernel can be placed at address 0, where an array created in the kernel or the
address of a local would compare equal to `null`.
This happens on Cuda, where nvcc infers the local address space of a pointer to the first thread-local object, on
some Metal devices, such as the Apple Paravirtual device of macOS virtual machines, and, as a precaution, on OpenCL,
where private memory can start at 0.
Cuda, ROCm, OpenCL and Metal kernels therefore start such arrays and locals one element into a longer array by default.
To save this element, turn it off with `--metal-null-safe-locals false`.
Despite its name, the option applies to all four backends, and turning it off can make a comparison of such an array or
local with `null` true on any of them, for instance on Cuda.
For example, in the project file:

```xml
<PropertyGroup>
  <ILGPUCompilationOptions>--metal-null-safe-locals false</ILGPUCompilationOptions>
</PropertyGroup>
```

or with `EnableMetalNullSafeLocals = false` in the `CompilationProperties` passed to the compiler.
The Metal runtime then writes a warning to `System.Diagnostics.Trace` when it loads such a kernel on the Apple
Paravirtual device; the other backends do not warn.

Known issue on Metal: Apple's GPU compiler fails to create the pipeline of some valid kernels, such as kernels storing
many constants into a local array, from a large array initializer (`int[] table = [...]`) or a run of stores at constant
indices.
The failure depends on the version of macOS and on the exact constants, not on a size; it has been seen from 132 stores.
When the device reports such an error ("AGXMetalG16X ... Internal compiler error"), the Metal runtime compiles the
kernel once more from its embedded source with `[[clang::optnone]]` on its kernel function, and writes a message to
`System.Diagnostics.Trace`.
After an internal compiler error, later loads of the kernel in the same process, also on other accelerators, compile it
without optimizations right away, and fall back to the optimized kernel if that fails.
A crash of the compiler service (`XPC_ERROR_CONNECTION_INTERRUPTED`), which can also come from memory pressure, is first
retried with optimizations, and it does not affect later loads.
Kernels built without native compilation always embed their source.
Kernels compiled to a binary (`ILGPUCompile`, or `--compile` of `ilgpuc`) embed it only with the opt-in
`<ILGPUEmbedSource>true</ILGPUEmbedSource>` (`--embed-source`), which applies to all backends with binaries; without it,
ILGPU reports that the kernel is not loaded, and the error written to the trace names the opt-in.
A kernel compiled again runs without the optimizations of the GPU compiler, about 60% slower in the measured cases.
To keep the optimized kernel, fill large tables in a loop, or pass them to the kernel in an `ArrayView`.

Kernel code can convert pointers to integers and native integers (`nint`, `nuint`, `IntPtr` or `UIntPtr`), such as
`(long)p` or `(nint)Unsafe.AsPointer(ref view[i])`, for example to test the alignment of an address with
`((nint)p & 15) == 0` or to compute the distance between two addresses.
Integers can be converted to pointers, for example to access memory through an address passed by the host.
On Cuda, ROCm and the CPU, pointers are generic, so such a pointer can refer to any memory.
Metal and OpenCL have no generic pointers: there, integers converted to pointers refer to global memory.
An address converted to an integer and directly back to a pointer, such as `*(int*)(long)&value`, keeps the memory it
points to, also through fields of structures and parameters of helper methods.
Other integers that hold the address of shared or local memory and are converted back to pointers used as addresses are
rejected with error `ILGPU1215`, such as a native integer selected from two local addresses and aligned with
`& ~(nint)3`, or a local address moved in a loop.
The integer is traced through arithmetic, conditionals, loops, fields of structures and calls of helper methods, also
through native integers moved by such an address, such as `offset + (nint)(long)&value`.
An integer computed from such an address counts as holding it, so the address of a view element `p` moved by the
distance of two local addresses as an integer, such as `(int*)((long)p + ((long)&b - (long)&a))`, is rejected as well;
move the pointer instead, such as `(int*)((byte*)p + ((byte*)&b - (byte*)&a))`.
Native integers that are never used as addresses, such as the distance of two local addresses, are not rejected, also
in fields of structures.
Integers loaded from memory, such as integers read from a view, from shared memory or from a local array, are assumed to
hold global addresses and are not checked.
On Metal, the addresses of local and shared memory are 32-bit values: converted to integers, their upper 32 bits are
zero.

Pointers can be compared with each other, for example to move a pointer up to an end pointer with
`for (int* p = first; p < end; ++p)`, and stored in structure fields and in pointer locals.
On Metal and OpenCL, comparing pointers into different address spaces, such as the address of a local variable with the
address of a view element, is rejected with error `ILGPU1216`.
The comparison of addresses that were converted to integers first, such as `(nint)&local == (nint)&element`, is not
diagnosed.
Pointers to shared or local memory stored in the elements of local arrays are rejected there as well, since the
elements hold pointers to global memory.
The same holds for pointers stored through element addresses relative to a structure field, such as `f[-1] = &value`
with `int** f = &pair.B` for a structure with two pointer fields `A` and `B`.
It also holds for structures and pointer locals whose address is passed to a helper method that is not inlined, such
as `Add(ref holder)` for a `Holder` structure with a pointer field, `Increment(&p)` for an `int* p` or a recursive
helper that passes `ref holder` on: a pointer to shared or local memory stored in them is rejected on Metal and
OpenCL. Pass the structure or the pointer by value instead, or let the helper be inlined.
A structure field or pointer local that points to local memory on one loop iteration and to global memory on another
is rejected there as well, and so is, at `O0`, a structure local that points to local memory in a loop and is given a
pointer to global memory after it.

## Lambdas and Delegates

Kernel code can use delegates (e.g. `Func<int, int>`) whose target is known at compile time.
This covers lambda expressions (capturing or not) and static methods that are invoked in kernel code, as well as
lambdas and static method groups passed directly to a method called by the kernel.
The compiler creates a copy of the called method for each distinct delegate target, also when that method passes the
delegate on to further methods:

```c#
static int Apply(Func<int, int> f, int x) => f(x);

static void MyKernel(Index1D index, ArrayView<int> data, int k)
{
    data[index] = Apply(x => x * 3, index) + Apply(x => x + k, index);
}
```

Launch lambdas can pass lambdas to kernel methods taking a delegate in the same way, as in
`stream.Launch(view.IntExtent, index => UnaryOpKernel(index, view, x => -x))`.

The kernel passed to a launch must be a lambda expression or a method group.
Anonymous methods (`delegate (Index1D i) { ... }`), delegate variables and conditional expressions selecting a kernel
are reported at build time (`ILGPU1113`); write the kernel as a lambda expression, or launch each kernel in a branch
of its own.
A launch lambda that calls a kernel with arguments that cannot be bound to the kernel's parameters, such as the
individual elements of a `params` array, is reported at the call of the kernel (`ILGPU1114`); pass an array instead.
Launches must be direct calls on a stream expression, such as `stream.Launch(...)`.
Conditional access (`stream?.Launch(...)`) and launch methods used as delegates cannot be compiled and are reported
at build time (`ILGPU1112`).
Launches that are not compiled at all, for example when called through reflection, throw a
`KernelNotCompiledException` (a `NotSupportedException`) at runtime.

Delegates selected at runtime, such as `flag ? f : g` or a delegate variable reassigned in a loop, dispatch on the
selected target when they are invoked or passed to a method.
Delegates that cannot be traced back to lambdas or static methods in kernel code, such as delegates returned from
methods, are rejected by the compiler.

The compiler rejects all other uses of delegates in kernel code, and the other kernel code listed below, at build time,
with an error at the offending source line in the form `File.cs(line,column): error ILGPU12xx: message`:

| Diagnostic | Rejected kernel code |
|---|---|
| `ILGPU1200` | Other constructs kernels do not support. Examples are `Expression<Func<...>>` or `object`, and `DynamicInvoke`, whose argument array is an `object[]`. Static arrays that cannot be read at compile time (a load from a mutable static array without `--arrays InlineMutableStaticArrays`, a `null` array, a jagged static array and an array with too many elements) are rejected as well. Lock statements and calls of `Monitor` and `Lock` are rejected as well, also in code that never runs, such as a branch that no thread takes. Expressions nested too deeply, and blocks that are too long, for the stack of the compiling thread, such as unrolled chains of thousands of operations or hundreds of consecutive warp collectives, are rejected as well. So are arrays that the calls of a helper method that is not inlined or the iterations of a loop would share (see [General Information](#general-information)), static arrays of more than 16 KiB that a GPU target would have to copy for every thread, and stores to static arrays and addresses of them that the compiler cannot follow (see the static arrays above). Structures whose `StructLayout` `Pack` or `Size` changes the natural layout of their fields are rejected too (see [General Information](#general-information)). |
| `ILGPU1201` | Null tests and comparisons of delegates (`f?.Invoke(x)`, `f != null`, `f == null`, `f == g`, `Equals`), casts and type tests to delegate types, and delegate members other than `Invoke`, such as `+=`/`Delegate.Combine`, `Method` or `Target` |
| `ILGPU1202` | Invoking a delegate, or passing it to a method, that cannot be traced to a lambda or a static method in kernel code, such as a delegate returned from a method |
| `ILGPU1203` | Delegate variables passed as `ref`, `out` or `in` arguments, or used through a reference |
| `ILGPU1204` | Lambdas and local functions capturing views or pointers of shared or local memory, also when the view is a parameter of the capturing method |
| `ILGPU1205` | Delegates stored in fields of closures (a lambda capturing a delegate, or a capturing lambda creating another lambda), structures or tuples, and arrays of delegates |
| `ILGPU1206` | Delegates loaded from static fields, including `static readonly` fields and static arrays or `ImmutableArray`s of delegates |
| `ILGPU1207` | Delegates created from instance methods of structs, such as `Func<int, int> f = value.Add` |
| `ILGPU1208` | Lambdas and local functions whose closure is allocated inside a loop, such as a lambda capturing a variable declared in the loop body |
| `ILGPU1209` | Methods taking delegates that call themselves, directly or through the delegates passed to them |
| `ILGPU1211` | Methods that call themselves, directly or through other methods, on the Metal and OpenCL backends |
| `ILGPU1212` | Kernels that call themselves, directly or through other methods |
| `ILGPU1213` | Calls of methods whose type arguments are nested more than 32 levels deep or hold more than 4096 fields in generic structures, such as a generic method `F<T>` calling `F<Wrap<T>>` or `F<Pair<T>>`, which would create new instantiations without end |
| `ILGPU1214` | Views, pointers and structures or arrays containing them loaded from static fields, including `static readonly` fields, whose values are read at compile time and do not refer to device memory; pass the view as a kernel parameter or capture it instead. Static fields of strings, classes and interfaces are rejected the same way. So are static arrays and immutable arrays of strings, class instances or arrays, such as a `static readonly string[]` or a `static readonly ImmutableArray<string>`, also if only their length is read. Structures in static fields that hold arrays, immutable arrays, strings or class instances, such as `struct H { public int V; public int[] A; }`, are rejected too, even if they hold null; pass the data in an `ArrayView` instead. A helper method that loads such a field is only an error if a call to it remains after optimization, such as a call on a path that constant arguments rule out |
| `ILGPU1215` | On Metal and OpenCL, integers holding the address of shared or local memory converted to pointers that are used as addresses, also after loops, conditionals, fields of structures or calls of helper methods that pass them on or return them, such as `*(int*)(address & ~(nint)3)` with `nint address = c ? (nint)&x : (nint)&y` |
| `ILGPU1216` | On Metal and OpenCL, comparisons of pointers into different address spaces, such as `&value == element` with the address of a local variable and the address of a view element; comparisons of addresses converted to integers are not diagnosed |
| `ILGPU1217` | Shared memory per thread or per warp of the group (`Group.GetSharedMemoryPerThread`, `Group.GetSharedMemoryPerWarp`, and the per-thread buffers of `Group.RadixSort` and the sorts of warps, which grow with the size of the sorted element) whose size for the largest group of 1024 threads exceeds the static shared memory of the target (48 KB on Cuda, 32 KB on Metal, 64 KB on ROCm), or whose number of elements exceeds `int.MaxValue`, such as `Group.GetSharedMemoryPerThread<long>(8)` on Cuda; also all static shared memory of a kernel together, the fixed allocations and the buffers of collectives included, above the same limit; allocate fewer or smaller elements per thread |
| `ILGPU1218` | Kernels whose parameters exceed the parameter limit of the backend, counting the hidden launch values (see [Launch Extents](#launch-extents)): more than 31 buffers on Metal, more than 32,764 bytes on CUDA. The error is reported at the launch site |
| `ILGPU1221` | Warning, not an error: a kernel whose code contains assertions (`Debug.Assert`, `Debug.Fail`, `Trace.Assert`) when kernels are compiled with assertions enabled; assertions are not checked in kernels, so check the results of the kernel on the host instead |
| `ILGPU1222` | On Metal and OpenCL, pointers and references that can point into several address spaces, or into shared or local memory while they are passed to or returned from a helper method or stored to memory, such as a reference selected from shared and global memory |

Invoking a delegate variable that is still `null` on some path, without a null test, is undefined behavior in kernels.
To call an optional operation, pass a separate flag instead of testing the delegate for null.

A launch lambda can also capture a delegate parameter of the method that launches the kernel:

```c#
static class Host
{
    public static void UnaryOp(AcceleratorStream stream, ArrayView<int> view, Func<int, int> op)
    {
        stream.Launch(view.IntExtent, index => UnaryOpKernel(index, view, op));
    }
}

Host.UnaryOp(stream, view, v => -v);
Host.UnaryOp(stream, view, v => ~v);
Host.UnaryOp(stream, view, MyOps.Square);
```

The compiler traces all calls of the launching method in the project and compiles one kernel for each lambda
expression, anonymous method and static method passed to it, also when a calling method forwards a delegate parameter
of its own.
At runtime, the launch selects the kernel compiled for the target of the delegate it receives.
The passed lambdas must not capture variables (`ILGPU1107`); pass the values as separate arguments of the launching
method instead.
Arguments that cannot be traced to a lambda or a static method, such as delegates returned from methods, multicast
delegates combined with `+` or `Delegate.Combine`, instance methods or a launching method used as a delegate itself,
are reported at build time (`ILGPU1108`), as well as a
captured delegate parameter of a launching method that no call passes a lambda or a static method to (`ILGPU1109`).
Lambdas declared in generic methods or types, and method groups that depend on type parameters, cannot be bound to a
kernel and are reported at build time (`ILGPU1104`).
The same holds for a launch lambda in a generic method or type that captures a delegate parameter: launch lambdas in
generic code are compiled for each instantiation, but the delegates passed to them are not traced per instantiation.
Launching methods, and methods forwarding a delegate parameter to them, must be called directly: methods that are
virtual, abstract or overrides, or that implement an interface member, can be called through a base type or an
interface, where the passed delegates cannot be traced, and are reported at build time (`ILGPU1110`).
Delegates passed by callers the compiler cannot see cannot be traced either.
In library projects, launching methods that other assemblies can call (public methods of public types, protected
methods of public types that other assemblies can derive from, or any non-private method when the assembly declares
`InternalsVisibleTo`), and methods forwarding delegates to them, are therefore reported at build time (`ILGPU1111`):
make them internal or private.
Other assemblies do not call executables (an `OutputType` of `Exe` or `WinExe`), so their launching methods can be
public.
Delegates passed through reflection throw a `NotSupportedException` at the launch.
Other delegates captured by a launch lambda, such as delegate variables of the launching method or structs holding
delegate fields (also in nested structs), cannot be passed from the CPU to a kernel and are reported at build time
(`ILGPU1103`), as are such structs passed to a kernel method by a launch lambda.
Use a generic struct implementing an interface instead:

```c#
interface IUnaryOp { int Apply(int x); }

readonly struct Negate : IUnaryOp { public int Apply(int x) => -x; }

static int Apply<TOp>(TOp op, int x) where TOp : struct, IUnaryOp => op.Apply(x);

static void NegateKernel(Index1D index, ArrayView<int> data, Negate op) =>
    data[index] = Apply(op, data[index]);
```

## Static Fields and Lookup Tables

Kernels can read `static readonly` fields: their values are taken at compile time and become constants. Lookup tables
work the same way with `ImmutableArray<T>`:

```csharp
static readonly ImmutableArray<int> Primes = [2, 3, 5, 7];

static void Kernel(Index1D index, ArrayView<int> output) =>
    output[index] = Primes[index];
```

The elements of a plain array can change while the program runs, so reading a static `T[]` (or a multidimensional
array) is an error by default. Compiling with `--arrays InlineMutableStaticArrays` (for example
`<ILGPUCompilationOptions>--arrays InlineMutableStaticArrays</ILGPUCompilationOptions>`) uses the contents the array has
at compile time instead.

The contents of a static array or `ImmutableArray` are emitted once per kernel as read-only data of the target, instead
of being copied by every thread: the kernel indexes the table directly, and `Length` and `GetLength` are compile-time
constants. The element type can be a primitive type, an enum or a structure of them, and the table can have any number
of dimensions and elements. A table that kernels only index and measure is placed as follows:

| Target | Where the table lives |
| --- | --- |
| CPU | A `static readonly` array of the generated kernel class |
| Cuda, ROCm | `__constant__` memory, as long as all tables of the kernel fit into its 64 KiB (smallest tables first); the remaining tables are `__device__` arrays in global memory |
| OpenCL | `constant` memory, as long as all tables fit into the 64 KiB that OpenCL guarantees; the remaining tables are `global` arrays at program scope. These need OpenCL C 2.x, which ILGPU requires of OpenCL devices; for kernels compiled for OpenCL C 1.x or 3.0 (where program-scope globals are optional), the remaining tables are initialized copies in the memory of every thread |
| Metal | The `constant` address space, which has no size limit that the compiler enforces |

Arrays of `Half` need a conversion call to initialize on OpenCL, which cannot initialize read-only data, so OpenCL
creates the table in local memory of every thread, as for the next case. Cuda and ROCm hold the bit patterns of the
values as 16-bit integers and view them as `Half` values. Tables of structures with `Half` fields cannot do this on
Cuda, ROCm and OpenCL and follow the next case.

A table can also be passed to methods that the compiler does not inline, which stays read-only data on the CPU, Cuda and
ROCm as long as the compiler can prove that these methods, and all methods they pass the table to, only read it, also
through the arrays and references that they return. The CPU passes the table as it is. The generic pointers of Cuda and
ROCm accept pointers into constant and global memory, so these targets pass a view of the read-only data that has the
type of the arrays that the method takes, and the address of an element to a `ref` or `in` parameter: the table is not
copied, however large it is. Metal and OpenCL type every pointer with its address space, so a method cannot take a
table there. These targets, and tables with other uses on every target, such as merging two arrays in a conditional,
passing the address of an element to a method on the CPU, Metal and OpenCL, or storing the array, follow the type of
local arrays (a method without implementation does not take a table: an address of one that is passed to it is an
error, see below). Every thread then holds a copy of the table in local memory that is initialized from the read-only
data. Every GPU target (Cuda, ROCm, Metal and OpenCL) rejects a copy of more than
16 KiB (16,384 bytes) per table with error `ILGPU1200` at the use of the table. The message names the reason: a method
that is not inlined, a merged or escaping array, half values, or a table over the constant memory on OpenCL C versions
without program-scope arrays in global memory. The CPU does not limit its copies: the copies of a table of up to 16 KiB
live on the stack of the thread, and the copies of larger tables, which the lanes of the CPU would not fit on the stack,
live in a buffer on the heap that the thread reuses. Index large tables directly, or pass
the data to the kernel in an `ArrayView`.
A method that returns a table or a reference to one of its elements follows the same rules: Cuda and ROCm return a view of the
read-only data, whereas Metal and OpenCL return a copy, which cannot be expressed for a reference to an element: a method
that returns a reference to an element of a static array is rejected there with error `ILGPU1200`, at the returned
reference.

Kernels must not write to static arrays, since all threads share the table. The compiler decides this with a
whole-program, flow-insensitive and field-sensitive may-point-to analysis over all methods that the kernel reaches. It
marks every value that may hold the table: the arrays that load the field, the addresses of their elements, and views
and pointers of them. Marks follow calls in both directions (the arguments to the parameters of the callee, and the
returned values to the results of every call of the method, also if the method loads the table itself), returns, `out`
and `ref` parameters, address-taken variables, merges of arrays in conditionals and loops, and casts to pointers and
address spaces. Structures, tuples and closures are followed field by field: a structure that holds a table and the
output `ArrayView` of the kernel marks the field of the table only, so writing the view is not a store to the table.
The same holds in memory: a value that a kernel loads from a field of memory that a marked value was stored to is
marked, and the other fields of that memory are not. A store, an atomic operation (`Interlocked.Add(ref Table[0], 1)`)
or another write through a marked value is a compile error (`ILGPU1200`) at the store, on every target, also through a
`ref` or a pointer to an element, in methods that are not inlined (the message names the call of the kernel that passes
the table), in recursive methods, through a merged array (`var values = c ? Table : new int[3]; values[0] = 1;`) and
through the table field of a structure, tuple or closure. Reads of elements and of their fields are unaffected.

An address that leaves these edges cannot be followed, so using it in one of the following ways is a compile error
(`ILGPU1200`) at the use, also if the kernel only reads through it afterwards:
- converting the address of a table, or of an element, to an integer or to another value that is not a pointer
  (`(long)p`, `(nint)p`, a `double` or `BitConverter` round trip, the difference `p - q` of two pointers, or an integer
  field of a structure);
- passing it to inline assembly (`CudaAsm`) or to a method without implementation (an external method such as
  `CudaLibDevice.Frexp(x, out Table[1])`), which may write through it or keep it;
- storing it to memory that the compiler cannot follow: memory that the views of the kernel parameters may alias, since
  the host can pass views of one buffer, and memory that inline assembly or a method without implementation can read
  (`a[i] = new PtrBox { P = p }` with a view `a`, or a structure of a local whose address is passed to `CudaAsm`). The
  classes of memory are not field-sensitive for values, so a local array or structure that one structure, tuple or
  closure holds together with a view of a kernel parameter counts as memory of the parameters (a known false
  rejection, for example `new Env { B = &localBox, Out = view }`: pass the view separately);
- reading it from memory as a value that is not a pointer through a reinterpreted address, that is an address made by
  a cast to a type with other kinds of fields (`Unsafe.As<int[], long>(ref array)`, `Unsafe.As<PP, VV>`, a view cast,
  an array of another rank such as `int[]` and `int[,]`),
  by pointer arithmetic that leaves the field that the address points to (`Unsafe.Add(ref outer.Inner, 1)`), by
  converting an integer to a pointer, or an address that a kernel loads from memory or that a method without
  implementation returns.

The message names the reason. With this, every address of a table is either followed or an error. Comparing an address
with another address (`p == q`, `p == null`) is allowed and yields a `bool` only: what a kernel could infer about the
address from many comparisons is not followed. An imprecise address is never an error by itself: two addresses of
different fields that meet in a conditional, a `ref` helper parameter or a result (`Inc(ref counter.Count);
Inc(ref local);`, `ref int r = ref (c ? ref a.X : ref a.Y);`) have the type of the field that they point to, so a kernel
that never uses the address of the table compiles even if the structure holds one.

The analysis is conservative, so it rejects some valid kernels. A variable or a helper parameter that ever holds a table
counts as the table everywhere, and so does an element of an array of structures (all elements share their fields);
only the other fields of a structure stay unmarked. A store to a local array is reported if the array is read from an
address-taken variable that also held a table (`GetOut(Table, out var a); a = new int[3]; a[0] = 1;`, or a `ref` swap
of a table and a local array), if it is passed to an `out` or `ref` helper that a kernel also calls with a table, if it
is the result of a helper that is also called with a table (`Identity(local)[0] = 1` next to `Identity(Table)[1]`), or
if it is the element of an array of structures next to an element that holds a table. A reference or pointer that a
kernel loads from memory, or that a method without implementation returns, may point to any field, as may an address
made by pointer arithmetic on the field of a structure or by a cast to a type with other kinds of fields: reading an
integer through it is reported as reading an address when the memory of its class also holds a table address. Use a
separate variable or helper for the local array, or an `ArrayView` for data that kernels write. The analysis visits
every value of the kernel once per field and table, and every (class of memory, field) pair that a table is stored to
once per reader of the class, so its cost is the number of tables times the size of the IR plus the number of fields
stored to times the loads of their class.
Static fields holding delegates, also in arrays and lookup tables, cannot be read by kernels (`ILGPU1206`). Arrays
and lookup tables inside structures held by static fields are rejected with `ILGPU1214`; store each table in its own
`static readonly` field instead.

## Type-Specialized Generic Code

Generic kernels and helper methods can select code for their type arguments with `typeof(T)` tests. ILGPU compiles one
kernel per closed instantiation and evaluates these tests at compile time, so only the selected branch is compiled.
The other branches may contain code that kernels cannot run, such as a `throw`:

```c#
static T GenericSin<T>(T x) where T : unmanaged
{
    if (typeof(T) == typeof(float))
        return Unsafe.BitCast<float, T>(MathF.Sin(Unsafe.BitCast<T, float>(x)));
    else if (typeof(T) == typeof(double))
        return Unsafe.BitCast<double, T>(Math.Sin(Unsafe.BitCast<T, double>(x)));
    else
        throw new NotSupportedException();
}

static void Kernel<T>(Index1D index, ArrayView1D<T, Stride1D.Dense> x, ArrayView1D<T, Stride1D.Dense> ans)
    where T : unmanaged =>
    ans[index] = GenericSin(x[index]);
```

The following are evaluated at compile time:

* `typeof(T)` and comparisons of types with `==`, `!=` and `Type.Equals`, also through `Type` locals, `?:`, `||`,
  `&&` and `switch` statements on types.
* The type properties `IsValueType`, `IsPrimitive`, `IsEnum` and `IsGenericType`, and `IsAssignableFrom` and
  `IsAssignableTo` between types.
* `RuntimeHelpers.IsReferenceOrContainsReferences<T>()` and `Unsafe.SizeOf<T>()`.
* Type tests with patterns on values of value types, such as `x is float f`, `default(T) is int` and `x is IComparable`,
  and `GetType()` on such values: a boxed value type is never null and its type is known exactly.
* Helper predicates built from these, at any depth: generic methods such as `IsFloat<T>()`, static members of generic
  types such as `Ops<T>.IsFloat()`, `static readonly` fields of generic types, static abstract interface members, and
  struct members called through a type parameter such as `default(TOp).IsFloat()`. A helper is evaluated when all its
  arguments are constants and it only computes with them.

A `Nullable<T>` value such as an `int?` boxes as in .NET: to null if it has no value, and to a box of its value
otherwise. So `value is null`, `value == null` and `ReferenceEquals(value, null)` in generic code instantiated with
`int?` test at run time whether the value has a value. Type tests on boxed `Nullable<T>` values are not supported.
`value.GetType()` returns the underlying type, such as `typeof(int)`, as in .NET. .NET throws a
`NullReferenceException` for a value without a value; kernels return the underlying type in that case as well.

Boxes can be stored in `object` locals, such as `object o = x;`, which hold boxes and `null` only: storing an array or a
delegate in one is reported with `ILGPU1200`. Inside a loop, a local can only be assigned a box that comes directly from
a boxing operation or from `null`: a box that control flow merges with other values, such as `object o = flag ? i :
null;`, is rejected with `ILGPU1200`, also if the box is not used after the iteration that creates it.

`Unsafe.BitCast<TFrom, TTo>` reinterprets a value as another value type of the same size, which is how a branch
converts between `T` and the type it tested for.

A `throw` that stays reachable for an instantiation is a compile error that names the method, the exception type and the
source location. If a type test could not be evaluated at compile time, the error also explains why. When a kernel
instantiation is only reached through generic code (see [Generic Kernels](../../Src/ILGPUC/build/README.md)) and throws
for its type arguments, the build skips it with warning `ILGPU1006` instead, and launching it with these type arguments
throws a `NotSupportedException`, as the same code would on the CPU. An instantiation is only skipped if reachable
`throw`s are its only problem; any other error in it still fails the build.
The message of a `throw` is never evaluated, so reflection or string building in the message of an exception, such as
`throw new NotSupportedException($"Unsupported type {typeof(T)}")`, is part of the throw and does not turn it into a
different error. This includes interpolated strings with holes of any type, locals that hold part of the message and
nested exceptions. It requires that the message is built in the same block as the `throw`, so a hole with a branch,
such as `{flag ? a : b}` or `{x ?? y}`, splits the block and still fails the build, and that nothing built for
the message is used for anything else: a reflection member that is stored to a view before an unrelated `throw` is
still an error. Locals of unsupported classes, such as a `StringBuilder` or a variable that holds the exception, are
not part of this and still fail the build.

Other reflection, such as `typeof(T).Name`, `MakeGenericType` or `Type` values that are computed at run time, is not
supported in kernels and is reported with an error that names the member.

## Implicitly Grouped Kernels

Implicitly grouped kernels allow very convenient high-level kernel programming.
They are launched with group sizes that ILGPU determines automatically for the kernel at launch time, never above the
maximum number of threads per group of the kernel; launch an explicitly grouped kernel with a `KernelConfig` to choose
the group size.

Such kernels can use shared memory, group barriers and group and warp functions, such as `Group.Barrier()`,
`Group.AllReduce` or `Warp.Shuffle`.
The launch splits the extent into groups of the group size:
- 1D launches run in groups of consecutive indices.
- The groups of 2D and 3D launches consist of consecutive elements in row-major order (X fastest): the launch runs as a
  1D launch of `X * Y * Z` threads, and `Group.Index`, `Group.Dimension`, `Grid.Index`, `Grid.Dimension` and the warp
  and lane indices have the same values as in that 1D launch.
  A group of a 10 x 7 extent with a group size of 256 is the single group of all 70 elements, and a group can span
  several rows (and slices).
  Group and warp functions combine these linear groups and warps.
  Use the index parameter to identify a thread; ILGPU rebuilds its 2D or 3D coordinates from the linear thread.
  Launches with an explicit `KernelConfig` are not affected: they run the grid and groups that the configuration
  defines.
  Implicit 2D and 3D launches of more threads than the 1D grid of the accelerator holds run in several launches (see
  [Launch Extents](#launch-extents)), as 1D launches do; negative dimensions and launches of more than
  `long.MaxValue` threads throw an `ArgumentOutOfRangeException`.
- On the CPU accelerator, a group consists of as many threads as the SIMD width of the CPU backend (8 by default,
  `--simd-width`).

If the extent is no multiple of the group size, the last group is smaller.
`Group.Dimension` is the group size of the launch in every group, also in that last group, where fewer than
`Group.Dimension` threads run: a kernel must not expect a thread for every `Group.Index` below `Group.Dimension`,
for instance when it reads the shared memory element of another thread.
This holds on every backend, also for a launch whose threads fit in one group.
On Cuda, ROCm, Metal and the CPU, barriers and group and warp functions combine the threads of the group that are part
of the extent; reading the value of a lane past the extent, for instance with `Warp.Shuffle`, returns an undefined
value.
Metal and the CPU run only the threads of the extent.
Cuda and ROCm launch the last group with the full group size, and its threads past the extent return at the start of
the kernel, before its first barrier; the barriers of that group then wait for the remaining threads only.
The details of the kernel invocation are hidden from the programmer and managed by ILGPU.
Use explicitly grouped kernels for full control over GPU-kernel dispatching.

On OpenCL, an implicitly grouped launch whose number of threads (`X * Y * Z` for 2D and 3D extents, which run as a 1D
launch of that many threads) is no multiple of the group size launches exactly that many work-items, with a smaller last
work-group, on devices with non-uniform work-groups (all OpenCL 2.x devices and OpenCL 3.0 devices that
report `CL_DEVICE_NON_UNIFORM_WORK_GROUP_SUPPORT`) for kernels compiled for OpenCL C 2.0 or newer (`--opencl-version`,
2.0 by default). `Group.Dimension` is the nominal group size in that last work-group as well.
Other OpenCL devices, such as the OpenCL 1.2 implementation of macOS, launch whole work-groups whose work-items past
the extent return right away, so group barriers and group functions in the last work-group are undefined behavior by
the OpenCL specification on them.

On OpenCL, the automatically determined group size is rounded down to a multiple of the preferred work-group size
multiple of the kernel (`CL_KERNEL_PREFERRED_WORK_GROUP_SIZE_MULTIPLE`) when it is at least that multiple.

```c#
class ...
{
    static void ImplicitlyGrouped_Kernel(
        [Index1D|LongIndex1D|Index2D|LongIndex2D|Index3D|LongIndex3D] index,
        [Kernel Parameters]...)
    {
        // Kernel code

        // Use the index parameter to access the global index of i-th thread in the global thread grid
    }
}
```

## Explicitly Grouped Kernels

Explicitly grouped kernels offer the full kernel-programming power and behave similarly to Cuda and OpenCL kernels.
These kernels do not receive an index type as first parameter.
Instead, you can use Grid and Group properties to resolve the indices you are interested in.
Moreover, these kernel offer access to shared memory, Group and other Warp-specific intrinsics.
However, the kernel-dispatch dimensions have to be managed manually.

```c#
class ...
{
    static void ExplicitlyGrouped_Kernel(
        [Kernel Parameters]...)
    {
        long globalIndex = Grid.GlobalThreadIndex;
        // or
        long globalIndex = Grid.Index * Group.Dimension + Group.Index;

        // Kernel code
    }
}
```

On the CPU accelerator, the threads of a group are the lanes of one SIMD vector, so a group holds at most as many
threads as the vector width of the CPU device (8 by default; `Accelerator.MaxNumThreadsPerGroup` reports the limit).
`Grid.Dimension`, `Grid.Index` and `Group.Index` return the launch geometry of the explicit `KernelConfig`. Implicitly
grouped launches use groups of SIMD-width threads. A launch with larger groups is rejected with an
`InvalidOperationException` that names the limit, because a group runs in one SIMD call.
CPU kernels are compiled for a fixed SIMD width (the `--simd-width` compiler option, 8 by default), which has to equal
the vector width of the CPU device that loads them. The CPU accelerator rejects every kernel that was compiled for
another width when it loads it, with an error that names the kernel, both widths and the `--simd-width` option, and the
kernel is not compatible with that device. Compile the kernels with the width of the device (for example
`--simd-width 16` for `b.CPU(16)` or `CPUDevice.Emulated(16)`), or create the CPU device with the width of the kernels.

### Groups of One Warp

Group collectives (`Group.Reduce`, `Group.AllReduce`, `Group.InclusiveScan`, `Group.ExclusiveScan`,
`Group.RadixSort`, `Group.Broadcast`, and `Group.BarrierPopCount`, `Group.BarrierAnd` and `Group.BarrierOr` on Metal)
combine the values of the warps of a group in shared memory, with group barriers in between, or call the work-group
functions of OpenCL.
A group of at most one warp needs none of this: its collectives are warp collectives.
For every explicitly grouped kernel with such a collective whose warp size is known at compile time, ILGPUC therefore
compiles a second kernel, the single-warp variant, for groups of at most one warp of the target: 32 threads on Cuda and
Metal, the wavefront size of the gfx target on ROCm, and the sub-group size of the OpenCL target (16 on `intel`, 64 on
`amd`).
The generated launcher runs the variant for launches whose `KernelConfig` has groups of 1 to 16, 32 or 64 threads and
the kernel itself for all other group sizes, so launches with larger groups run the same code as without variants.
Implicitly grouped kernels, CPU kernels, kernels of the generic OpenCL target (`source`), whose sub-group size the
driver picks, and kernels with only `Group.Barrier` or shared memory per thread get no variant.
The OpenCL variants use sub-group functions in place of the work-group functions, so they need `cl_khr_subgroups`: a
device without it runs the kernel itself for every group.

In the variant, `Group.Reduce`, `Group.AllReduce`, the scans and `Group.Broadcast` are warp collectives without a group
barrier: they order shared memory accesses only in groups of more than one warp.
A kernel that relies on a group collective to order its shared memory accesses has to call `Group.Barrier()` instead.
The predicate barriers keep their group barrier.

The variant is part of the generated kernel class and is not registered on its own.
An accelerator loads it when it is launched first (or when the accelerator loads all kernels, see below), and a launch
whose variant cannot be loaded runs the kernel itself.
A variant that fails to load for a transient reason, such as a lack of memory, is not tried again at the next launch.
Launches run the kernel itself until `LoadKernels` is called, which tries to load the variant again.
`LoadKernels` lists the variant as an optional kernel named `"{kernel} (single warp)"`, which
`KernelLoadReport.EnsureAllLoaded` does not require.

Each variant adds the code of one more kernel to the assembly, and a second backend pass (and native compilation with
`--compile`) to the build of the kernel.
To compile no variants, turn them off with `--single-warp-variants false` or the MSBuild property:

```xml
<PropertyGroup>
  <ILGPUSingleWarpVariants>false</ILGPUSingleWarpVariants>
</PropertyGroup>
```

A variant that ILGPUC cannot generate or that the native compiler rejects, while it can compile the kernel itself, is a
compiler error that fails the build; the switch works around it.

### Devices Without the OpenCL Work-Group Functions

For OpenCL C 2.0, explicitly grouped kernels use the work-group functions (`work_group_reduce_add`,
`work_group_scan_inclusive_max`, ...) for additions, minimums and maximums of `Group.Reduce`, `Group.AllReduce`, the
group scans and the ranking of `Group.RadixSort`.
OpenCL C 3.0 makes these functions optional, and such kernels require `CLAcceleratorCapabilities.WorkGroupCollectives`.
ILGPUC therefore compiles a second kernel for them, the fallback variant, whose group collectives use sub-group
functions and local memory, as in implicitly grouped kernels.
An accelerator whose device does not provide the work-group functions (but sub-groups) loads the fallback variant
instead of the kernel, and launches of the kernel run it; its `KernelLoadStatus` is `Loaded` with
`UsesFallbackVariant`.
Devices with the work-group functions load the kernel itself.
The fallback variant lowers group broadcasts and the votes of `Group.BarrierPopCount`, `Group.BarrierAnd` and
`Group.BarrierOr` like the reductions and scans, so kernels that use them get a fallback variant as well.

The fallback variant is part of the generated kernel class, adds the code of one more kernel to the assembly and a
second backend pass to the build of the kernel.
To compile no fallback variants, turn them off with `--fallback-variants false` or the MSBuild property; devices
without the work-group functions then do not load these kernels:

```xml
<PropertyGroup>
  <ILGPUFallbackVariants>false</ILGPUFallbackVariants>
</PropertyGroup>
```

A fallback variant that ILGPUC cannot generate or that the native compiler rejects, while it can compile the kernel
itself, is a compiler error that fails the build; the switch works around it.

## When Accelerators Load Kernels

ILGPUC compiles the kernels of a project when the project is built and embeds them in its assembly.
The assembly registers its kernels when the .NET runtime initializes it.
An accelerator then loads a kernel for its device: the CPU accelerator only wraps the generated code, Cuda loads the
PTX module (the driver compiles it for the GPU), Metal builds the compute pipeline (and compiles the Metal source unless
the kernel was compiled with `--compile`), and OpenCL builds the program.

By default, an accelerator loads each kernel when it is launched first (`KernelLoadingMode.Lazy`, similar to the lazy
module loading of Cuda).
Creating an accelerator is cheap, kernels that are never launched are never built, and kernels of libraries that the
runtime initializes after the accelerator was created are loaded like all others.
The first launch of each kernel includes the time to load it.
If several threads launch a kernel first at the same time, the accelerator loads it once.

On Cuda, loading a module may synchronize the context, as with the lazy module loading of the Cuda driver.
Programs whose kernels rely on running at the same time as other kernels, such as a kernel that waits for a flag that
another kernel sets, should load all kernels at startup with `accelerator.LoadKernels().EnsureAllLoaded()` or use
`KernelLoadingMode.Eager`.

```c#
// Load all registered kernels when an accelerator is created
using var context = Context.Create(builder => builder.Default().KernelLoading(KernelLoadingMode.Eager));
```

With `KernelLoadingMode.Eager`, every accelerator loads all registered kernels and their single-warp variants when it
is created, and kernels registered later when they are launched first.

Every accelerator keeps the kernels it loaded itself, so several accelerators can launch the same kernel, and disposing
one accelerator does not affect the kernels of another one.

### Kernels That Cannot Be Loaded

An accelerator does not fail because one of its kernels cannot be loaded: a kernel for a newer device than the one of
the accelerator, or a kernel that the driver cannot build, only fails when it is launched.
The accelerator keeps the status of each kernel it tried to load and never tries to load a kernel again that it could
not load, unless the load failed for a transient reason: a lack of memory or resources (an `OutOfMemoryException`,
`CUDA_ERROR_OUT_OF_MEMORY`, `CUDA_ERROR_LAUNCH_OUT_OF_RESOURCES`, `hipErrorOutOfMemory`, `CL_OUT_OF_RESOURCES`,
`CL_OUT_OF_HOST_MEMORY` or `CL_MEM_OBJECT_ALLOCATION_FAILURE`).
After a transient failure, the launch throws, the kernel stays `NotLoaded`, and the next launch or `LoadKernels` tries
to load it again, for example after the application has freed memory.
Launching such a kernel throws a `KernelLoadException`, an `InvalidOperationException` whose message gives the reason,
such as the capability the device lacks or the error of the driver, and whose inner exception is the exception that
the accelerator caught while loading the kernel.
A kernel with a fallback variant (see above) that the device cannot run is loaded as its variant instead, if the device
can run the variant.

| `KernelLoadState` | Meaning |
|---|---|
| `NotLoaded` | The accelerator has not tried to load the kernel yet, or the last try failed for a transient reason |
| `Loaded` | The kernel is loaded and can be launched |
| `Incompatible` | The device cannot run the kernel, for example because it lacks a capability the kernel requires |
| `Failed` | Loading the kernel failed, for example because the driver could not build it |

To fail early instead, load all registered kernels and check the result:

```c#
// Throws a KernelLoadException that lists every kernel that is not loaded
KernelLoadReport report = accelerator.LoadKernels().EnsureAllLoaded();

// Or inspect the status of each kernel
foreach (var status in accelerator.LoadKernels().Kernels)
    Console.WriteLine($"{status.KernelName}: {status.State} {status.Reason}");

// Query a single kernel by its name without loading it
KernelLoadStatus? status = accelerator.GetKernelStatus("MyApp.Kernels.MyKernel");
```

Errors and load statuses name a kernel in one way, whether the launch site was compiled or not:
`Namespace.Type.Method` for a kernel method, `Namespace.Type.Method.Local` for a local function, and
`Namespace.Type.Method (Program.cs:12)` for an inline lambda in the method `Method`, followed by the file and the
line of the statement that launches it.
Two lambdas that are launched on the same line share a name.
For a launch that ILGPUC did not compile, the runtime reads the file and the line from the debug information of the
launching method: without it, or if the JIT inlined that method into its caller, the name of a lambda has no position.

`LoadKernels` never throws for a kernel that cannot be loaded, and it only loads the kernels that the accelerator has
not tried to load before or could not load for a transient reason.
It also loads the single-warp variants of the kernels and lists them after their kernels as optional entries
(`KernelLoadStatus.IsOptional`): `AllLoaded`, `NotLoadedKernels` and `EnsureAllLoaded` consider only the other kernels,
and `NotLoadedOptionalKernels` lists the variants that could not be loaded, whose launches run their kernels instead.
It is also the way to warm up an accelerator: call it before you measure the time of your first launches.

## Launch Extents

Launches use 64-bit indices by default: `LongIndex1D`, `LongIndex2D` and `LongIndex3D` extents, `Index2D` and `Index3D`
extents of more than `int.MaxValue` threads and `KernelConfig` grids may exceed the range of `int`, and `Grid.Index` and
`Grid.Dimension` describe the whole launch. The generated launchers split such launches into several launches that fit
the limits of the backends and pass hidden launch values (the offsets of each launch and the grid dimension, after the
extents of implicitly grouped launches) to the kernel. On Metal, these values take one buffer of the 31 buffers a
kernel may use.

The compiler option `--launch-indices 32` compiles kernels with 32-bit launch indices instead: every launch runs once,
without the hidden offsets and grid dimension (2D and 3D launches keep passing their extents), and the launchers throw
an `ArgumentOutOfRangeException` for launches of more than `int.MaxValue` threads. Kernels whose parameters exceed the
parameter limit of the backend are rejected with error `ILGPU1218`, which suggests 32-bit launch indices if the hidden
launch values exceed the limit. The limits are 31 buffers on Metal and 32,764 bytes on CUDA. On OpenCL and ROCm, whose
limits depend on the device, parameters of more than the size every device supports (1024 bytes on OpenCL, 4 KB on
ROCm) cause warning `ILGPU1219`.

CUDA kernels take at most 4 KB of parameters on every device. Devices of compute capability 7.0 or later (Volta or
newer) with a CUDA 12.1 or later driver accept up to 32,764 bytes. Kernels with parameters between 4 KB and 32,764
bytes therefore cause warning `ILGPU1219`, which names this requirement, and the CUDA runtime checks the device and the
driver when it loads such a kernel: it throws a `CapabilityNotSupportedException` that names the size of the
parameters, the device and the driver version if either is too old.

## Loading and Launching Kernels

Kernels are compiled ahead of time: when a project is built, `ilgpuc` compiles every kernel that is launched with a
`Launch` call on an accelerator stream for the backends of the project (`ILGPUBackend`) and replaces the launch with a
call of the compiled kernel (see [Kernel Build Integration](../../Src/ILGPUC/build/README.md)).
An accelerator loads the compiled kernels of its type when it is created, so kernels do not have to be loaded before
they are launched, and launching a kernel never compiles it.
Kernels compiled to native binaries at build time (`<ILGPUCompile>true</ILGPUCompile>`) are loaded as they are; the
OpenCL and Metal kernels of builds without it embed their source, which the driver compiles when the accelerator loads
them.
Cuda and ROCm kernels must be compiled to binaries: their runtimes do not compile kernel source, so without
`ILGPUCompile`, creating a Cuda or ROCm accelerator fails with a `NotSupportedException` when it loads the kernels.
See the [ILGPU kernel sample](../../Samples/SimpleKernel) for details.

An accelerator stream offers different functions to launch kernels:

* `Launch(extent, index => ...)`
  Launches an implicitly grouped kernel with an automatically determined group size for an `Index1D`, `LongIndex1D`,
  `Index2D` or `Index3D` extent
* `Launch2D(extent, index => ...)` and `Launch3D(extent, index => ...)`
  Launch implicitly grouped kernels for 2D and 3D extents, also with `LongIndex2D` and `LongIndex3D` extents
* `Launch(in config, index => ...)`
  Launches an explicitly grouped kernel with the grid and group dimensions of a `KernelConfig`

Each launch runs on the stream it is called on; use `accelerator.DefaultStream` or a stream created with
`accelerator.CreateStream()`.
The lambda calls the kernel method with the arguments of the launch.

```c#
class ...
{
    static void MyKernel(Index1D index, ArrayView<int> data, int c)
    {
        data[index] = index + c;
    }

    static void MyGroupedKernel(ArrayView<int> data, int c)
    {
        var globalIndex = Grid.GlobalThreadIndex;
        if (globalIndex < data.Length)
            data[globalIndex] = (int)globalIndex + c;
    }

    static void Main(string[] args)
    {
        ...
        var stream = accelerator.DefaultStream;
        using var buffer = stream.Allocate1D<int>(1024);

        // Launch MyKernel with an automatically determined group size
        stream.Launch(buffer.IntExtent, index => MyKernel(index, buffer.View, 1));

        // Launch MyGroupedKernel with at least 1024 threads in groups whose size the launch chooses
        var config = KernelConfig.ForThreads(1024);
        stream.Launch(in config, index => MyGroupedKernel(buffer.View, 1));

        stream.Synchronize();
        ...
    }
}
```

## Choosing Group Sizes: ForThreads, ForGroups and GroupSizeRequest

The group size of a launch is chosen inside `stream.Launch`, for the kernel that the accelerator loaded: a kernel can
allow fewer threads per group than the device (`Kernel.MaxNumThreadsPerGroup`, for example because of its registers or
shared memory, or the SIMD width of the CPU accelerator), and only the launch knows the loaded kernel.
A `KernelConfig` with group size 0 therefore carries a request instead of a size, and the launch fits it to the kernel:

* `KernelConfig.ForThreads(n)` launches at least `n` threads: the launch chooses the group size and rounds `n` up to
  whole groups of it. Grouped launches have no implicit bounds check, so the kernel guards the threads past `n` of the
  last group (`if (Grid.GlobalThreadIndex < n)`).
* `KernelConfig.ForGroups(p)` launches `p` groups whose size the launch chooses. The kernel reads `Group.Dimension` and
  `Grid.Dimension` and loops over its elements, for example with the bounded grid-stride loop
  `Grid.ForEachIndex(n, i => ...)` (or a `for` loop over `Grid.GlobalThreadIndex` with the step
  `Grid.GridStrideLoopStride` when the body invokes a delegate parameter of the enclosing method).
* `config.WithGroupSizeRequest(request)` adds a `GroupSizeRequest` to either of them:
  `GroupSizeRequest.PowerOfTwo(preferred, minimum)`, `GroupSizeRequest.WarpMultiple(preferred, minimum)`,
  `GroupSizeRequest.Exactly(size)` or `new GroupSizeRequest(preferred, minimum, multiple)`.
  The launch takes the largest valid size (a power of two, a multiple of the warp size, or any size) up to the
  preferred size (0: the automatic group size of the kernel) and the maximum of the kernel, and never less than the
  minimum. If no valid size lies between the minimum and the maximum of the kernel, the launch throws an
  `InvalidOperationException` before the kernel runs. The default request is the automatic group size of the kernel,
  which implicitly grouped launches use as well.
* `new KernelConfig(grid, group)` keeps an explicit group size: the launch checks it against the maximum of the
  kernel and throws an `InvalidOperationException` that names the limit if the kernel cannot run with it.

```c#
static void Scale(ArrayView<float> view, float factor)
{
    long i = Grid.GlobalThreadIndex;
    if (i < view.Length)
        view[i] *= factor;
}

static void Sum(ArrayView<float> view, ArrayView<float> sums)
{
    float sum = 0;
    for (long i = Grid.GlobalThreadIndex; i < view.Length; i += Grid.GridStrideLoopStride)
        sum += view[i];
    sum = Group.Reduce(sum, 0f, (a, b) => a + b);
    if (Group.IsFirstThread)
        sums[Grid.Index] = sum;
}

// One thread per element, in groups that fit the kernel
stream.Launch(KernelConfig.ForThreads(view.Length), index => Scale(view, 2f));

// 64 groups (sums has 64 elements) of whatever size fits the kernel
stream.Launch(KernelConfig.ForGroups(64), index => Sum(view, sums));

// 64 groups of a power of two of at least 64 threads, preferably 256
var config = KernelConfig.ForGroups(64).WithGroupSizeRequest(GroupSizeRequest.PowerOfTwo(256, minimum: 64));
stream.Launch(in config, index => Sum(view, sums));
```

Size host state from group counts, never from group sizes: the host knows the group size only after the launch has
chosen it, but buffers such as `sums` above are allocated before.
Kernels that cooperate, such as the passes of a scan, agree on the number of groups and on tiles of a fixed number of
elements, and each kernel reads its own `Group.Dimension`.
Several kernels that must run with the same group size are not supported yet: each launch fits the request to its own
kernel, so two kernels with different limits can get different group sizes.

The device-wide values `Accelerator.OptimalKernelSize`, `AcceleratorStream.OptimalKernelSize`,
`Device.OptimalKernelSize`, `ComputeKernelConfig`, `ComputeGridStrideKernelConfig` and
`KernelConfig.WithAutoGroupSize` stay available, but a loaded kernel can allow fewer threads per group than the device:
a launch with a group size taken from them can throw. Prefer `ForThreads` and `ForGroups`.

## Built-in Algorithms

The algorithms of ILGPU are extension methods of `AcceleratorStream`: `Initialize`, `Sequence`, `Transform` and
`Reorder` (`ILGPU.Initialization`), `FillUniform` (`ILGPU.Random`), `Reduce`, `InclusiveScan` and `ExclusiveScan`
(`ILGPU.ScanReduce`), `RadixSort` and `RadixSortPairs` (`ILGPU.RadixSort`) and `Permute` (`ILGPU.Permutation`).

```c#
stream.Sequence(view, i => (int)i);
int sum = stream.Reduce(view, 0, (a, b) => a + b, (ref int t, int v) => Atomic.Add(ref t, v));
stream.InclusiveScan(view, target, 0, (a, b) => a + b);
stream.RadixSort<int, AscendingInt32>(view);
stream.Permute<int, XorShift64Star>(view);
```

**Compiled at your call.** An algorithm is incomplete until your call supplies its missing code, such as the lambda
of `Transform` or the operation of `Reduce`. ILGPUC compiles each call as the call site of the algorithm's kernels,
completed with that code, like a `Launch` of your own: two calls are two call sites with their own kernels, also with
the same types and lambdas, and an algorithm that calls another one (`Permute` sorts with `RadixSortPairs`) compiles
the kernels of both at your call. The launches inside an algorithm choose their group sizes as described above; no
algorithm depends on a group size, so every algorithm runs with any kernel limit.
Calls must be direct calls with closed type arguments in hand-written code; see
[Kernel Build Integration](../../Src/ILGPUC/build/README.md) for the diagnostics of other uses: `ILGPU1016` for a call
with open type arguments (from a generic method, an error), `ILGPU1017` for a use that is not a direct call (a method
group, a delegate, an expression tree, a conditional access or `dynamic` arguments), `ILGPU1018` when the code
generated for a call does not compile, `ILGPU1020` for a call in source-generated code, which throws at run time, and
`ILGPU1021` when the project references another ILGPU version than ILGPUC's. A call that ILGPUC did not compile
throws a `KernelNotCompiledException`. Lambdas passed to an algorithm follow the rules of kernel lambdas: they must
not capture variables, and `Func` variables cannot be passed.

**Supported operations.** `Reduce` and the scans combine values with group and warp collectives, which support one
operation of the two operands: `+`, `*`, `&`, `|`, `^`, `Math.Min` or `Math.Max`, as in `(a, b) => a + b` or
`(a, b) => Math.Max(a, b)`. Other operations, including operations on structures, are error `ILGPU1223` at the
operation of your call; write a kernel of your own for them.

**Limits.** Views hold at most `uint.MaxValue` elements for `RadixSort`, `RadixSortPairs` and `Permute`, and the
number of bits of a radix sort operation must be a positive multiple of twice the bits of one pass (4 for
`Specialization4`). `RadixSortPairs` needs keys and values of the same length.

**Temporary memory and planning.** `Reduce`, the scans, the radix sorts and `Permute` need temporary memory on the
device. Without a plan, each call allocates its own memory and frees it at its end, which synchronizes the stream: the
call completes synchronously. For asynchronous pipelines, plan the temporary buffers of the stream once with the
planners of the algorithms; every later call takes its memory from them and returns it at its end, without
synchronizing:

```c#
using (var builder = stream.ConfigureTemporaryBuffers())
{
    builder.AddRadixSortBuffer<int, RadixSortSpecializations.Specialization4>(view.Length);
    builder.AddScanBuffer<int>(view.Length);
}
```

The planners are `AddReduceBuffer<T>()`, `AddScanBuffer<T>(length)`, `AddRadixSortBuffer<T, TSpecialization>(length)`,
`AddRadixSortPairsBuffer<TKey, TValue, TSpecialization>(length)` and `AddPermutationBuffer<T>(length)`, which plan
exactly what one call allocates (`AddPermutationBuffer(elementSize, length)`, which does not know the alignment of the
element type, plans an upper bound). Plan the buffers of the calls that can be in use at the same time, which within
one stream is one call. A call that needs more memory than the planned buffers hold throws an `OutOfMemoryException`.

## Generic Kernels

ILGPUC finds the type arguments of generic kernels at build time, also when kernels are launched through generic
methods, generic classes and libraries that are built with ILGPU. The search is limited by MSBuild properties, and a
launch it cannot resolve is reported with a build diagnostic:

| Property | Default | Meaning |
|---|---|---|
| `ILGPUMaxGenericTypeDepth` | `8` | Maximum nesting depth of a type argument (`Box<Box<int>>` has depth 3); exceeding it is warning `ILGPU1002` |
| `ILGPUMaxGenericInstantiationsPerDefinition` | `256` | Maximum number of instantiations of one generic method or type; exceeding it is warning `ILGPU1003` |
| `ILGPUMaxGenericInstantiations` | `16384` | Maximum number of generic instantiations in total; exceeding it is warning `ILGPU1004` |
| `ILGPUWarnOnOpenPublicEntryPoints` | `false` | Warns (`ILGPU1010`) for every public or protected method whose type arguments reach a kernel launch, since other assemblies may call it with type arguments that have no compiled kernel; meant for libraries |

A kernel method that cannot be resolved in the compiled assembly is warning `ILGPU1005`, and a project that does not
compile for `ilgpuc` is error `ILGPU1007`. See `Src/ILGPUC/build/README.md` for the details of the build integration.

## Inspecting Compiled Kernels

The build writes the compiled kernels to the `ilgpu/generated` directory of the intermediate output (typically
`obj/Debug/net10.0/ilgpu/generated/`): one `<Kernel>_CompiledKernel.cs` file per kernel. A build for several backends
writes one `<Kernel>_CompiledKernel_<Backend>.cs` file per kernel and backend, and `<Kernel>_CompiledKernel.cs`
dispatches each launch to the class of the accelerator of its stream.
For the GPU backends, it embeds the generated CUDA, HIP, OpenCL C or Metal source, or the native binary when the
native compilers are invoked at build time (`<ILGPUCompile>true</ILGPUCompile>`); for the CPU backend, it holds the
generated C# code of the kernel.
The `--print-ir` option of `ilgpuc` prints the IR of the kernels after every compilation stage and the generated source
to the output of `ilgpuc`, and `--dump-ir-at` (`AfterFrontend`, `AfterGlobalOpt`, `AfterBackendTransforms` or `All`)
writes the IR to files in the `ilgpu` directory or in the directory given with `--dump-ir-dir`, for instance with
`<ILGPUCompilationOptions>--dump-ir-at All</ILGPUCompilationOptions>` in the project file.

The `--debug-symbols Default` option (also set by `--debug`) maps the generated C# code of CPU kernels to the source
lines of the kernel code with `#line` directives, so that debuggers show these lines when they step through a CPU
kernel; the local variables of the kernel cannot be inspected by their names.
The other backends ignore this option.

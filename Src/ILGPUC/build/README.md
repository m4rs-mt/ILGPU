# ILGPU Kernel Build Integration

This directory contains the MSBuild targets file that integrates ILGPUC's Roslyn-based kernel compiler into the standard `dotnet build` pipeline.

## How It Works

When a project imports `ILGPU.Kernels.targets`, the build pipeline gains three additional targets:

1. **ILGPUKernelCompile** — Runs `ilgpuc build` before `CoreCompile`. Scans all `@(Compile)` source files for `stream.Launch()` call sites, compiles the kernels through ILGPUC's pipeline (IL frontend -> IR -> optimizer -> backend codegen), and produces real `CompiledKernel` classes.

2. **ILGPUSwapSources** — Reads the manifest produced by step 1, removes the original source files that were rewritten from `@(Compile)`, and adds the rewritten + generated files. The C# compiler (csc) sees the swapped files instead of the originals.

3. **ILGPUClean** — Removes the `obj/ilgpu/` output directory on `dotnet clean`.

User source files are **never modified on disk**. Rewritten files include `#line` directives so debugging maps back to the original source locations.

## Output Directory Structure

After a build, `$(IntermediateOutputPath)ilgpu/` (typically `obj/Debug/net10.0/ilgpu/`) contains:

```
ilgpu/
  manifest.txt                    # List of original files that were rewritten
  args.rsp                        # Response file passed to ilgpuc
  rewritten/
    Program.cs                    # Rewritten source with CompiledKernel.Launch() calls
    Shaders.cs                    # (one file per rewritten original)
  generated/
    MainKernel_CompiledKernel.cs  # Real compiled kernel class (one per kernel)
    CPUKernelRegistrar.cs         # Kernel registrar (per backend)
```

A build for several backends writes one class per kernel and backend, such as
`MainKernel_CompiledKernel_CPU.cs` and `MainKernel_CompiledKernel_Metal.cs`, and
`MainKernel_CompiledKernel.cs` launches the one for the accelerator it runs on.

## Setup

### Option A: NuGet Package (Production)

When ILGPUC is published as a NuGet package, the targets file is automatically imported by any project that references it:

```xml
<PackageReference Include="ILGPUC" Version="1.0.0" />
```

MSBuild auto-imports `build/ILGPUC.targets` (a thin wrapper that imports
`build/ILGPU.Kernels.targets`) from the package. No additional configuration
needed. The wrapper exists because NuGet only auto-imports `build/<PackageId>
.targets` — files with other names live in the package but stay dormant
until explicitly `<Import>`-ed.

### Option B: Local Development

For local development or testing without publishing a NuGet package:

1. **Import the targets file** in your consuming project's `.csproj`:

```xml
<Import Project="/path/to/Src/ILGPUC/build/ILGPU.Kernels.targets" />
```

2. **Set the tool path** to point to your local ILGPUC build:

```xml
<PropertyGroup>
  <ILGPUCompilerTool>dotnet run --project /path/to/Src/ILGPUC -- </ILGPUCompilerTool>
</PropertyGroup>
```

Or, if you've built `ilgpuc` as a standalone tool:

```xml
<PropertyGroup>
  <ILGPUCompilerTool>/path/to/Src/ILGPUC/bin/Debug/net10.0/ilgpuc</ILGPUCompilerTool>
</PropertyGroup>
```

## Configuration

All properties are optional. Set them in a `<PropertyGroup>` in your `.csproj`:

| Property | Default | Description |
|----------|---------|-------------|
| `ILGPUBackend` | `CPU` | Target backend(s). Examples: `CPU`, `Metal`, `Cuda`, `CPU;Metal`, `CPU Metal` |
| `ILGPUBackendOptions` | *(empty)* | Extra backend flags passed to `ilgpuc`. Example: `--simd-width 16` |
| `ILGPUCompilationOptions` | *(empty)* | Compilation flags passed to `ilgpuc`. Example: `-opt O2` |
| `ILGPUCompilerTool` | `ilgpuc` | Path to the ILGPUC tool. Override for local dev builds. |
| `ILGPUCompilerToolFiles` | *(empty)* | Files of an overridden `ILGPUCompilerTool` (semicolon-delimited), such as its `ILGPUC.dll` and `ILGPU.dll`, which rerun the tool when they change. The ILGPU assembly next to the tool holds the sources of the ILGPU algorithms that `ilgpuc` compiles at their calls |
| `ILGPUCompile` | `false` | Compile the kernels with the native toolchain (nvcc, hipcc, ocloc, xcrun) at build time and embed the binary instead of the source |
| `ILGPUEmbedSource` | `false` | With `ILGPUCompile`, embed the kernel source next to the binary as well (`--embed-source`). The Metal runtime compiles it again without optimizations when Apple's GPU compiler fails to create the pipeline of a kernel |
| `ILGPUOutputDir` | `$(IntermediateOutputPath)ilgpu/` | Where to write rewritten + generated files |
| `ILGPUMaxGenericTypeDepth` | `8` | Maximum nesting depth of a type argument when finding the instantiations of generic kernels (`Box<Box<int>>` has depth 3) |
| `ILGPUMaxGenericInstantiationsPerDefinition` | `256` | Maximum number of instantiations of one generic method or type when finding the instantiations of generic kernels, counted over the compilation and all summarized public generic methods together |
| `ILGPUMaxGenericInstantiations` | `16384` | Maximum number of generic instantiations in total when finding the instantiations of generic kernels, counted over the compilation and all summarized public generic methods together |
| `ILGPUWarnOnOpenPublicEntryPoints` | `false` | Warn (`ILGPU1010`) for every public or protected method whose type arguments reach a kernel launch, since other assemblies may call it with type arguments that have no compiled kernel. Meant for libraries; executables have no such methods |

### Example: Metal backend with optimization

```xml
<PropertyGroup>
  <ILGPUBackend>Metal</ILGPUBackend>
  <ILGPUCompilationOptions>-opt O2</ILGPUCompilationOptions>
</PropertyGroup>
```

`ILGPUBackendOptions` and `ILGPUCompilationOptions` go into the response file `args.rsp`, which
`ilgpuc` splits into arguments at whitespace outside double quotes. A word in single quotes is put in
double quotes, so values can be quoted either way, also on the command line:
`-p:ILGPUCompilationOptions="--optimization-level 'O1'"`. A single quote inside a word, as in
`O'Brien`, stays as it is.

### Example: Device output

`Interop.Write` and `Interop.WriteLine` are removed from kernels unless IO
operations are enabled with `-io` (or `-d`, which enables all debug settings).
Cuda, ROCm and OpenCL write the output with `printf`, Metal with `os_log`
(Metal 3.2, macOS 15) and the CPU with `Console.Write`.

```xml
<PropertyGroup>
  <ILGPUCompilationOptions>-io</ILGPUCompilationOptions>
</PropertyGroup>
```

### Example: Multiple backends

```xml
<PropertyGroup>
  <ILGPUBackend>CPU;Metal</ILGPUBackend>
</PropertyGroup>
```

This generates a `CompiledKernel` class and a registrar for each backend. A launch
runs the kernel compiled for the accelerator of its stream, so the same program runs
on a CPU and a Metal accelerator. Launching it on an accelerator of another type
throws a `KernelNotCompiledException`. On the command line, separate the backends
with a space or an escaped semicolon: `-p:ILGPUBackend="CPU Metal"` or
`-p:ILGPUBackend=CPU%3BMetal`.

### Example: Local development setup

```xml
<PropertyGroup>
  <ILGPUBackend>CPU</ILGPUBackend>
  <ILGPUCompilerTool>dotnet run --project ../ILGPUC -- </ILGPUCompilerTool>
</PropertyGroup>

<Import Project="../ILGPUC/build/ILGPU.Kernels.targets" />
```

## OpenCL Targets

`--opencl-target` (pass it with `ILGPUBackendOptions`) selects the OpenCL devices the
kernels are compiled for.

| Target | Sub-group size | Sub-group functions | Native compiler |
|--------|----------------|---------------------|-----------------|
| `source` (default) | picked by the driver, at least 8 | Khronos | none: the driver builds the OpenCL C source |
| `intel` | 16, required from the compiler | Intel | `ocloc` |
| `amd` | 64 (wavefronts of GCN and CDNA GPUs) | Khronos | `clang` (SPIR-V) |
| `amd32` | 32 (wavefronts of RDNA GPUs) | Khronos | `clang` (SPIR-V) |

The `intel`, `amd` and `amd32` targets compile warp code for one sub-group size.
When the accelerator loads a kernel that uses sub-groups, it checks that the device
runs it in sub-groups of that size and skips the kernel otherwise: for example, an
`amd` kernel on an RDNA GPU, which AMD OpenCL drivers run in wavefronts of 32. Shuffle
kernels of the AMD targets and of the `source` target also require
`cl_khr_subgroup_shuffle` and `cl_khr_subgroup_shuffle_relative`. Shuffle kernels of
the `intel` target, including group scans, use the Intel shuffles of
`cl_intel_subgroups`, which AMD drivers do not provide: use `amd` or `amd32` for AMD GPUs.

The `amd` and `amd32` targets have not been run on AMD hardware.

```xml
<PropertyGroup>
  <ILGPUBackend>OpenCL</ILGPUBackend>
  <ILGPUBackendOptions>--opencl-target amd32</ILGPUBackendOptions>
</PropertyGroup>
```

## Generic Kernels

A generic kernel can be launched with type arguments that are themselves type
parameters, for example from a generic helper:

```csharp
static void Scale<T>(Index1D index, ArrayView1D<T, Stride1D.Dense> data, T factor)
    where T : unmanaged, INumber<T> =>
    data[index] = data[index] * factor;

static void Run<T>(AcceleratorStream stream, ArrayView1D<T, Stride1D.Dense> data, T factor)
    where T : unmanaged, INumber<T>
{
    stream.Launch(data.IntExtent, i => Scale(i, data, factor));
}
```

`ilgpuc build` finds every closed type argument that reaches such a launch site in
the project and compiles one kernel per instantiation. It follows calls through any
depth of generic methods, methods of generic classes (`Runner<T>.Run()`), local
functions and lambdas, permuted or partially applied type arguments
(`Run<int, T>`), constructed type arguments (`Run<Pair<T>>`), method groups,
user-defined operators, property accessors and partial methods. Calls through
interfaces, virtual methods, constrained calls and static abstract interface
members reach the implementations of every type the project creates
(`new Runner<float>()`, `new T()` or boxing). Recursion terminates; polymorphic
recursion such as `Run<T>` calling `Run<Box<T>>` stops at the limits above with a
warning (`ILGPU1002` to `ILGPU1004`), and launching an instantiation beyond the
limits throws a `NotSupportedException`. The limits only count type arguments
that reach a kernel launch. The build passes the project's `DefineConstants` and
`LangVersion` on, so `#if` blocks select the same launch sites as the C# build, and
its `Optimize` setting, so kernels are compiled at the optimization level of the
project's build. It also passes `NoWarn` and `WarningsNotAsErrors` on, so
code that uses an `[Experimental]` API builds when the project suppresses its
diagnostic. It does not pass `WarningsAsErrors` on, since the C# compiler reports
those errors itself. ILGPU's own warnings, such as `ILGPU1001`, are build warnings
that `NoWarn` suppresses. `WarningsAsErrors` turns them into errors in a build that
runs `ilgpuc`. A build that skips `ilgpuc` because none of its inputs changed does not
report the warnings of the earlier build again. Changing how ILGPU's warnings are
promoted to errors, through `TreatWarningsAsErrors`, `WarningsAsErrors`,
`MSBuildWarningsAsErrors` or `MSBuildTreatWarningsAsErrors`, does count as a changed
input, so such a build runs `ilgpuc` again. Other `csc` options, such as
`CheckForOverflowUnderflow`, are not passed on.

Inline lambda kernels and local functions used as kernels in generic methods and
classes are compiled the same way, once for each instantiation of the code that
contains them, and may use its type parameters:

```csharp
static void Fill<T>(AcceleratorStream stream, ArrayView1D<T, Stride1D.Dense> data, T value)
    where T : unmanaged
{
    stream.Launch(data.IntExtent, i => data[i] = value);
}
```

The calls that C# makes implicitly are followed as well: `foreach` enumerators,
`using` and `await using` disposal, deconstruction, `await`, implicit index and
range indexers, collection expressions, event accessors, field initializers (as
part of the constructors that run them) and static constructors and static field
initializers of generic types (whenever a member of the type may run).

The types of kernel parameters and the type arguments of generic kernels must be
`internal` or `public`, because the generated launcher classes are not nested in
your types. A private or protected type is error `ILGPU1011`.

### Source generators

`ilgpuc build` runs the project's source generators (the `Analyzer` items, with the
project's `AdditionalFiles` and `.editorconfig`/`.globalconfig` options), so code
that uses generated types and members builds as it does with `csc`, and generic
wrappers called from generated code are followed. A kernel launch inside generated
code cannot be rewritten, because `csc` generates that code again; it produces
warning `ILGPU1008`. A generator that cannot be loaded or throws produces warning
`ILGPU1009`, and the build continues without its output.

The rewritten launch site calls a generated dispatch class that selects the compiled
kernel for the actual type arguments. One dispatch class serves all launch sites of
a kernel.

### ILGPU algorithms

The algorithms of ILGPU (`Initialize`, `Sequence`, `Transform`, `Reorder`,
`FillUniform`, `Reduce`, `InclusiveScan`, `ExclusiveScan`, `RadixSort`,
`RadixSortPairs` and `Permute`) are compiled at each of their calls: a direct call such as `stream.Transform(source, target, x => x * 2)` is
the call site of the algorithm's kernels, completed with the code the call supplies.
`ilgpuc` copies the algorithm's sources for the call's type arguments into
`generated/Algorithms/ILGPUAlgorithm_<assembly>_Call<k>.g.cs`, calls the copy
instead (the file with the call is rewritten), and compiles its kernels like your own.
Two calls are two call sites with their own kernels. Uses that are not direct calls
(method groups, delegates, expression trees, conditional access or `dynamic`
arguments) are error `ILGPU1017`, calls with open type arguments (from a generic
method) error `ILGPU1016`, calls in source-generated code warning `ILGPU1020`, and
code generated for a call that does not compile error `ILGPU1018` at the call.
Calls that `ilgpuc` did not compile throw a `KernelNotCompiledException` before they
allocate memory or launch a kernel. `ilgpuc` compiles the sources of the ILGPU
version it ships with; a project that references another ILGPU version gets warning
`ILGPU1021`.
An algorithm that calls another one (`Permute` sorts with `RadixSortPairs`) compiles
the kernels of both at the call.

`Reduce` and the scans combine values with group and warp collectives, which support
one operation of the two operands: `+`, `*`, `&`, `|`, `^`, `Math.Min` or `Math.Max`,
as in `(a, b) => a + b`. Other operations, including operations on structures, are
error `ILGPU1223` at the operation of the call (when `ilgpuc` cannot locate the
operation, the call reports error `ILGPU1018` with the message of the collective).

| Diagnostic | Severity | Meaning |
|---|---|---|
| `ILGPU1016` | error | An algorithm is called with open type arguments (from a generic method); call it from non-generic code |
| `ILGPU1017` | error | An algorithm is used other than by a direct call (method group, delegate, expression tree, conditional access, `dynamic` arguments) |
| `ILGPU1018` | error | The code generated for a call, or one of its kernels, does not compile |
| `ILGPU1020` | warning | An algorithm is called in source-generated code, which is not rewritten: the call throws at run time |
| `ILGPU1021` | warning | The project references another ILGPU version than the one whose algorithm sources `ilgpuc` compiles |
| `ILGPU1223` | error | The operation passed to `Reduce` or a scan is not one that group and warp collectives support |

Without planned temporary buffers (`stream.ConfigureTemporaryBuffers()` with the
planners of the algorithms, such as `AddRadixSortBuffer`), `Reduce`, the scans, the
radix sorts and `Permute` allocate their own memory and complete synchronously; see
the kernel documentation (`Docs/03_Advanced/02_Kernels.md`, "Built-in Algorithms").

### Generic kernels across assemblies

A library can launch kernels from public generic methods, and applications can call
them with their own type arguments:

```csharp
// Library
public static T[] Run<T>(AcceleratorStream stream, T[] values, T factor)
    where T : unmanaged, INumber<T> { /* ... stream.Launch(..., Kernels.Scale(...)) */ }

// Application
Scaler.Run(stream, values, 2f);
```

The library's build describes, in its assembly, which kernels each public generic
method launches with which type arguments. The build of an application that
references it compiles the kernels for the type arguments the application passes and
registers them; the library's dispatch code launches them. This works through chains
of generic methods and libraries, as long as every assembly is built with ILGPU.
Kernels that other assemblies compile must be methods: in a library, an inline lambda
or a local function used as a kernel with the type arguments of a method that other
assemblies can call is error `ILGPU1012`. Such methods are public methods of public
types, protected methods of types that other assemblies can derive from, and any
non-private method when the assembly declares `InternalsVisibleTo`.
A kernel launched this way can have at most 13 parameters in a one-dimensional launch
(fewer in multidimensional launches), because the launchers that other assemblies
register are `Action` delegates; more parameters are error `ILGPU1013` in the library.
Type arguments are registered per kernel instantiation, including type arguments that do
not occur in the kernel's parameters.
A referenced assembly's summary that cannot be read, or a launch in it that the build
cannot instantiate (for example because the library was built with another ILGPU
version), is warning `ILGPU1015` or `ILGPU1014`; rebuild the library.
Only type arguments cross assembly boundaries: delegates passed by other assemblies
cannot be traced, so in a library a launching method that captures a delegate
parameter, or a method forwarding one to it, must not be visible to other assemblies
(error `ILGPU1111`; see the kernel documentation on lambdas and delegates).
Executables (an `OutputType` of `Exe` or `WinExe`) are not called by other
assemblies: their builds describe no methods, and their public methods are treated
like internal ones.

A launch site that no closed type argument reaches and that no public method of a
library leads to, for example in an internal method nothing calls, produces warning
`ILGPU1001`.
Launching it throws a `NotSupportedException` that names the missing type arguments,
as does calling a library with type arguments from an assembly that is not built
with ILGPU. Calls through reflection or `dynamic` are not visible to the build.
Libraries can set `ILGPUWarnOnOpenPublicEntryPoints` to list every public method
through which other assemblies could reach a kernel launch with their own type
arguments.

## CLI Equivalent

The MSBuild integration invokes the same command you can run manually:

```bash
ilgpuc build \
  --compile-items src/Program.cs src/Shaders.cs \
  --references /path/to/ILGPU.dll ... \
  --output-dir obj/Debug/net10.0/ilgpu/ \
  --project-dir /path/to/project/ \
  --output-type Exe \
  -b CPU
```

`--output-type` takes the project's `OutputType`. Executables (`Exe` or `WinExe`) are
not called by other assemblies, so their public methods are treated like internal
ones; any other output type, or none, is a library.

Use `ilgpuc build --help` for all available options.

## Troubleshooting

- **No kernels found**: If your source files have no `stream.Launch()` calls marked with `[ReplaceWithLauncher]`, the tool writes an empty manifest and exits cleanly. No files are swapped.
- **Build errors in rewritten code**: Check `obj/.../ilgpu/rewritten/` to see the rewritten source. The `#line` directives map errors back to original source locations.
- **Response file contents**: Inspect `obj/.../ilgpu/args.rsp` to see exactly what arguments are passed to `ilgpuc`.
- **Incremental builds**: The `ILGPUKernelCompile` target is skipped when no source file, reference, generator input, project file or ILGPUC binary (with the ILGPU assembly next to it, or the files in `ILGPUCompilerToolFiles`) changed and the response file is unchanged. The response file is rewritten only when its contents change, so changing a property that `ilgpuc` reads, such as `DefineConstants`, `ILGPUBackend`, `ILGPUBackendOptions` or `ILGPUCompilationOptions`, reruns the tool, also when it is set on the command line with `-p:`.
- **`ILGPU1007`, the project does not compile**: `ilgpuc` compiles the project itself to find its kernels. The first errors are reported with their locations. If `csc` builds the project without them, `ilgpuc` sees it differently, for example because the project uses language features newer than the C# version `ilgpuc` supports, or because a source generator could not be run (`ILGPU1009`).
- **Warnings as errors**: ILGPU's warnings, such as `ILGPU1001` or `ILGPU1210`, are build warnings that `ilgpuc` prints. With `TreatWarningsAsErrors=true` they fail the build, since the targets add their IDs to `MSBuildWarningsAsErrors`; the warnings of other tools stay as they are. `NoWarn` and `WarningsNotAsErrors` apply to them like to compiler warnings. Set `MSBuildTreatWarningsAsErrors` to `false` to keep them as warnings. MSBuild reads these settings when it evaluates the project, before the package's targets have seen a `Directory.Build.targets`: set `TreatWarningsAsErrors` in the project file, a `Directory.Build.props` or on the command line.

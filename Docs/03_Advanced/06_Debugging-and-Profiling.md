The `CPUAccelerator` runs kernels on the host, which makes it the easiest way to test kernels without a GPU.
It does not run the IL of a kernel, though: like for every other accelerator, `ilgpuc` compiles each kernel into code
for the accelerator, which on the CPU is C# code that runs several threads in the lanes of SIMD vectors
(`--simd-width`).
A debugger therefore steps through this generated code, unless the kernels are compiled with
`--debug-symbols Default` (or `--debug`): the C# code of CPU kernels then maps its statements to the source lines of the
kernel with `#line` directives, so that a debugger shows these lines when it steps through a CPU kernel; the local
variables of the kernel cannot be inspected by their names.
The directives name the full paths of the source files; like the other source paths of the project, builds that map
paths with `PathMap`, such as builds with `ContinuousIntegrationBuild`, store them as mapped paths (`/_/...`) in the
debug information, so a debugger only finds the files through a mapping back to their location, such as Source Link.
A `#line` directive cannot name a path that contains a quote (`"`), so the statements of source files with such paths
are not mapped.

Assertions (`Debug.Assert`, `Debug.Fail` and `Trace.Assert`) are not checked in kernels on any backend, including the
CPU accelerator, and kernels compiled with assertions enabled are reported with warning `ILGPU1221` (see
[Kernels](02_Kernels.md#general-information)).

Kernels on the GPU backends do not carry source-line debugging information, so profilers cannot link their insights to
the source lines of a kernel.
The `--debug` option of `ilgpuc` compiles kernels for debugging: it turns off optimizations
(`--optimization-level O0`) and enables assertions (`--assertions`), device output (`--io-operations`, see below) and
debug symbols (`--debug-symbols Default`), for instance in the project file:

```xml
<PropertyGroup>
  <ILGPUCompilationOptions>--debug</ILGPUCompilationOptions>
</PropertyGroup>
```

Methods are inlined into the kernels that call them by default, unless they are marked with
`[MethodImpl(MethodImplOptions.NoInlining)]` or call themselves; `--inline Conservative` only inlines small methods
and methods marked with `[MethodImpl(MethodImplOptions.AggressiveInlining)]`.

*Note that the inspection of variables, registers, and global memory on GPU hardware is currently not supported.*

## Named Kernels

ILGPUC names the entry point of each generated kernel after the .NET method of the kernel: `method_<name>_<id>`, where
`<id>` makes the name unique among the methods of the generated source. Characters that are not valid in identifiers of
the target language are replaced by `_`. Multiple kernels therefore have different names, which simplifies profiling and
debugging; ILGPUC has no option to set a custom name.

## PrintF-Like Debugging

Kernels can write values to the console output with `Interop.Write` and `Interop.WriteLine`. This is especially useful
for device-specific concurrency problems that need to be analyzed without changing environment settings. Both accept
(very) basic .Net-like format strings of the form `Test output {0} and test output {1}`, whose arguments must be
`bool`, `char`, enum, integer, floating-point or native integer values:

```c#
Interop.WriteLine("Test output {0} and test output {1}", 1.5f, -45);
```

Each backend writes the output in its own way:
- Cuda, ROCm and OpenCL pass it to the `printf` function of the device, whose output the driver writes to the console.
- Metal writes it through `os_log`, which requires Metal 3.2 (macOS 15 or later); kernels that write output fail to
  compile for older Metal versions. These kernels are compiled with logging enabled (`-fmetal-enable-logging`), and the
  accelerator writes their messages to the console once their command buffers have completed. Metal keeps at most
  32767 messages per command buffer, that is per kernel launch, and silently drops the rest. Virtual Metal devices,
  such as the Apple Paravirtual device of macOS virtual machines (including GitHub's macOS runners), cannot create the
  log state that carries the output, so it is lost there: the accelerator traces a warning once, and
  `MetalAccelerator.SupportsDeviceOutput` returns `false`.
- The CPU accelerator writes the output of every active lane with `Console.Write`, formatted with the invariant
  culture.

The formatting differs between the CPU and the GPU backends. The GPU backends use the `printf` conversion of each
argument type: they write `bool` values as `0` and `1` and floating-point values with six decimal places (`%f`), so
the line above becomes `Test output 1.500000 and test output -45`. The CPU uses the formatting of .Net and writes
`True`, `False` and `Test output 1.5 and test output -45`. All backends write `char` values as numbers, enum values as
the numbers of their underlying types (where .Net writes the names of their members) and native integers as 64-bit
integers. Structures and vectors cannot be written: the build rejects them with error `ILGPU1200`.

Note that this functionality is disabled by default: kernels drop all device output unless they are compiled with IO
operations enabled. Enable them with the `--io-operations` (or `--debug`) option of `ilgpuc`, for instance with
`<ILGPUCompilationOptions>--io-operations</ILGPUCompilationOptions>` in the project file; `--release` disables them.
Be sure to remove this option if you want to get the best runtime performance.

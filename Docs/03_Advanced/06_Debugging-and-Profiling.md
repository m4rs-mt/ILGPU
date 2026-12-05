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
(`--optimization-level O0`) and enables assertions (`--assertions`), device output (`--io-operations`, which has no
effect yet, see below) and debug symbols (`--debug-symbols Default`), for instance in the project file:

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

PR [#401](https://github.com/m4rs-mt/ILGPU/pull/401) added support for using either the .Net function name or a custom
name as the entry point for each Cuda/OpenCL kernel. This simplifies profiling and debugging because multiple kernels
then have different names.

*Note that custom kernel names have to consist of ASCII characters only. Other characters will be automatically mapped
to '_' in the assembly code.*

## PrintF-Like Debugging

Cuda and OpenCL provide the ability to print/output basic values into the console output stream for debugging. This is
especially useful for device-specific concurrency problems that need to be analyzed without changing environment
settings. Starting with [v0.10.0](https://github.com/m4rs-mt/ILGPU/releases/tag/v0.10.0), ILGPU provides platform
independent support for `Interop.Write` and `Interop.WriteLine` that accept (very) basic .Net-like format specifiers of
the form `Test output {0} and test output {1}`.

This string can be formatted to `Test output 1.0 and test output -45` using:

```c#
Interop.Write("Test output {0} and test output {1}", 1.0, -45);
```

Note that this functionality is enabled by default when a `Debugger` is attached to the application. For this to work
without the Debugger, or in Release mode, call the `.IOOperations()` method of `Context.Builder`. Be sure to remove this
flag if you want to get the best runtime performance.

## Optimizations and Compile Time

ILGPU compiles kernels when a project is built: the IL frontend of `ilgpuc` translates the IL of every kernel and of the
methods it calls into an SSA-based intermediate representation (IR), a set of transformations optimizes the IR, and a
backend generates the code for the target accelerator (see [Kernels](02_Kernels.md#loading-and-launching-kernels)).
The `--parallel` option of `ilgpuc` compiles the kernels of a project concurrently.

The global optimization process can be controlled with the `--optimization-level` (`-opt`) option of `ilgpuc`, for
instance in the project file:

```xml
<PropertyGroup>
  <ILGPUCompilationOptions>-opt O2</ILGPUCompilationOptions>
</PropertyGroup>
```

If the optimization level is not explicitly specified, the level is `O1`.
`O0` only runs the transformations that the backends require.
The `O2` level uses additional transformations that increase compile time but yield potentially better GPU code.
The `--release` option selects `O2` and the `--debug` option selects `O0`.

Programs that call the compiler API of ILGPUC directly pass these options in its `CompilationProperties`
(`OptimizationLevel`, `MathMode`, `FusedMultiplyAddMode`, ...).
Its defaults differ from those of `ilgpuc`: they emit debug symbols and enable assertions and IO operations.

## Backends

A backend generates the code of the kernels for one type of accelerator: CUDA C++ for Cuda, HIP for ROCm, OpenCL C for
OpenCL, the Metal Shading Language for Metal and C# for the CPU accelerator.
The `ILGPUBackend` property of the project selects the backends to compile the kernels for (`CPU` by default), for
instance `<ILGPUBackend>CPU;Metal</ILGPUBackend>`; options of the backends, such as `--simd-width` of the CPU backend,
are passed in the `ILGPUBackendOptions` property (see [Kernel Build Integration](../../Src/ILGPUC/build/README.md)).

With `<ILGPUCompile>true</ILGPUCompile>`, the build runs the native compilers of the GPU backends (nvcc, hipcc, the
OpenCL compiler or the Metal compiler) and embeds the native binaries of the kernels.
Cuda and ROCm kernels require these binaries; OpenCL and Metal kernels can also embed their source, which the runtime
compiles when it loads the kernel.
The C# code of CPU kernels is compiled together with the project.

## Loading Compiled Kernels

The build generates a `CompiledKernel` class for every kernel and backend and registers it for its accelerator type.
An accelerator loads the compiled kernels of its type when it is created, and the rewritten launches call the compiled
kernels (see [Inspecting Compiled Kernels](02_Kernels.md#inspecting-compiled-kernels)).
Kernels therefore do not have to be compiled, loaded or disposed manually.

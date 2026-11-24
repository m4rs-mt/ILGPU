# ILGPUC

ILGPU's AOT compiler toolchain. Compiles GPU kernels at MSBuild time and emits real `CompiledKernel` classes the C# compiler sees instead of your `stream.Launch(...)` lambdas.

## Install

```xml
<ItemGroup>
  <PackageReference Include="ILGPUC" Version="2.0.0-beta1" />
</ItemGroup>
```

ILGPUC declares `ILGPU` (the runtime library) as a transitive dependency, so a single `<PackageReference>` gives the consumer both:

- a runtime reference to `ILGPU.dll` (for `ArrayView<T>`, `Index1D`, `Stream.Launch`, ...)
- the build-time AOT toolchain (`build/` + `tools/` auto-imported by NuGet)

For runtime-only consumption (no AOT, kernels JITted by the GPU runtime at first use), reference `ILGPU` directly:

```xml
<PackageReference Include="ILGPU" Version="2.0.0-beta1" />
```

No additional `<Import>` is needed in either case. The bundled MSBuild integration runs before `CoreCompile` and:

1. Scans `@(Compile)` for `stream.Launch(...)` call sites
2. Compiles each kernel through ILGPUC's IL frontend → IR → optimizer → backend
3. Rewrites the launch site to call the compiled kernel directly
4. Hands `csc` the rewritten sources

Original source files on disk are never modified. `#line` directives map debugger steps back to the original code.

## Configuration

Set in any `<PropertyGroup>` in the consumer's csproj. All optional.

| Property                  | Default | Description                                                                                  |
|---------------------------|---------|----------------------------------------------------------------------------------------------|
| `ILGPUBackend`            | `CPU`   | Target backend(s). Examples: `CPU`, `Metal`, `Cuda`, `CPU Metal`                             |
| `ILGPUBackendOptions`     | *(empty)* | Extra flags. Example: `--simd-width 16`                                                    |
| `ILGPUCompilationOptions` | *(empty)* | Compiler flags. Example: `-opt O2`                                                         |
| `ILGPUCompile`            | `false` | When `true`, ILGPUC invokes the native toolchain (nvcc/hipcc/ocloc/xcrun) and embeds binaries |
| `ILGPUCompilerServices`   | *(empty)* | Semicolon-delimited list of remote `ILGPUC.CompilerService` URLs                           |
| `ILGPUCompilerTool`       | *(auto)* | Override the resolved tool path. Auto-resolves to a per-RID R2R native exe or a JIT fallback |

## OpenCL Targets

`--opencl-target` (pass it with `ILGPUBackendOptions`) selects the OpenCL devices the
kernels are compiled for. Several targets can be given at once.

| Target | Sub-group size | Sub-group functions | Native compiler |
|--------|----------------|---------------------|-----------------|
| `source` (default) | picked by the driver, at least 8 | Intel | none: the driver builds the OpenCL C source |
| `intel` | 16, required from the compiler | Intel | `ocloc` |
| `amd` | 64 (wavefronts of GCN and CDNA GPUs) | Khronos | `clang` (SPIR-V) |
| `amd32` | 32 (wavefronts of RDNA GPUs) | Khronos | `clang` (SPIR-V) |

The `intel`, `amd` and `amd32` targets compile warp code for one sub-group size.
When the accelerator loads a kernel that uses sub-groups, it checks that the device
runs it in sub-groups of that size and skips the kernel otherwise: for example, an
`amd` kernel on an RDNA GPU, which AMD OpenCL drivers run in wavefronts of 32. Shuffle
kernels of the AMD targets also require `cl_khr_subgroup_shuffle` and
`cl_khr_subgroup_shuffle_relative`. Shuffle kernels of the `source` and `intel` targets,
including group scans, use the Intel shuffles of `cl_intel_subgroups`, which AMD drivers
do not provide: use `amd` or `amd32` for AMD GPUs.

The `amd` and `amd32` targets have not been run on AMD hardware.

```xml
<PropertyGroup>
  <ILGPUBackend>OpenCL</ILGPUBackend>
  <ILGPUBackendOptions>--opencl-target amd32</ILGPUBackendOptions>
</PropertyGroup>
```

## Performance

ILGPUC ships with ReadyToRun-precompiled native binaries for `osx-arm64`, `linux-x64`, and `win-x64`. The MSBuild targets file picks the right binary for your host RID automatically. Other RIDs fall back to the framework-dependent JIT DLL — same correctness, ~200 ms slower per build. To override:

```xml
<PropertyGroup>
  <ILGPUCompilerTool>dotnet "/path/to/your/ILGPUC.dll" </ILGPUCompilerTool>
</PropertyGroup>
```

## More

- Project page: <http://www.ilgpu.net>
- Samples: <https://github.com/m4rs-mt/ILGPU/tree/master/Samples>
- License: University of Illinois Open Source License (see `LICENSE.txt`)

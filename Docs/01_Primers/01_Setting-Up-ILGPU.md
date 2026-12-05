# What is ILGPU

ILGPU provides an interface for programming GPUs that uses a sane programming language, C#.
ILGPU takes your normal C# code (perhaps with a few small changes) and, when you build your project,
compiles it into CUDA C++, HIP (ROCm), OpenCL C, Metal, or C# code for the CPU. This combines all the
power, flexibility, and performance of CUDA / OpenCL with the ease of use of C#.

# Setting up ILGPU.

This tutorial is a little different now because we are going to be looking at ILGPU V2.

ILGPU should work on any 64-bit platform that .Net supports. I have even used it on the inexpensive nvidia jetson nano
with pretty decent cuda performance.

ILGPU V2 finds and compiles the kernels of a project in its C# source files, so I will be sticking to C# in these
tutorials.

### High level setup steps.

If enough people care I can record a short video of this process, but I expect this will be enough for most programmers.

1. Install the most recent [.Net SDK](https://dotnet.microsoft.com/download/visual-studio-sdks) for your chosen
   platform (ILGPU V2 needs .NET 10 or newer).
2. Create a new C# project, e.g. with `dotnet new console`.
3. Add the ILGPUC package: `dotnet add package ILGPUC`. It brings the ILGPU runtime package and the
   MSBuild integration that compiles your kernels with the ILGPU compiler (`ilgpuc`) when you build.
4. Choose the backends to compile kernels for in the project file, e.g.
   `<PropertyGroup><ILGPUBackend>CPU;OpenCL</ILGPUBackend></PropertyGroup>` (the default is `CPU`); every launch
   then runs the kernel compiled for the accelerator of its stream.
   Cuda and ROCm kernels must be compiled to binaries when you build, which needs nvcc or hipcc (or an ILGPUC compiler
   service, `ILGPUCompilerServices`): set `<ILGPUCompile>true</ILGPUCompile>` next to
   `<ILGPUBackend>Cuda</ILGPUBackend>` or `<ILGPUBackend>ROCm</ILGPUBackend>`.
   Without it, creating a Cuda or ROCm accelerator fails with a `NotSupportedException`.
5. ??????
6. Profit

# More Info

If you would like more info about GPGPU I would recommend the following resources.

* [The Cuda docs](https://developer.nvidia.com/about-cuda) / [OpenCL docs](https://www.khronos.org/opencl/)
* [An Introduction to CUDA Programming - 5min](https://www.youtube.com/watch?v=kIyCq6awClM)
* [Introduction to GPU Architecture and Programming Models - 2h 14min](https://www.youtube.com/watch?v=uvVy3CqpVbM)

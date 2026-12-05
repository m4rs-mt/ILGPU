# ILGPU
[![CI](https://github.com/m4rs-mt/ILGPU/actions/workflows/ci.yml/badge.svg?style=flat&branch=master&event=push)](https://github.com/m4rs-mt/ILGPU/actions/workflows/ci.yml?query=branch%3Amaster+event%3Apush)
[![](https://img.shields.io/nuget/v/ilgpu?style=flat&label=release)](https://www.nuget.org/packages/ilgpu/latest)
[![](https://img.shields.io/nuget/vpre/ilgpu?style=flat&label=pre-release)](https://www.nuget.org/packages/ilgpu/absoluteLatest)

ILGPU is an ahead-of-time compiler for high-performance GPU programs written in .Net-based languages: it compiles the
kernels of a project when the project is built.
ILGPU is entirely written in C#.
It offers the flexibility and the convenience of C++ AMP on the one hand and the high performance of Cuda programs on the other hand.
Functions in the scope of kernels do not have to be annotated (default C# functions) and are allowed to work on value types.
All kernels (including all hardware features like shared memory and atomics) can be executed and debugged on the CPU using the integrated multi-threaded CPU accelerator.

# Algorithms

Real-world applications typically require a standard library and a set of standard algorithms that "simply work".
ILGPU meets these requirements by offering a set of auxiliary functions and algorithms for kernels, such as reductions,
prefix sums and radix sorts within groups and warps (`Group.Reduce`, `Group.InclusiveScan`, `Group.RadixSort`,
`Warp.Reduce`, ...).
The host-side algorithms of ILGPU that launch kernels of their own, such as `stream.Initialize`, are not compiled by
ILGPUC yet: they throw a `KernelNotCompiledException`.
The CPU accelerator support is especially useful for kernel debugging.

# Community
[![Discord](https://img.shields.io/discord/511598552179539988?label=ILGPU)](https://discord.gg/X6RBCff)

The ILGPU community provides immediate help, feedback and suggestions via Discord ASAP.
Log on to the server and you can get started right away.

There are weekly *talk-to-dev* meetings on the Discord server.
Don't hesitate to join the meeting if you have any questions or suggestions or just want to talk to one of the contributors.
Check out the *welcome* channel on our Discord server for more information.

# ILGPU Samples

The sample projects demonstrate the basic usage of ILGPU to help you get started with high performance GPU programming.

# Build Instructions

ILGPU requires a .NET 10.0 SDK toolchain.

Use the provided solution (`Src/ILGPU.sln`) to build the ILGPU libs and the `ilgpuc` compiler
in the desired configurations (Debug/Release).

# Tests

Sometimes the XUnit test runner stops execution when all tests are run in parallel.
This is not a problem related to the internal tests, but a known XUnit/Visual Studio problem.
If the tests stop unexpectedly, you can simply run the remaining tests again to continue working.

Note: The tests in `Src/ILGPUC.Tests` skip the test cases of backends whose native compilers or devices are not
available, such as the Cuda test cases without a Cuda-capable device.

# Related Information
* ILGPU Homepage (www.ilgpu.net)
* Latest ILGPU Samples (https://github.com/m4rs-mt/ILGPU/tree/master/Samples)
* Latest ILGPU Documentation (https://github.com/m4rs-mt/ILGPU/tree/master/Docs)
* Nuget (https://www.nuget.org/packages/ILGPU)
* Release (https://github.com/m4rs-mt/ILGPU/releases/)

# Symbols

Symbols for ILGPU can be [loaded in VS2022](https://docs.microsoft.com/en-us/visualstudio/debugger/specify-symbol-dot-pdb-and-source-files-in-the-visual-studio-debugger).
Ensure that the built-in `NuGet.org Symbol Server` is enabled.

# Source Link

ILGPU also provides Source Link support for a better debugging experience. Make sure `Enable Source Link support` is activated in [VS2022 options](https://docs.microsoft.com/en-us/visualstudio/debugger/general-debugging-options-dialog-box).

# General Contribution Guidelines

* Make sure that you agree with the general coding style (in terms of braces, whitespaces etc.).
* Make sure that ILGPU compiles without warnings in all build modes (Debug and Release).

# References

* Parallel Thread Execution ISA 7.0
    - NVIDIA
* A Graph-Based Higher-Order Intermediate Representation
    - Roland Leissa, Marcel Koester, and Sebastian Hack
* Target-Specific Refinement of Multigrid Codes
    - Richard Membarth, Philipp Slusallek, Marcel Koester, Roland Leissa, and Sebastian Hack
* Code Refinement of Stencil Codes
    - Marcel Koester, Roland Leissa, Sebastian Hack, Richard Membarth, and Philipp Slusallek
* Simple and Efficient Construction of Static Single Assignment Form
    - Matthias Braun, Sebastian Buchwald, Sebastian Hack, Roland Leissa, Christoph Mallon and Andreas Zwinkau
* A Simple, Fast Dominance Algorithm
    - Keith D. Cooper, Timothy J. Harvey and Ken Kennedy
* Identifying Loops In Almost Linear Time
    - G. Ramalingam

# License information

ILGPU is licensed under the University of Illinois/NCSA Open Source License.
Detailed license information can be found in LICENSE.txt.

Copyright (c) 2016-2026 ILGPU Project. All rights reserved.

Originally developed by Marcel Koester.

## License information of required dependencies

Different parts of ILGPU require different third-party libraries.
* ILGPU Dependencies
    - System.Numerics.Tensors
    (https://www.nuget.org/packages/System.Numerics.Tensors)
* ILGPUC Dependencies
    - Microsoft.CodeAnalysis.CSharp
    (https://www.nuget.org/packages/Microsoft.CodeAnalysis.CSharp)
    - Microsoft.CodeAnalysis.CSharp.Workspaces
    (https://www.nuget.org/packages/Microsoft.CodeAnalysis.CSharp.Workspaces)
    - System.CommandLine
    (https://www.nuget.org/packages/System.CommandLine)

Detailed copyright and license information of these dependencies can be found in
LICENSE-3RD-PARTY.txt.

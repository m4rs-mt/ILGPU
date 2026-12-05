The default math functions in .Net are realized with static methods from the `Math` class.
However, many operations work on doubles by default (like `Math.Sin`) and there is often no float overload.
This causes many floating-point operations to be performed on 64-bit floats, even when this precision is not required.
.Net Core and .Net Standard compatible frameworks ship the `MathF` class to overcome this limitation.
ILGPU offers the `XMath` class that has support for all common 32-bit float and 64-bit float math operations.
Using the 32-bit overloads ensure that the operations are performed on 32-bit floats on the GPU hardware.

### Half Precision

Kernels use the 16-bit floating-point type `System.Half` of .Net.
The former `ILGPU.Half` type and its `HalfExtensions` have been removed: replace `ILGPU.Half` by `System.Half`
(`using System;`) and the `HalfExtensions` methods by the corresponding `System.Half` members or `XMath` overloads.
The operators, conversions, constants, comparisons, classification predicates and math functions of `System.Half`
compile in kernels and match the host, including the handling of NaN and signed zeros (except for the explicit
conversions to integer types, see below).
This includes generic math over the numeric interfaces (for instance `Half.CreateSaturating`) and the vector types
`Float16x2`, `Float16x4` and `Float16x8`.

The `XMath` class offers `Half` overloads of its math functions (`XMath.Sin`, `XMath.Sqrt`, `XMath.Pow`, ...).
They evaluate in 32-bit floating point on every backend and round the result to `Half` like `System.Half` does on the
host.
The same applies to the arithmetic operators and the math functions of `System.Half`.

Kernels that use `Half` require a device with 16-bit floating-point support (`Capabilities.Float16`).
The explicit conversions from `Half` to integer types (`(int)half`) are the conversions of the device: NaN and values
outside the range of the integer type are only saturated if the device does so.
Use the generic conversions (`int.CreateSaturating(half)`, `Half.ConvertToInteger<T>`) for portable saturation: they
saturate on all backends, NaN converts to 0.
`nint.CreateSaturating(half)` is a known exception: it compiles the framework conversion to `nint`, which saturates NaN
and infinities only on devices whose conversion does (Metal converts them to 0).
Use `Half.ConvertToInteger<nint>(half)` instead.

A member of `System.Half` without a kernel implementation, such as the conversions to and from `decimal`, `Int128` and
`UInt128`, is reported as a compile error that names the member.

### Fast Math

Fast-math can be enabled with the `--math Fast` option of `ilgpuc`, for instance in the project file (programs that
call the compiler API of ILGPUC directly set `MathMode.Fast` in its `CompilationProperties`):

```xml
<PropertyGroup>
  <ILGPUCompilationOptions>--math Fast</ILGPUCompilationOptions>
</PropertyGroup>
```

The fast math modes (`--math Fast` and `--math Fast32BitOnly`) allow the compiler to simplify floating-point
expressions in ways that change their rounding or the sign of zero results, such as combining constants of nested
additions, and make `XMath.FastMath` return `true` in kernels.
On Metal, they also enable the fast math of the Metal compiler, which approximates divisions and uses the fast variants
of the math functions.
Without a fast math mode, the Metal compiler runs without fast math, and Metal kernels divide `Half` values by
constants with correct rounding instead of multiplying with the rounded reciprocal of the constant, so that `Half`
quotients match `System.Half` on the host.
On ROCm, the fast math modes pass `-ffast-math` to hipcc, and on OpenCL, they pass `-cl-fast-relaxed-math` to the
offline compiler and to the runtime compilation of the kernel.
On Metal, ROCm and OpenCL, this fast math also assumes that there are no NaNs, infinities or signed zeros: checks
like `float.IsNaN(x)` may fold to false, and `Math.Min` and `Math.Max` may return the other operand instead of a NaN
operand (for instance 1 for `Math.Max(float.NaN, 1f)`).
On CUDA, `--use_fast_math` keeps NaNs and infinities.

The logarithm to a base (`Math.Log(x, newBase)`) returns `NaN` for a base of 1 and for a base of 0 or +infinity unless
the value is 1, as in .NET.
Kernels select this result by comparing the base with 1, 0 and infinity, which the fast math modes may remove, as they
let the compiler assume that no value is `NaN` or infinite.
The result for these degenerate bases is therefore only guaranteed if fast math is off.

On CUDA and ROCm, the fast math modes also flush float denormals to zero, as `--ftz` (`EnableMathFlushToZero`) does
in every math mode.
Apple GPUs flush float denormals to zero in every math mode, and the Metal compiler has no option to keep them
(measured on an Apple M4 Max).
Kernels can read `XMath.FlushToZero`, which is true in exactly these cases and whenever `--ftz` is set, and
`XMath.FastMath`, which is true in the fast math modes.

### Fused Multiply-Adds

By default, the native compilers of all GPU backends may fuse multiplications and additions into multiply-adds
for the best performance.
A fused multiply-add rounds once instead of twice, so an expression like `a * b - c * d` or `a / b - c * d` may differ
from the host in the last bit, and an infinite product may yield an infinity instead of the NaN of `inf - inf`.

To compute every operation like the host, turn fusion off with `--fma Off`, for instance in the project
file:

```xml
<PropertyGroup>
  <ILGPUCompilationOptions>--fma Off</ILGPUCompilationOptions>
</PropertyGroup>
```

or with `FusedMultiplyAddMode.Off` in the `CompilationProperties` of the compiler API.
This applies to all backends: CUDA kernels are compiled with `--fmad=false`, ROCm kernels with `-ffp-contract=off`,
OpenCL sources start with `#pragma OPENCL FP_CONTRACT OFF` and Metal sources with `#pragma STDC FP_CONTRACT OFF` (and
are compiled with `-ffp-contract=off`), and the pragmas also apply when the runtime compiles the embedded source.
On OpenCL, the fast math modes with `--fma Off` pass `-cl-no-signed-zeros -cl-finite-math-only` instead of
`-cl-fast-relaxed-math`, which would allow the runtime compiler of the device to use `mad`; this has not been checked
on OpenCL devices yet.

CPU kernels never fuse multiplications and additions: they are C# code compiled by the .NET JIT, which does not
fuse floating-point operations, so they match the host in both modes.

### Integer Overflow

Unchecked C# integer arithmetic wraps around on overflow, but the languages that the GPU backends compile to leave
signed overflow undefined.
By default, the native compilers of all GPU backends may therefore assume that additions, subtractions,
multiplications, negations and left shifts never overflow, which helps them to optimize loops and index computations.
A kernel whose arithmetic overflows may then compute different results than the host: for instance,
`x + int.MaxValue < x` may be folded to `false`, and `-x > 0` may be true for `int.MinValue`.
This also applies to `uint` and `ulong` arithmetic, such as hashes, as unsigned values are stored in signed variables.

To make integer arithmetic wrap around like on the host, use `--signed-overflow Wrap`, for instance in the project
file:

```xml
<PropertyGroup>
  <ILGPUCompilationOptions>--signed-overflow Wrap</ILGPUCompilationOptions>
</PropertyGroup>
```

or `SignedOverflowMode.Wrap` in the `CompilationProperties` passed to the compiler.
ROCm kernels are then compiled with `-fwrapv`, while CUDA, OpenCL and Metal sources compute these operations in the
unsigned type of the same size (in 32 bits for smaller types) and convert the result back, which also applies when the
runtime compiles the embedded source.
Without the assumption that overflow cannot happen, the native compilers may generate slower code for index
computations.

CPU kernels always wrap around: they are C# code, so they match the host in both modes.

### Forced 32-bit Math

Your kernels might rely on third-party functions that are not under your control.
These functions typically depend on the default .Net `Math` class, and thus, work on 64-bit floating-point operations.
You can force the use of 32-bit floating-point operations in all cases with the `--math Fast32BitOnly` option of
`ilgpuc` (or `MathMode.Fast32BitOnly` in the `CompilationProperties` of the compiler API):

```xml
<PropertyGroup>
  <ILGPUCompilationOptions>--math Fast32BitOnly</ILGPUCompilationOptions>
</PropertyGroup>
```

Caution: All doubles will be considered as floats to circumvent issues with third-party code.
However, this also affects the address computations of array-view elements.
Avoid the use of this flag unless you know exactly what you are doing.

### NaN Constants

CUDA, ROCm, OpenCL and Metal kernels write a NaN constant, such as `float.NaN`, as the `NAN` macro of their language.
Its bits can differ from those of the .Net constant: `float.NaN` has the sign bit set (`0xFFC00000`), while the `NAN`
of Metal, for instance, has it clear (`0x7FC00000`).
The value is a NaN either way, so arithmetic and comparisons are not affected.
Only code that looks at the bits sees the difference, such as `BitConverter.SingleToInt32Bits` or a compare-exchange of
floats, which compares bits.
The bits of a NaN that an operation computes depend on the device as well, as they do on the host.

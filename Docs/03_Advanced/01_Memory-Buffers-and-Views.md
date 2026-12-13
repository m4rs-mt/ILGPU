## Memory Buffers

`MemoryBuffer` represent allocated memory regions (allocated arrays) of a given value type on specific accelerators.
Data can be copied to and from any accelerator using the copy operations of accelerator streams.
ILGPU supports linear, 2D and 3D buffers (`MemoryBuffer1D`, `MemoryBuffer2D` and `MemoryBuffer3D`), which streams
allocate with `Allocate1D`, `Allocate2DDenseX`, `Allocate3DDenseXY` and similar methods.

Note that `MemoryBuffers` *should be* disposed manually and cannot be passed to kernels; only views to memory regions
can be passed to kernels.
Should be refers to the fact that all memory buffers will be automatically released by either the `GC` or disposing the
parent `Accelerator` instance in ILGPU. However, it is **highly recommended** to dispose buffer instances manually in
order to have explicit and immediate control over all memory allocations on a GPU device.

```c#
class ...
{
    public static void MyKernel(Index1D index, ...)
    {
        // ...
    }

    static void Main(string[] args)
    {
        using var context = Context.CreateDefault();
        using var accelerator = ...;

        // Allocate a memory buffer on the current accelerator device.
        using (var buffer = accelerator.DefaultStream.Allocate1D<int>(1024))
        {
            ...
        } // Dispose the buffer after performing all operations
    }
}
```

## Array Views

`ArrayViews` realize views to specific memory-buffer regions.
Views comprise pointers and length information.
They can be passed to kernels and simplify index computations.

Similar to memory buffers, there are linear views (`ArrayView<T>`) and specialized views for 1D, 2D and 3D scenarios
with a stride that defines their memory layout (`ArrayView1D<T, TStride>`, `ArrayView2D<T, TStride>` and
`ArrayView3D<T, TStride>`).

Accesses on `ArrayViews` in host code are bounds-checked via `Trace` assertions.
In kernels, these checks are not performed on any backend, so accessing an element outside of a view is undefined
behavior (see [Kernels](02_Kernels.md#general-information)).

```c#
class ...
{
    static void MyKernel(Index1D index, ArrayView<int> view1, ArrayView<float> view2)
    {
        ConvertToFloatSample(
            view1.SubView(0, view1.Length / 2),
            view2.SubView(0, view2.Length / 2));
    }

    static void ConvertToFloatSample(ArrayView<int> source, ArrayView<float> target)
    {
        for (long i = 0, e = source.Length; i < e; ++i)
            target[i] = source[i];
    }

    static void Main(string[] args)
    {
        ...
        using (var buffer = accelerator.DefaultStream.Allocate1D<...>(...))
        {
            var mainView = buffer.View;
            var subView = mainView.SubView(0, 1024);
        }
    }
}
```

### Aligned Views

`AlignTo(alignmentInBytes)` and `AlignTo16()` to `AlignTo512()` split a view into a prefix and a main view, whose first
element is the first element of the view at an address aligned to the given number of bytes.
`AsAligned(alignmentInBytes)` asserts that a view starts at such an address, with the arithmetic of the split of
`AlignTo`: the assertion holds if no whole element lies in front of that address, also for empty views and for
elements whose size does not divide the distance to it (12-byte elements, for example).
Kernels do not check the assertion.
On the host and in kernels, the address is the one at which kernels see the view, so both split a view at the same
element:

- On the CPU, Cuda and ROCm, it is the native pointer of the buffer plus the offset of the view.
- On Metal, it is the GPU address of the buffer (`MTLBuffer.gpuAddress`) plus the offset of the view, not the CPU
  address of the buffer contents, from which it differs above the page size.
  Before macOS 13, which has no `gpuAddress`, the host falls back to the CPU address.
- On OpenCL, the host cannot see the device address of a buffer; it only knows that all buffers are aligned to
  `CL_DEVICE_MEM_BASE_ADDR_ALIGN` (at least 128 bytes on full-profile devices).
  The host computes the split from the offset of the view in its buffer up to that alignment and throws a
  `NotSupportedException` for larger alignments; kernels split views at any alignment.

### Optimized 32-bit and 64-bit Memory Accesses

All addresses on a 64-bit GPU system will be represented using 64-bit addresses under the hood.
The only difference between the accesses is whether you use a 32-bit or a 64-bit offset.
ILGPU differentiates between both scenarios: it uses 32-bit integer math in the case of 32-bit offsets in your program
and 64-bit integer math to compute the offsets in the 64-bit world. However, the actual address computation uses 64-bit
integer math.

When accessing views using 32-bit indices, the resulting index operation will be performed on 32-bit offsets for
performance reasons.
As a result, this operation can overflow when using a 2D 32-bit based `Index2D`, for instance.
If you already know, that your offsets will not fit into a 32-bit integer, you have to use 64-bit offsets in your
kernel.

If you rely on 64-bit offsets, the emitted indexing operating will be slightly more expensive in terms of register usage
and computational overhead (at least conceptually). The actual runtime difference depends on your kernel program.

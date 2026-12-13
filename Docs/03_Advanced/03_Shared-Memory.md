ILGPU supports `static` shared memory in explicitly grouped kernels.
Shared memory is limited to `statically known` allocations which have a known size at compile time of the kernel:
the number of elements passed to `Group.GetSharedMemory` must be a constant.
Allocations per thread or per warp of a group are sized for the largest group of the target accelerator.
Dynamically sized shared memory, as offered by earlier ILGPU versions, is not supported.

```c#
class ...
{
    static void SharedMemKernel(ArrayView<int> data)
    {
        // A single element in shared memory
        ref int counter = ref Group.GetSharedMemory<int>();

        // An array of 1024 elements in shared memory
        var staticMemory = Group.GetSharedMemory<int>(1024);

        // One element for every thread of the group
        var perThread = Group.GetSharedMemoryPerThread<int>();

        ...
    }

    static void ...(...)
    {
        using var context = Context.CreateDefault();
        using var accl = context.CreateCudaAccelerator(0);
        var stream = accl.DefaultStream;

        ...
        // Launch the kernel with explicit grid and group dimensions
        var config = new KernelConfig(gridDim: <UserGridDim>, groupDim: <UserGroupDim>);
        stream.Launch(in config, index => SharedMemKernel(buffer.View));
        ...
    }
}
```

`Group.GetSharedMemory2D` and `Group.GetSharedMemory3D` allocate 2D and 3D shared memory, and
`Group.GetSharedMemoryPerWarp` allocates one element for every warp of the group.
Each call site of these methods yields one buffer per group and kernel: every call of a helper method that allocates
shared memory returns the same buffer, also if the kernel calls the helper method more than once.

*Note that this feature is available on all accelerators.*

*On the CPU accelerator, a group runs in one SIMD call, so its groups hold at most as many threads as the vector width
of the device, and the kernels have to be compiled for that width (`--simd-width`), see
[Explicitly Grouped Kernels](02_Kernels.md#explicitly-grouped-kernels).*

// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: ArrayExecutionTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPUC;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using RoslynOptimizationLevel = Microsoft.CodeAnalysis.OptimizationLevel;

namespace ILGPUC.Tests.ExecutionTests;

public abstract class ArrayExecutionTests : ExecutionTestBase
{
    protected ArrayExecutionTests(ITestOutputHelper output, BackendType backend)
        : base(output, backend) { }

    [SkippableFact]
    public async Task SimpleArray_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/SimpleArray.cs",
            ["Kernels.SimpleArrayKernel"],
            ["3", "5", "7", "9"]);
    }

    /// <summary>
    /// Lookup tables in static fields are inlined with their contents: an
    /// ImmutableArray always, plain arrays with InlineMutableStaticArrays.
    /// </summary>
    [SkippableFact]
    public async Task StaticArrays_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/StaticArrays.cs",
            [
                "Kernels.PrimesKernel", "Kernels.EntriesKernel", "Kernels.GridKernel",
                "Kernels.EmptyGridKernel",
            ],
            [
                "8", "12", "20", "28",
                "10", "22", "36", "52",
                "100", "201", "302", "403",
                "50", "51", "52", "53",
            ],
            new CompilationProperties(ArrayMode: ArrayMode.InlineMutableStaticArrays));
    }

    /// <summary>
    /// An ImmutableArray lookup table is inlined with the default compilation
    /// properties, without InlineMutableStaticArrays.
    /// </summary>
    [SkippableFact]
    public async Task ImmutableStaticArray_IsInlinedByDefault()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/ImmutableStaticArray.cs",
            ["Kernels.PrimesKernel"],
            ["8", "12", "20", "28"]);
    }

    /// <summary>
    /// Lookup tables in static fields are emitted once as read-only data of the
    /// target: tables of several element types and sizes, one over the limit of the
    /// constant memory of CUDA, ROCm and OpenCL, structures, a multidimensional table,
    /// tables read in loops and in methods that are not inlined, and a table that is
    /// passed to such a method.
    /// </summary>
    [SkippableFact]
    public async Task StaticTables_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/StaticTables.cs",
            [
                "Kernels.LoopKernel", "Kernels.MixedKernel", "Kernels.StructKernel",
                "Kernels.GridKernel", "Kernels.LargeKernel", "Kernels.HelperKernel",
                "Kernels.EscapeKernel", "Kernels.SharedKernel", "Kernels.HalfKernel",
            ],
            [
                "85", "162", "239", "316",
                "1099511627727", "-2199023255248", "7010", "-6986",
                "1099511627787", "2199023255574", "3298534883361",
                "6123", "6223", "6323", "6423", "6523", "6623",
                "20001", "22992", "25983", "28974",
                "2", "4", "9", "16",
                "0", "0", "1", "5",
                "0", "28", "57", "89",
                "1.5", "2.5", "3.5", "1.5",
            ],
            new CompilationProperties(ArrayMode: ArrayMode.InlineMutableStaticArrays));
    }

    /// <summary>
    /// A table over the limit of the constant memory, two tables and a table in a
    /// recursion that are passed to methods that are not inlined. The CPU, Cuda and
    /// ROCm pass the arrays to the methods, Cuda and ROCm also pass the addresses of
    /// elements, and the CPU copies the table for every lane in that case, whereas Metal
    /// and OpenCL would copy 80,000 bytes for every thread and reject the kernel at
    /// compile time.
    /// </summary>
    [SkippableFact]
    public async Task StaticTablesPassedToHelpers_ProducesCorrectOutput()
    {
        Skip.If(
            Backend is BackendType.Metal or BackendType.OpenCL,
            "Copies of tables of more than 16 KiB per thread are compile errors");
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/StaticTablesPassedToHelpers.cs",
            [
                "Kernels.LargeKernel", "Kernels.TwoTablesKernel",
                "Kernels.RecursiveKernel", "Kernels.ElementKernel",
                "Kernels.HalfKernel", "Kernels.HalfHelperKernel",
            ],
            [
                "1499500", "5999000", "13498500", "23998000",
                "6", "23", "66", "155",
                "1", "5", "14", "30",
                "3004", "6025", "9046", "12067",
                "106", "105", "104", "103",
                "52", "197", "442", "787",
            ],
            new CompilationProperties(ArrayMode: ArrayMode.InlineMutableStaticArrays));
    }

    /// <summary>
    /// A method that is not inlined loads a static array and returns it: the return
    /// type of the method and the table agree on every target.
    /// </summary>
    [SkippableFact]
    public async Task ReturnedStaticTable_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/ReturnedStaticTable.cs",
            ["Kernels.ReturnedKernel"],
            ["2", "3", "4", "5"],
            new CompilationProperties(ArrayMode: ArrayMode.InlineMutableStaticArrays));
    }

    /// <summary>
    /// A table of 1.2 MB whose element is passed to a method that is not inlined:
    /// the CPU copies it for every SIMD lane, which the stack could not hold, so the
    /// copies live on the heap. The GPUs reject copies of more than 16 KiB per
    /// thread at compile time.
    /// </summary>
    [SkippableFact]
    public async Task LargeStaticTableCopies_ProducesCorrectOutput()
    {
        Skip.If(
            Backend is not BackendType.CPU,
            "Copies of tables of more than 16 KiB per thread are compile errors");
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/LargeStaticTableCopies.cs",
            ["Kernels.HugeKernel"],
            ["2003", "4017", "6031", "8045"],
            new CompilationProperties(ArrayMode: ArrayMode.InlineMutableStaticArrays));
    }

    /// <summary>
    /// Tables that kernels index directly and pass to methods that are not inlined:
    /// the direct loads and the pointer views of the methods use the same read-only
    /// data.
    /// </summary>
    [SkippableFact]
    public async Task StaticTablesIndexedAndPassed_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/StaticTablesIndexedAndPassed.cs",
            ["Kernels.IndexAndPassKernel", "Kernels.SharedKernel"],
            [
                "105", "135", "174", "224",
                "101", "104", "107", "110",
            ],
            new CompilationProperties(ArrayMode: ArrayMode.InlineMutableStaticArrays));
    }

    /// <summary>
    /// Kernels that hold a lookup table and the output view in one structure or
    /// tuple and only write the output view: the analysis of the stores to tables
    /// follows the fields of structures, so these kernels compile and run.
    /// </summary>
    [SkippableFact]
    public async Task StaticTablesInStructures_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/StaticTablesInStructures.cs",
            [
                "Kernels.DecoderKernel", "Kernels.SelectKernel", "Kernels.TupleKernel",
                "Kernels.ByValueKernel", "Kernels.ByRefKernel", "Kernels.FactoryKernel",
                "Kernels.IntFieldKernel", "Kernels.MergedRefKernel",
                "Kernels.ClosureKernel",
            ],
            [
                "10", "20", "30", "10", "20", "30", "10", "20", "30", "10", "20", "30",
                "20", "51", "22", "53",
                "140", "141", "142", "143",
                "20", "40", "60", "20",
                "20", "31", "12", "23",
                "110", "120", "130", "110",
                "5", "10", "15", "5",
                "13", "24", "35", "16",
                "30", "31", "32", "33",
            ],
            new CompilationProperties(ArrayMode: ArrayMode.InlineMutableStaticArrays));
    }

    /// <summary>
    /// Local multidimensional arrays created with new T[,] and new T[,,], and
    /// their lengths, also of empty arrays that keep their non-zero dimension
    /// lengths.
    /// </summary>
    [SkippableFact]
    public async Task MultiDimArrays_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/MultiDimArrays.cs",
            [
                "Kernels.GridKernel", "Kernels.CubeKernel",
                "Kernels.DynamicLengthKernel", "Kernels.StructKernel",
                "Kernels.LoopKernel", "Kernels.BoundsKernel",
                "Kernels.EmptyKernel",
            ],
            [
                "1209", "1309", "1409", "1509",
                "7", "8", "9", "10",
                "23", "32", "23", "32",
                "0", "3", "6", "9",
                "6", "12", "18", "24",
                "1", "2", "1", "2",
                "5304", "5305", "5306", "5307",
            ]);
    }

    [SkippableFact]
    public async Task ArrayBounds_ProducesCorrectOutput()
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/ArrayBounds.cs",
            ["Kernels.ArrayBoundsKernel"],
            ["0", "1", "-1", "-1"]);
    }

    /// <summary>
    /// Null arrays and their null tests, compiled in Debug and in Release: null
    /// arrays are distinct from empty arrays, also in helpers that are not
    /// inlined, and Array.Empty returns the same array for the same element
    /// type, which is not null, and different arrays for int, uint, an int enum
    /// and a structure of one int, whose IR type is the same.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task NullArrays_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/NullArrays.cs",
            [
                "Kernels.NullArrayKernel",
                "Kernels.NullReferenceKernel",
                "Kernels.EmptyArrayKernel",
            ],
            [
                "1", "3", "3", "-1", "-1", "1", "0", "-2",
                "-1", "5", "-2", "-1", "-1", "0", "0", "-2",
                "3", "3", "3", "0", "-1", "11", "11", "-2",
                "-1", "5", "-2", "0", "4", "10", "11", "3",
                "1", "-1", "1", "3", "31", "0",
                "1", "-1", "1", "3", "31", "0",
                "0", "4", "0", "2", "41", "1",
                "0", "4", "0", "2", "41", "1",
                "1111", "1011", "1111", "1011",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Null arrays on the IL stack across branches, such as <c>a ?? b</c> of two
    /// conditional null arrays in Release builds, null phis in loop bodies, the
    /// length 0 of null arrays, also of ldnull; ldlen, and a null local that a
    /// loop replaces with a new array.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task NullArrayStackValues_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/NullArrayStackValues.cs",
            ["Kernels.NullArrayStackKernel"],
            [
                "1", "1", "1", "1", "575", "333", "0", "1", "0", "902",
                "-1", "-1", "-1", "11", "757", "133", "0", "0", "0", "903",
                "1", "2", "1", "11", "575", "113", "0", "2", "0", "904",
                "1", "2", "1", "11", "757", "111", "0", "2", "0", "905",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Every call of a helper that allocates an array returns a new array, also
    /// when the helper is inlined twice into the kernel, and two new empty arrays
    /// are different, while Array.Empty returns the same array. Helpers that are
    /// not inlined keep arrays they only use inside, return from a single call or
    /// pass on, and Array.Empty, as well.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task ArrayHelperCalls_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/ArrayHelperCalls.cs",
            ["Kernels.ArrayHelperCallKernel"],
            [
                "12", "0", "1", "1", "1", "1", "5", "101",
                "12", "0", "1", "3", "3", "4", "5", "101",
                "12", "0", "1", "5", "5", "7", "5", "101",
                "12", "0", "1", "7", "7", "10", "5", "101",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Every iteration of a loop reuses the buffer of an array allocated in it,
    /// which the build accepts where no iteration uses an array of an earlier
    /// iteration after allocating its own: arrays used in their iteration, the
    /// array of the last iteration after the loop, the array of the previous
    /// iteration before the allocation, arrays swapped in a loop, the arrays of a
    /// helper that is not inlined and Array.Empty.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task ArrayLoopAllocations_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/ArrayLoopAllocations.cs",
            ["Kernels.ArrayLoopAllocationKernel"],
            [
                "1", "201", "3", "3", "1", "1", "1",
                "21", "402", "6", "4", "103", "3", "2",
                "24", "603", "10", "5", "306", "6", "3",
                "64", "804", "15", "6", "610", "10", "4",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// A helper that is not inlined and stores its array to an out parameter in
    /// a loop reuses the buffer of the array in every call, which the build used
    /// to reject even where no iteration uses an array of an earlier iteration
    /// after the call.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task ArrayOutLoopAllocations_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/ArrayOutLoopAllocations.cs",
            ["Kernels.ArrayOutLoopAllocationKernel"],
            ["10", "1", "31", "2", "63", "3", "106", "4"],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Helpers that are not inlined return and update arrays, views and
    /// structures holding them through out and ref parameters, which the CPU
    /// backend used to store as raw 4-byte views.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task ArrayOutParameters_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/ArrayOutParameters.cs",
            ["Kernels.ArrayOutParameterKernel"],
            [
                "271", "0", "100", "2", "2065", "1000",
                "1", "220", "110", "30907", "305", "2103",
                "472", "31", "101", "2", "2076", "1001",
                "2", "221", "111", "31008", "306", "2213",
                "673", "62", "102", "2", "2087", "1002",
                "3", "222", "112", "31109", "307", "2323",
                "874", "93", "103", "2", "2098", "1003",
                "4", "223", "113", "31210", "308", "2433",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Helpers that are not inlined receive references to structures nested in
    /// structures holding arrays and views, which the CPU backend used to lay
    /// out with 4-byte views.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task ArrayNestedStructures_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/ArrayNestedStructures.cs",
            ["Kernels.ArrayNestedStructureKernel"],
            [
                "72110", "309", "1000", "501", "2000", "701", "614", "20017",
                "72120", "309", "1001", "502", "2001", "702", "634", "20027",
                "72130", "309", "1002", "503", "2002", "703", "654", "20037",
                "72140", "309", "1003", "504", "2003", "704", "674", "20047",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }

    /// <summary>
    /// Helpers that are not inlined pass references to the structures nested in
    /// the elements of local arrays of structures holding arrays and views on to
    /// other helpers. Metal rejects references to local memory that helpers
    /// pass on as generic pointers.
    /// </summary>
    [SkippableTheory]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Release, OptimizationLevel.O2)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O0)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O1)]
    [InlineData(RoslynOptimizationLevel.Debug, OptimizationLevel.O2)]
    public async Task ArrayNestedStructureElements_ProducesCorrectOutput(
        RoslynOptimizationLevel programOptimization,
        OptimizationLevel level)
    {
        Skip.If(
            Backend == BackendType.Metal,
            "Metal does not support generic pointers to local memory");
        await VerifyProgramOutputAsync(
            "TestPrograms/Array/ArrayNestedStructureElements.cs",
            ["Kernels.ArrayNestedStructureElementKernel"],
            [
                "41301", "12", "2000", "701",
                "42311", "12", "2001", "702",
                "43321", "12", "2002", "703",
                "44331", "12", "2003", "704",
            ],
            new CompilationProperties { OptimizationLevel = level },
            programOptimization);
    }
}

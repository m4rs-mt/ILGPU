// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: CudaLibDeviceSourceTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.CodeGeneration;
using ILGPU.Runtime;
using ILGPU.Runtime.Cuda;
using ILGPUC.Backends;
using ILGPUC.IR;
using ILGPUC.Roslyn.Generation;
using ILGPUC.Tests.Framework;
using ILGPUC.Tests.Kernels;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// Checks that <see cref="CudaLibDevice"/> functions call the functions of the CUDA
/// math API by their names on the CUDA backend, with the values themselves as
/// arguments, and that the other backends reject calls that remain after
/// <see cref="CudaLibDevice.IsSupported"/> checks with ILGPU1200.
/// </summary>
public sealed class CudaLibDeviceSourceTests
{
    #region Kernels

    // Kernels defined here (not in Kernels/) to avoid auto-discovery by
    // KernelRegistry, as they fail to compile for backends other than CUDA. Every
    // reported line is marked with a comment naming it.
    private static class Kernels
    {
        public static void SinKernel(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data)
        {
            data[index] = CudaLibDevice.Sin(data[index]); // Sin
        }

        public static void SinCosKernel(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data)
        {
            CudaLibDevice.SinCos(data[index], out var sin, out var cos); // SinCos
            data[index] = sin + cos;
        }

        public static void BitReverseKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> data)
        {
            data[index] = CudaLibDevice.BitReverse(data[index]); // BitReverse
        }

        public static void PowIntKernel(
            Index1D index,
            ArrayView1D<float, Stride1D.Dense> data)
        {
            data[index] = CudaLibDevice.Pow(data[index], index.X); // Pow
        }

        public static void SadKernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> ints,
            ArrayView1D<uint, Stride1D.Dense> uints,
            ArrayView1D<long, Stride1D.Dense> longs)
        {
            if (!CudaLibDevice.IsSupported)
                return;
            longs[index] = CudaLibDevice.Sad(ints[index], index.X, uints[index]);
        }
    }

    private static MethodInfo GetKernel(string name) =>
        typeof(Kernels).GetMethod(name, BindingFlags.Public | BindingFlags.Static)!;

    private static MethodInfo GetRegisteredKernel(string name) =>
        typeof(CudaLibDeviceKernels).GetMethod(name)!;

    #endregion

    #region Helpers

    private static string GenerateSource(MethodInfo kernel, BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        return AssertionRecorder.Run(() =>
            helper.GenerateBackendCode(kernel, backend).SourceCode);
    }

    /// <summary>
    /// Returns true if <paramref name="source"/> calls the function
    /// <paramref name="name"/>, and not just a function whose name ends with it
    /// (such as <c>__sinf</c> for <c>sinf</c>).
    /// </summary>
    private static bool Calls(string source, string name) =>
        CountCalls(source, name) > 0;

    /// <summary>
    /// Returns the number of calls of the function <paramref name="name"/> in
    /// <paramref name="source"/>, like <see cref="Calls"/>.
    /// </summary>
    private static int CountCalls(string source, string name) =>
        Regex.Count(source, $@"(?<![\w]){Regex.Escape(name)}\(");

    private static void AssertLocation(
        Location location,
        string marker,
        [CallerFilePath] string sourcePath = "")
    {
        var fileLocation = Assert.IsAssignableFrom<FileLocation>(location);
        Assert.Equal(
            Path.GetFileName(sourcePath),
            Path.GetFileName(fileLocation.FileName));
        var lines = File.ReadAllLines(sourcePath);
        int line = Array.FindIndex(
            lines,
            l => l.EndsWith("// " + marker, StringComparison.Ordinal)) + 1;
        Assert.True(line > 0, $"Marker '{marker}' not found");
        Assert.Equal(line, fileLocation.StartLine);
    }

    #endregion

    public static TheoryData<string, string[]> CategoryKernels => new()
    {
        {
            nameof(CudaLibDeviceKernels.MathFunctionKernel),
            [
                "sinf", "erfinvf", "sinpif", "copysignf", "ynf",
                "sin", "tgamma", "rcbrt", "nextafter", "normcdf",
            ]
        },
        {
            nameof(CudaLibDeviceKernels.RoundingModeKernel),
            [
                "__fadd_rd", "__fdiv_ru", "__fmaf_rz", "__fsqrt_rn",
                "__double2float_rz", "__int2float_rd", "__dmul_ru", "__drcp_rd",
                "__ull2double_ru", "__double2ll_ru", "__float2int_rn",
            ]
        },
        {
            nameof(CudaLibDeviceKernels.FastMathKernel),
            ["__sincosf", "__sinf", "__expf", "__fdividef", "__powf"]
        },
        {
            nameof(CudaLibDeviceKernels.IntegerKernel),
            [
                "__brev", "__byte_perm", "__popc", "__clz", "__ffsll", "__mulhi",
                "__hadd", "__sad", "umax", "__umul24", "__urhadd", "__brevll",
                "llabs", "__mul64hi",
            ]
        },
        {
            nameof(CudaLibDeviceKernels.ReinterpretKernel),
            [
                "__float_as_int", "__double2hiint", "__isnan", "__finite",
                "__signbit", "__finitef", "__isinff", "__hiloint2double",
                "__int_as_float",
            ]
        },
        {
            nameof(CudaLibDeviceKernels.OutParameterKernel),
            ["sincosf", "sincospi", "frexp", "modff", "remquof"]
        },
        {
            nameof(CudaLibDeviceKernels.HalfKernel),
            ["__float2half_rn", "__half2float"]
        },
        {
            nameof(CudaLibDeviceKernels.NamedLikeCudaKernel),
            [
                "atan2f", "ldexpf", "lgammaf", "__uint2float_rd", "atan2", "frexp",
                "__ull2double_rn", "__uint2double_rn", "__ffs", "__clzll",
                "__finitef", "__uhadd",
            ]
        },
    };

    [Theory]
    [MemberData(nameof(CategoryKernels))]
    public void Cuda_CallsTheCudaMathFunctions(string kernel, string[] functions)
    {
        var source = GenerateSource(GetRegisteredKernel(kernel), BackendType.Cuda);

        foreach (var function in functions)
            Assert.True(Calls(source, function), $"'{function}' is not called");
        Assert.DoesNotContain("__nv_", source);
    }

    /// <summary>
    /// The functions receive and return the values themselves, instead of their
    /// bits as integers that LibDevice functions in PTX used.
    /// </summary>
    [Fact]
    public void Cuda_PassesValuesWithoutBitCasts()
    {
        var source = GenerateSource(
            GetRegisteredKernel(nameof(CudaLibDeviceKernels.MathFunctionKernel)),
            BackendType.Cuda);

        Assert.DoesNotContain("__float_as_int", source);
        Assert.DoesNotContain("__int_as_float", source);
        Assert.DoesNotContain("__double_as_longlong", source);
        Assert.DoesNotContain("__longlong_as_double", source);
    }

    /// <summary>
    /// Out parameters are passed as pointers to local variables, which are read
    /// after the call.
    /// </summary>
    [Fact]
    public void Cuda_PassesPointersForOutParameters()
    {
        var source = GenerateSource(
            GetRegisteredKernel(nameof(CudaLibDeviceKernels.FastMathKernel)),
            BackendType.Cuda);

        var call = Regex.Match(source, @"__sincosf\((\w+), (\w+), (\w+)\);");
        Assert.True(call.Success, "__sincosf is not called as a statement");
        Assert.Contains($"float* {call.Groups[2].Value}", source);
        Assert.Contains($"float* {call.Groups[3].Value}", source);
    }

    /// <summary>
    /// The functions that return a <c>long long</c> are named after their CUDA
    /// functions (<c>LLRint</c> for <c>llrint</c>), not after the functions of
    /// the same name that return a <c>long</c>.
    /// </summary>
    [Theory]
    [InlineData("llrint", "LLRint")]
    [InlineData("llrintf", "LLRint")]
    [InlineData("llround", "LLRound")]
    [InlineData("llroundf", "LLRound")]
    public void LongLongFunctions_FollowTheCudaNames(string cudaName, string name)
    {
        var method = Assert.Single(
            typeof(CudaLibDevice)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(m => m.GetCustomAttribute<ExternalAttribute>()?.Name ==
                    cudaName));
        Assert.Equal(name, method.Name);
    }

    /// <summary>
    /// The kernel calling every function calls the CUDA function of every
    /// <see cref="CudaLibDevice"/> function.
    /// </summary>
    [Fact]
    public void Cuda_AllFunctionsKernel_CallsEveryFunction()
    {
        var names = typeof(CudaLibDevice)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Select(method => method.GetCustomAttribute<ExternalAttribute>()?.Name)
            .OfType<string>()
            .ToArray();
        var source = GenerateSource(
            typeof(CudaLibDeviceAllFunctions).GetMethod(
                nameof(CudaLibDeviceAllFunctions.AllFunctionsKernel))!,
            BackendType.Cuda);

        // Pow(double, int) and Pow(float, int) call pow and powf, like
        // Pow(double, double) and Pow(float, float).
        Assert.Equal(317, names.Length);
        Assert.Equal(315, names.Distinct().Count());
        // pow and powf are called by two members each: the kernel must call such
        // a CUDA function once for each of its members
        Assert.All(
            names.GroupBy(name => name),
            group => Assert.True(
                CountCalls(source, group.Key) >= group.Count(),
                $"'{group.Key}' is called {CountCalls(source, group.Key)} times " +
                $"for {group.Count()} members"));
        Assert.DoesNotContain("__nv_", source);
    }

    /// <summary>
    /// The CUDA math API has no <c>powi</c>: <c>Pow</c> with an integer exponent
    /// calls <c>pow</c> or <c>powf</c>, which convert the exponent to the type of
    /// the base.
    /// </summary>
    [Theory]
    [InlineData(typeof(double), "pow")]
    [InlineData(typeof(float), "powf")]
    public void PowWithIntExponent_CallsPow(Type type, string cudaFunction)
    {
        var method = typeof(CudaLibDevice).GetMethod(
            nameof(CudaLibDevice.Pow),
            [type, typeof(int)]);

        Assert.NotNull(method);
        Assert.Equal(
            [type, typeof(int)],
            method.GetParameters().Select(p => p.ParameterType));
        Assert.Equal(type, method.ReturnType);
        Assert.Equal(
            cudaFunction,
            method.GetCustomAttribute<ExternalAttribute>()?.Name);
    }

    [Fact]
    public void Cuda_PowWithIntExponent_PassesTheIntExponent()
    {
        var source = GenerateSource(
            GetRegisteredKernel(nameof(CudaLibDeviceKernels.PowIntKernel)),
            BackendType.Cuda);

        foreach (var function in new[] { "pow", "powf" })
        {
            var call = Regex.Match(source, $@"(?<![\w]){function}\((\w+), (\w+)\)");
            Assert.True(call.Success, $"'{function}' is not called");
            Assert.Contains($"int {call.Groups[2].Value};", source);
        }
        Assert.DoesNotContain("powi", source);
    }

    /// <summary>
    /// <c>__sad</c> returns an unsigned result, as <c>|x - y| + z</c> with an
    /// unsigned <c>z</c> may not fit into an <c>int</c>: widening it to a
    /// <c>long</c> zero-extends it.
    /// </summary>
    [Fact]
    public void Cuda_Sad_ReturnsUnsigned()
    {
        var source = GenerateSource(
            GetKernel(nameof(Kernels.SadKernel)),
            BackendType.Cuda);

        var call = Regex.Match(source, @"(\w+) = __sad\(\w+, param_0_index, \w+\);");
        Assert.True(call.Success, "'__sad' is not called");
        Assert.Contains(
            $"= (unsigned long long)(unsigned int){call.Groups[1].Value};",
            source);
    }

    public static TheoryData<string, Type, Type[], string> FunctionsNamedLikeCuda =>
        new()
        {
            { "Atan2", typeof(double), [typeof(double), typeof(double)], "atan2" },
            { "Atan2", typeof(float), [typeof(float), typeof(float)], "atan2f" },
            { "Ldexp", typeof(double), [typeof(double), typeof(int)], "ldexp" },
            { "Ldexp", typeof(float), [typeof(float), typeof(int)], "ldexpf" },
            { "Lgamma", typeof(double), [typeof(double)], "lgamma" },
            { "Lgamma", typeof(float), [typeof(float)], "lgammaf" },
            {
                "Frexp",
                typeof(double),
                [typeof(double), typeof(int).MakeByRefType()],
                "frexp"
            },
            {
                "Frexp",
                typeof(float),
                [typeof(float), typeof(int).MakeByRefType()],
                "frexpf"
            },
            { "FindFirstSet", typeof(int), [typeof(int)], "__ffs" },
            { "FindFirstSet", typeof(int), [typeof(long)], "__ffsll" },
            {
                "ULongToDoubleRoundEven",
                typeof(double),
                [typeof(ulong)],
                "__ull2double_rn"
            },
            {
                "UIntToDoubleRoundEven",
                typeof(double),
                [typeof(uint)],
                "__uint2double_rn"
            },
            { "UIntToFloatRoundDown", typeof(float), [typeof(uint)], "__uint2float_rd" },
            { "UIntToFloatRoundEven", typeof(float), [typeof(uint)], "__uint2float_rn" },
            { "UIntToFloatRoundUp", typeof(float), [typeof(uint)], "__uint2float_ru" },
            { "UIntToFloatRoundZero", typeof(float), [typeof(uint)], "__uint2float_rz" },
            { "Hadd", typeof(uint), [typeof(uint), typeof(uint)], "__uhadd" },
            { "CountLeadingZero", typeof(int), [typeof(long)], "__clzll" },
            { "IsFinite", typeof(int), [typeof(float)], "__finitef" },
            { "IsFinite", typeof(int), [typeof(double)], "__finite" },
            { "Sad", typeof(uint), [typeof(int), typeof(int), typeof(uint)], "__sad" },
        };

    /// <summary>
    /// The functions are named after the CUDA functions they call and take and
    /// return the types of the CUDA functions.
    /// </summary>
    [Theory]
    [MemberData(nameof(FunctionsNamedLikeCuda))]
    public void Functions_AreNamedLikeTheCudaFunctions(
        string name,
        Type returnType,
        Type[] parameterTypes,
        string cudaFunction)
    {
        var method = typeof(CudaLibDevice)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .SingleOrDefault(m =>
                m.Name == name &&
                m.GetParameters().Select(p => p.ParameterType)
                    .SequenceEqual(parameterTypes));

        Assert.NotNull(method);
        Assert.Equal(returnType, method.ReturnType);
        Assert.Equal(
            cudaFunction,
            method.GetCustomAttribute<ExternalAttribute>()?.Name);
    }

    /// <summary>
    /// <c>atan2</c> takes y first, so <c>Atan2</c> names its parameters
    /// accordingly.
    /// </summary>
    [Theory]
    [InlineData(typeof(double))]
    [InlineData(typeof(float))]
    public void Atan2_TakesYFirst(Type type)
    {
        var method = typeof(CudaLibDevice).GetMethod(
            nameof(CudaLibDevice.Atan2),
            [type, type]);

        Assert.NotNull(method);
        Assert.Equal(["y", "x"], method.GetParameters().Select(p => p.Name));
    }

    /// <summary>
    /// The names that did not follow the CUDA functions are gone, and the
    /// remaining overloads of <c>Atan</c>, <c>Exp</c> and
    /// <c>LongToDoubleRoundEven</c> are those of <c>atan</c>, <c>exp</c> and
    /// <c>__ll2double_rn</c>.
    /// </summary>
    [Fact]
    public void Functions_NotNamedLikeTheCudaFunctions_AreGone()
    {
        var methods = typeof(CudaLibDevice)
            .GetMethods(BindingFlags.Public | BindingFlags.Static);
        string[] removed =
        [
            "Gamma", "Rexp", "FindFirstSignificant", "Uhadd", "Finite", "NaNF",
        ];

        Assert.All(removed, name =>
            Assert.DoesNotContain(methods, m => m.Name == name));
        Assert.All(
            methods.Where(m => m.Name is "Atan" or "Exp"),
            m => Assert.Single(m.GetParameters()));
        Assert.Equal(
            [typeof(long)],
            methods.Where(m => m.Name == "LongToDoubleRoundEven")
                .Select(m => m.GetParameters().Single().ParameterType));
    }

    [Fact]
    public void Cuda_IsSupported_SelectsTheCudaFunction()
    {
        var source = GenerateSource(
            GetRegisteredKernel(nameof(CudaLibDeviceKernels.FallbackKernel)),
            BackendType.Cuda);

        Assert.True(Calls(source, "__sinf"));
        Assert.False(Calls(source, "sinf"));
    }

    [Theory]
    [InlineData(BackendType.CPU)]
    [InlineData(BackendType.Metal)]
    [InlineData(BackendType.OpenCL)]
    [InlineData(BackendType.ROCm)]
    public void OtherBackends_IsSupported_RemovesTheCalls(BackendType backend)
    {
        var fallback = GenerateSource(
            GetRegisteredKernel(nameof(CudaLibDeviceKernels.FallbackKernel)),
            backend);
        var integers = GenerateSource(
            GetRegisteredKernel(nameof(CudaLibDeviceKernels.IntegerKernel)),
            backend);

        Assert.DoesNotContain("__sinf", fallback);
        Assert.DoesNotContain("__brev", integers);
        Assert.DoesNotContain("__byte_perm", integers);
    }

    [Theory]
    [InlineData(BackendType.CPU, nameof(Kernels.SinKernel), "Sin", "sinf")]
    [InlineData(BackendType.Metal, nameof(Kernels.SinKernel), "Sin", "sinf")]
    [InlineData(BackendType.OpenCL, nameof(Kernels.SinKernel), "Sin", "sinf")]
    [InlineData(BackendType.ROCm, nameof(Kernels.SinKernel), "Sin", "sinf")]
    [InlineData(BackendType.CPU, nameof(Kernels.SinCosKernel), "SinCos", "sincosf")]
    [InlineData(BackendType.Metal, nameof(Kernels.SinCosKernel), "SinCos", "sincosf")]
    [InlineData(BackendType.OpenCL, nameof(Kernels.SinCosKernel), "SinCos", "sincosf")]
    [InlineData(BackendType.ROCm, nameof(Kernels.SinCosKernel), "SinCos", "sincosf")]
    [InlineData(
        BackendType.Metal,
        nameof(Kernels.BitReverseKernel),
        "BitReverse",
        "__brev")]
    [InlineData(BackendType.Metal, nameof(Kernels.PowIntKernel), "Pow", "powf")]
    [InlineData(BackendType.CPU, nameof(Kernels.PowIntKernel), "Pow", "powf")]
    public void OtherBackends_RejectCalls(
        BackendType backend,
        string kernel,
        string function,
        string cudaFunction)
    {
        using var helper = new CompilationHelper(backend);
        var exception = Assert.Throws<KernelCompilationException>(() =>
            AssertionRecorder.Run(() =>
                helper.GenerateBackendCode(GetKernel(kernel), backend)));

        Assert.Equal("ILGPU1200", exception.Id);
        Assert.Equal(
            $"'CudaLibDevice.{function}' calls the CUDA function '{cudaFunction}', " +
            $"which only the CUDA backend provides, not {backend}. Call it only if " +
            "CudaLibDevice.IsSupported is true, and use XMath functions otherwise.",
            exception.Message);
        AssertLocation(exception.Location, function);
    }

    /// <summary>
    /// A program launching a kernel that calls a CUDA function without checking
    /// <see cref="CudaLibDevice.IsSupported"/>.
    /// </summary>
    private const string BuildSource = """
        using ILGPU;
        using ILGPU.Runtime;
        using ILGPU.Runtime.Cuda;

        static class K
        {
            public static void Kernel(Index1D index, ArrayView<float> view) =>
                view[index] = CudaLibDevice.Sin(view[index]);
        }

        static class Program
        {
            static void Main()
            {
                using var context = Context.Create(b => b.Default());
                using var accelerator = context.GetPreferredDevice(preferCPU: true)
                    .CreateAccelerator(context);
                var stream = accelerator.DefaultStream;
                using var buffer = stream.Allocate1D<float>(4);
                var view = buffer.View;
                stream.Launch((Index1D)4, index => K.Kernel(index, view));
                stream.Synchronize();
            }
        }
        """;

    [Fact]
    public async Task Build_ForMetal_ReportsTheCudaFunction()
    {
        var compilation = RoslynCompiler.CreateCompilation(
            [BuildSource],
            "CudaLibDeviceTest");
        var analysis = CompilationRewriter.Analyze(compilation);
        Assert.Empty(analysis.Diagnostics);

        var exception = await Assert.ThrowsAsync<KernelDiagnosticException>(() =>
            MainKernelProvider.CreateAsync(
                compilation,
                analysis,
                [CompilationHelper.CreateBackend(BackendType.Metal)],
                new KernelCompiler()));

        var diagnostic = exception.Diagnostic.ToString();
        Assert.StartsWith("source0.cs(8,", diagnostic, StringComparison.Ordinal);
        Assert.Contains(
            "): error ILGPU1200: 'CudaLibDevice.Sin' calls the CUDA function 'sinf', " +
            "which only the CUDA backend provides, not Metal.",
            diagnostic,
            StringComparison.Ordinal);
    }
}

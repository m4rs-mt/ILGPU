// ---------------------------------------------------------------------------------------
//                                        ILGPU
//                           Copyright (c) 2026 ILGPU Project
//                                    www.ilgpu.net
//
// File: LaunchLimitTests.cs
//
// This file is part of ILGPU and is distributed under the University of Illinois Open
// Source License. See LICENSE.txt for details.
// ---------------------------------------------------------------------------------------

using ILGPU;
using ILGPU.Runtime;
using ILGPUC.Backends;
using ILGPUC.Tests.Framework;
using System;
using System.CommandLine;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Xunit;

namespace ILGPUC.Tests.BackendTests;

/// <summary>
/// The limits of kernel parameters, which count the hidden launch parameters
/// (ILGPU1218, ILGPU1219), and the 32-bit launch indices that leave the hidden
/// launch values out (<c>--launch-indices 32</c>).
/// </summary>
public sealed class LaunchLimitTests
{
    /// <summary>
    /// Kernels whose parameters fill the buffers of Metal kernels. A view takes
    /// four buffers on Metal (its pointer, length, stride and padding), a scalar
    /// one, and implicitly grouped 1D launches add the buffer of their hidden
    /// launch values. Declared outside the <c>ILGPUC.Tests.Kernels</c>
    /// namespace so that the kernel registry does not discover them.
    /// </summary>
    private static class LimitKernels
    {
        // 30 buffers and the hidden launch buffer
        public static void Buffers30Kernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> a,
            ArrayView1D<int, Stride1D.Dense> b,
            ArrayView1D<int, Stride1D.Dense> c,
            ArrayView1D<int, Stride1D.Dense> d,
            ArrayView1D<int, Stride1D.Dense> e,
            ArrayView1D<int, Stride1D.Dense> f,
            ArrayView1D<int, Stride1D.Dense> g,
            int x,
            int y) =>
            a[index] = b[index] + c[index] + d[index] + e[index] + f[index] +
                g[index] + x + y;

        // 31 buffers and the hidden launch buffer
        public static void Buffers31Kernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> a,
            ArrayView1D<int, Stride1D.Dense> b,
            ArrayView1D<int, Stride1D.Dense> c,
            ArrayView1D<int, Stride1D.Dense> d,
            ArrayView1D<int, Stride1D.Dense> e,
            ArrayView1D<int, Stride1D.Dense> f,
            ArrayView1D<int, Stride1D.Dense> g,
            int x,
            int y,
            int z) =>
            a[index] = b[index] + c[index] + d[index] + e[index] + f[index] +
                g[index] + x + y + z;

        // 32 buffers and the hidden launch buffer
        public static void Buffers32Kernel(
            Index1D index,
            ArrayView1D<int, Stride1D.Dense> a,
            ArrayView1D<int, Stride1D.Dense> b,
            ArrayView1D<int, Stride1D.Dense> c,
            ArrayView1D<int, Stride1D.Dense> d,
            ArrayView1D<int, Stride1D.Dense> e,
            ArrayView1D<int, Stride1D.Dense> f,
            ArrayView1D<int, Stride1D.Dense> g,
            int x,
            int y,
            int z,
            int w) =>
            a[index] = b[index] + c[index] + d[index] + e[index] + f[index] +
                g[index] + x + y + z + w;

        // 30 buffers of an int 2D launch, whose extents and their division magic
        // take the hidden launch buffer on Metal also with 32-bit launch indices
        public static void Buffers2D30Kernel(
            Index2D index,
            ArrayView1D<int, Stride1D.Dense> a,
            ArrayView1D<int, Stride1D.Dense> b,
            ArrayView1D<int, Stride1D.Dense> c,
            ArrayView1D<int, Stride1D.Dense> d,
            ArrayView1D<int, Stride1D.Dense> e,
            ArrayView1D<int, Stride1D.Dense> f,
            ArrayView1D<int, Stride1D.Dense> g,
            int x,
            int y) =>
            a[index.X] = b[index.Y] + c[index.X] + d[index.X] + e[index.X] +
                f[index.X] + g[index.X] + x + y;

        // 31 buffers of an int 2D launch
        public static void Buffers2D31Kernel(
            Index2D index,
            ArrayView1D<int, Stride1D.Dense> a,
            ArrayView1D<int, Stride1D.Dense> b,
            ArrayView1D<int, Stride1D.Dense> c,
            ArrayView1D<int, Stride1D.Dense> d,
            ArrayView1D<int, Stride1D.Dense> e,
            ArrayView1D<int, Stride1D.Dense> f,
            ArrayView1D<int, Stride1D.Dense> g,
            int x,
            int y,
            int z) =>
            a[index.X] = b[index.Y] + c[index.X] + d[index.X] + e[index.X] +
                f[index.X] + g[index.X] + x + y + z;

        // 512 bytes of parameters
        public static void Bytes512Kernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            Longs512 values) =>
            data[index] = values.A.A + values.H.H;

        // 4096 bytes of parameters
        public static void Bytes4096Kernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            Longs4096 values) =>
            data[index] = values.A.A.A + values.H.H.H;

        // 8192 bytes of parameters
        public static void Bytes8192Kernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            Longs8192 values) =>
            data[index] = values.F0 + values.F1023;

        // Parameters that fit in 32,764 bytes only without the hidden launch
        // values of 64-bit launch indices
        public static void BytesHintKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            LongsHint values) =>
            data[index] = values.A.A.A.A + values.G.G.G.G;

        // Exactly 4096 bytes of parameters with the view of the data and the
        // hidden launch values (4032 bytes of values)
        public static void BytesAt4096Kernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            Raw4032 values) =>
            data[index] = values.A.A.A.A + values.N.H.H;

        // 4104 bytes of parameters, the first size above 4096
        public static void BytesAbove4096Kernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            Raw4040 values) =>
            data[index] = values.A.A.A.A.A + values.B.H;

        // 32,760 bytes of parameters, the last size up to 32,764
        public static void BytesAtHardLimitKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            Raw32696 values) =>
            data[index] = values.A.A.A.A.A + values.U.H;

        // 32,768 bytes of parameters, the first size above 32,764
        public static void BytesAboveHardLimitKernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            Raw32704 values) =>
            data[index] = values.A.A.A.A.A.A + values.B.H;

        // 32,768 bytes of parameters, more than any device accepts
        public static void Bytes32768Kernel(
            Index1D index,
            ArrayView1D<long, Stride1D.Dense> data,
            Longs32768 values) =>
            data[index] = values.A.A.A.A + values.H.H.H.H;
    }

#pragma warning disable CS0649 // Parameter structures are never assigned
    /// <summary>
    /// Eight longs (64 bytes).
    /// </summary>
    private struct Longs64
    {
        public long A, B, C, D, E, F, G, H;
    }

    /// <summary>
    /// 64 longs (512 bytes).
    /// </summary>
    private struct Longs512
    {
        public Longs64 A, B, C, D, E, F, G, H;
    }

    /// <summary>
    /// 512 longs (4096 bytes).
    /// </summary>
    private struct Longs4096
    {
        public Longs512 A, B, C, D, E, F, G, H;
    }

    /// <summary>
    /// 1024 longs (8192 bytes), declared flat.
    /// </summary>
    private struct Longs8192
    {
        public long F0, F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12, F13, F14, F15;
        public long F16, F17, F18, F19, F20, F21, F22, F23,
            F24, F25, F26, F27, F28, F29, F30, F31;
        public long F32, F33, F34, F35, F36, F37, F38, F39,
            F40, F41, F42, F43, F44, F45, F46, F47;
        public long F48, F49, F50, F51, F52, F53, F54, F55,
            F56, F57, F58, F59, F60, F61, F62, F63;
        public long F64, F65, F66, F67, F68, F69, F70, F71,
            F72, F73, F74, F75, F76, F77, F78, F79;
        public long F80, F81, F82, F83, F84, F85, F86, F87,
            F88, F89, F90, F91, F92, F93, F94, F95;
        public long F96, F97, F98, F99, F100, F101, F102, F103,
            F104, F105, F106, F107, F108, F109, F110, F111;
        public long F112, F113, F114, F115, F116, F117, F118, F119,
            F120, F121, F122, F123, F124, F125, F126, F127;
        public long F128, F129, F130, F131, F132, F133, F134, F135,
            F136, F137, F138, F139, F140, F141, F142, F143;
        public long F144, F145, F146, F147, F148, F149, F150, F151,
            F152, F153, F154, F155, F156, F157, F158, F159;
        public long F160, F161, F162, F163, F164, F165, F166, F167,
            F168, F169, F170, F171, F172, F173, F174, F175;
        public long F176, F177, F178, F179, F180, F181, F182, F183,
            F184, F185, F186, F187, F188, F189, F190, F191;
        public long F192, F193, F194, F195, F196, F197, F198, F199,
            F200, F201, F202, F203, F204, F205, F206, F207;
        public long F208, F209, F210, F211, F212, F213, F214, F215,
            F216, F217, F218, F219, F220, F221, F222, F223;
        public long F224, F225, F226, F227, F228, F229, F230, F231,
            F232, F233, F234, F235, F236, F237, F238, F239;
        public long F240, F241, F242, F243, F244, F245, F246, F247,
            F248, F249, F250, F251, F252, F253, F254, F255;
        public long F256, F257, F258, F259, F260, F261, F262, F263,
            F264, F265, F266, F267, F268, F269, F270, F271;
        public long F272, F273, F274, F275, F276, F277, F278, F279,
            F280, F281, F282, F283, F284, F285, F286, F287;
        public long F288, F289, F290, F291, F292, F293, F294, F295,
            F296, F297, F298, F299, F300, F301, F302, F303;
        public long F304, F305, F306, F307, F308, F309, F310, F311,
            F312, F313, F314, F315, F316, F317, F318, F319;
        public long F320, F321, F322, F323, F324, F325, F326, F327,
            F328, F329, F330, F331, F332, F333, F334, F335;
        public long F336, F337, F338, F339, F340, F341, F342, F343,
            F344, F345, F346, F347, F348, F349, F350, F351;
        public long F352, F353, F354, F355, F356, F357, F358, F359,
            F360, F361, F362, F363, F364, F365, F366, F367;
        public long F368, F369, F370, F371, F372, F373, F374, F375,
            F376, F377, F378, F379, F380, F381, F382, F383;
        public long F384, F385, F386, F387, F388, F389, F390, F391,
            F392, F393, F394, F395, F396, F397, F398, F399;
        public long F400, F401, F402, F403, F404, F405, F406, F407,
            F408, F409, F410, F411, F412, F413, F414, F415;
        public long F416, F417, F418, F419, F420, F421, F422, F423,
            F424, F425, F426, F427, F428, F429, F430, F431;
        public long F432, F433, F434, F435, F436, F437, F438, F439,
            F440, F441, F442, F443, F444, F445, F446, F447;
        public long F448, F449, F450, F451, F452, F453, F454, F455,
            F456, F457, F458, F459, F460, F461, F462, F463;
        public long F464, F465, F466, F467, F468, F469, F470, F471,
            F472, F473, F474, F475, F476, F477, F478, F479;
        public long F480, F481, F482, F483, F484, F485, F486, F487,
            F488, F489, F490, F491, F492, F493, F494, F495;
        public long F496, F497, F498, F499, F500, F501, F502, F503,
            F504, F505, F506, F507, F508, F509, F510, F511;
        public long F512, F513, F514, F515, F516, F517, F518, F519,
            F520, F521, F522, F523, F524, F525, F526, F527;
        public long F528, F529, F530, F531, F532, F533, F534, F535,
            F536, F537, F538, F539, F540, F541, F542, F543;
        public long F544, F545, F546, F547, F548, F549, F550, F551,
            F552, F553, F554, F555, F556, F557, F558, F559;
        public long F560, F561, F562, F563, F564, F565, F566, F567,
            F568, F569, F570, F571, F572, F573, F574, F575;
        public long F576, F577, F578, F579, F580, F581, F582, F583,
            F584, F585, F586, F587, F588, F589, F590, F591;
        public long F592, F593, F594, F595, F596, F597, F598, F599,
            F600, F601, F602, F603, F604, F605, F606, F607;
        public long F608, F609, F610, F611, F612, F613, F614, F615,
            F616, F617, F618, F619, F620, F621, F622, F623;
        public long F624, F625, F626, F627, F628, F629, F630, F631,
            F632, F633, F634, F635, F636, F637, F638, F639;
        public long F640, F641, F642, F643, F644, F645, F646, F647,
            F648, F649, F650, F651, F652, F653, F654, F655;
        public long F656, F657, F658, F659, F660, F661, F662, F663,
            F664, F665, F666, F667, F668, F669, F670, F671;
        public long F672, F673, F674, F675, F676, F677, F678, F679,
            F680, F681, F682, F683, F684, F685, F686, F687;
        public long F688, F689, F690, F691, F692, F693, F694, F695,
            F696, F697, F698, F699, F700, F701, F702, F703;
        public long F704, F705, F706, F707, F708, F709, F710, F711,
            F712, F713, F714, F715, F716, F717, F718, F719;
        public long F720, F721, F722, F723, F724, F725, F726, F727,
            F728, F729, F730, F731, F732, F733, F734, F735;
        public long F736, F737, F738, F739, F740, F741, F742, F743,
            F744, F745, F746, F747, F748, F749, F750, F751;
        public long F752, F753, F754, F755, F756, F757, F758, F759,
            F760, F761, F762, F763, F764, F765, F766, F767;
        public long F768, F769, F770, F771, F772, F773, F774, F775,
            F776, F777, F778, F779, F780, F781, F782, F783;
        public long F784, F785, F786, F787, F788, F789, F790, F791,
            F792, F793, F794, F795, F796, F797, F798, F799;
        public long F800, F801, F802, F803, F804, F805, F806, F807,
            F808, F809, F810, F811, F812, F813, F814, F815;
        public long F816, F817, F818, F819, F820, F821, F822, F823,
            F824, F825, F826, F827, F828, F829, F830, F831;
        public long F832, F833, F834, F835, F836, F837, F838, F839,
            F840, F841, F842, F843, F844, F845, F846, F847;
        public long F848, F849, F850, F851, F852, F853, F854, F855,
            F856, F857, F858, F859, F860, F861, F862, F863;
        public long F864, F865, F866, F867, F868, F869, F870, F871,
            F872, F873, F874, F875, F876, F877, F878, F879;
        public long F880, F881, F882, F883, F884, F885, F886, F887,
            F888, F889, F890, F891, F892, F893, F894, F895;
        public long F896, F897, F898, F899, F900, F901, F902, F903,
            F904, F905, F906, F907, F908, F909, F910, F911;
        public long F912, F913, F914, F915, F916, F917, F918, F919,
            F920, F921, F922, F923, F924, F925, F926, F927;
        public long F928, F929, F930, F931, F932, F933, F934, F935,
            F936, F937, F938, F939, F940, F941, F942, F943;
        public long F944, F945, F946, F947, F948, F949, F950, F951,
            F952, F953, F954, F955, F956, F957, F958, F959;
        public long F960, F961, F962, F963, F964, F965, F966, F967,
            F968, F969, F970, F971, F972, F973, F974, F975;
        public long F976, F977, F978, F979, F980, F981, F982, F983,
            F984, F985, F986, F987, F988, F989, F990, F991;
        public long F992, F993, F994, F995, F996, F997, F998, F999,
            F1000, F1001, F1002, F1003, F1004, F1005, F1006, F1007;
        public long F1008, F1009, F1010, F1011, F1012, F1013, F1014, F1015,
            F1016, F1017, F1018, F1019, F1020, F1021, F1022, F1023;
    }

    /// <summary>
    /// 8 bytes.
    /// </summary>
    private struct Raw8
    {
        public byte A, B, C, D, E, F, G, H;
    }

    /// <summary>
    /// 64 bytes.
    /// </summary>
    private struct Raw64
    {
        public Raw8 A, B, C, D, E, F, G, H;
    }

    /// <summary>
    /// 512 bytes.
    /// </summary>
    private struct Raw512
    {
        public Raw64 A, B, C, D, E, F, G, H;
    }

    /// <summary>
    /// 4096 bytes.
    /// </summary>
    private struct Raw4096
    {
        public Raw512 A, B, C, D, E, F, G, H;
    }

    /// <summary>
    /// 4032 bytes, which fill 4096 bytes with the parameters of the kernel and
    /// its hidden launch values.
    /// </summary>
    private struct Raw4032
    {
        public Raw512 A, B, C, D, E, F, G;
        public Raw64 H, I, J, K, L, M, N;
    }

    /// <summary>
    /// 4040 bytes.
    /// </summary>
    private struct Raw4040
    {
        public Raw4032 A;
        public Raw8 B;
    }

    /// <summary>
    /// 32,696 bytes, which fill 32,760 bytes with the parameters of the kernel and
    /// its hidden launch values.
    /// </summary>
    private struct Raw32696
    {
        public Raw4096 A, B, C, D, E, F, G;
        public Raw512 H, I, J, K, L, M, N;
        public Raw64 O, P, Q, R, S, T;
        public Raw8 U, V, W, X, Y, Z, AA;
    }

    /// <summary>
    /// 32,704 bytes.
    /// </summary>
    private struct Raw32704
    {
        public Raw32696 A;
        public Raw8 B;
    }

    /// <summary>
    /// 4096 longs (32,768 bytes).
    /// </summary>
    private struct Longs32768
    {
        public Longs4096 A, B, C, D, E, F, G, H;
    }

    /// <summary>
    /// 4090 longs (32,720 bytes), which fit in 32,764 bytes with the view of the
    /// data but not with the hidden launch values of 64-bit launch indices.
    /// </summary>
    private struct LongsHint
    {
        public Longs4096 A, B, C, D, E, F, G;
        public Longs512 H, I, J, K, L, M, N;
        public Longs64 O, P, Q, R, S, T, U;
        public long V, W;
    }
#pragma warning restore CS0649

    /// <summary>
    /// The backends whose kernels compute the index from thread built-ins.
    /// </summary>
    public static TheoryData<BackendType> GpuBackends() =>
        new(BackendType.Cuda, BackendType.ROCm, BackendType.OpenCL, BackendType.Metal);

    #region Command Line

    /// <summary>
    /// 64-bit launch indices are the default of the compilation properties and
    /// of the command line, which selects 32-bit launch indices with 32 and
    /// rejects other widths.
    /// </summary>
    [Theory]
    [InlineData(new string[0], 64)]
    [InlineData(new[] { "--launch-indices", "64" }, 64)]
    [InlineData(new[] { "--launch-indices", "32" }, 32)]
    [InlineData(new[] { "--launch-indices=32" }, 32)]
    public void CommandLine_SelectsLaunchIndices(string[] args, int expected)
    {
        Assert.Equal(64, new CompilationProperties().LaunchIndexBits);

        var command = new Command("compile");
        var options = new Program.CompilationPropertiesOptions(command);
        var result = command.Parse(args);

        Assert.Empty(result.Errors);
        Assert.Equal(expected, options.GetProperties(result).LaunchIndexBits);
    }

    [Fact]
    public void CommandLine_RejectsOtherLaunchIndices()
    {
        var command = new Command("compile");
        _ = new Program.CompilationPropertiesOptions(command);
        Assert.NotEmpty(command.Parse(["--launch-indices", "16"]).Errors);
    }

    #endregion

    #region Parameter Limits

    /// <summary>
    /// Metal kernels take at most 31 buffers: 31 with the hidden launch buffer
    /// compile, 32 are rejected.
    /// </summary>
    [Fact]
    public void Metal_31Buffers_Compile()
    {
        var source = Generate(nameof(LimitKernels.Buffers30Kernel), BackendType.Metal);
        Assert.Equal(31, Regex.Matches(source, @"\[\[buffer\(").Count);

        source = Generate(nameof(LimitKernels.Buffers2D30Kernel), BackendType.Metal);
        Assert.Equal(31, Regex.Matches(source, @"\[\[buffer\(").Count);
    }

    /// <summary>
    /// 32 buffers of a kernel whose hidden launch values 32-bit launch indices
    /// keep are rejected, without suggesting 32-bit launch indices.
    /// </summary>
    [Fact]
    public void Metal_32Buffers_Reports1218()
    {
        var exception = AssertLimitError(
            nameof(LimitKernels.Buffers2D31Kernel),
            BackendType.Metal);
        Assert.Contains(
            "Kernel 'LimitKernels.Buffers2D31Kernel' has 32 buffers of kernel " +
            "parameters, more than the 31 that Metal supports.",
            exception.Message,
            StringComparison.Ordinal);
        Assert.DoesNotContain("--launch-indices", exception.Message);
    }

    /// <summary>
    /// The hidden launch buffer pushes a kernel with 31 buffers over the limit:
    /// the error suggests 32-bit launch indices, which compile it.
    /// </summary>
    [Fact]
    public void Metal_HiddenLaunchBuffer_Reports1218_And32BitIndicesCompile()
    {
        var exception = AssertLimitError(
            nameof(LimitKernels.Buffers31Kernel),
            BackendType.Metal);
        Assert.Contains(
            "has 32 buffers of kernel parameters, more than the 31",
            exception.Message,
            StringComparison.Ordinal);
        Assert.Contains(
            "The hidden launch values of 64-bit launch indices take 1 of these " +
            "buffers; compile the kernel with 32-bit launch indices " +
            "(--launch-indices 32)",
            exception.Message,
            StringComparison.Ordinal);

        var source = Generate(
            nameof(LimitKernels.Buffers31Kernel),
            BackendType.Metal,
            new CompilationProperties(LaunchIndexBits: 32));
        Assert.Equal(31, Regex.Matches(source, @"\[\[buffer\(").Count);
    }

    /// <summary>
    /// 32 buffers of the kernel itself are rejected with 32-bit launch indices
    /// as well, without suggesting them.
    /// </summary>
    [Fact]
    public void Metal_32BuffersWithHiddenBuffer_Reports1218WithoutSuggestion()
    {
        var exception = AssertLimitError(
            nameof(LimitKernels.Buffers32Kernel),
            BackendType.Metal);
        Assert.Contains("has 33 buffers", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("--launch-indices", exception.Message);
    }

    /// <summary>
    /// Kernels with at most 4 KB of parameters compile without diagnostics on
    /// CUDA and ROCm, and carry no parameter size for the runtime.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void Cuda_ParametersUnder4KB_HaveNoDiagnostics(BackendType backend)
    {
        var result = GenerateResult(nameof(LimitKernels.Bytes512Kernel), backend);
        Assert.Null(result.Warnings);
        Assert.Null(result.LargeParameterBytes);
    }

    /// <summary>
    /// CUDA kernels with 4 KB to 32,764 bytes of parameters warn with ILGPU1219
    /// that they need a Volta or newer GPU and a CUDA 12.1 driver, and carry their
    /// parameter size so that the runtime checks the device while loading them.
    /// </summary>
    [Theory]
    [InlineData(nameof(LimitKernels.Bytes4096Kernel))]
    [InlineData(nameof(LimitKernels.Bytes8192Kernel))]
    public void Cuda_ParametersBeyond4KB_Warn1219(string kernel)
    {
        var result = GenerateResult(kernel, BackendType.Cuda);
        var warning = Assert.Single(result.Warnings!);
        Assert.Equal("ILGPU1219", warning.Id);
        Assert.Matches(
            $"Kernel 'LimitKernels.{kernel}' has [0-9]{{4,5}} bytes of kernel " +
            "parameters, more than the 4096 bytes that every Cuda device supports",
            warning.Message);
        Assert.Contains("Volta or newer GPU", warning.Message);
        Assert.Contains("compute capability 7.0", warning.Message);
        Assert.Contains("CUDA 12.1", warning.Message);
        Assert.DoesNotContain("CL_DEVICE_MAX_PARAMETER_SIZE", warning.Message);

        Assert.True(result.LargeParameterBytes.HasValue);
        int bytes = result.LargeParameterBytes!.Value;
        Assert.InRange(bytes, 4097, 32764);
        Assert.Contains($"{bytes} bytes", warning.Message);
    }

    /// <summary>
    /// The limits are inclusive: 4096 bytes of parameters, with the view of the data
    /// and the hidden launch values, need no warning, and the next size that the
    /// hidden values allow (4104 bytes) warns on CUDA and ROCm. The hidden launch
    /// values are longs that follow the parameters at an aligned offset, so that the
    /// sizes of kernels with them are multiples of 8 and 4097 bytes or 32,765 bytes
    /// cannot occur; the load check of the runtime covers the 4097th byte.
    /// </summary>
    [Theory]
    [InlineData(BackendType.Cuda)]
    [InlineData(BackendType.ROCm)]
    public void Parameters_At4096Bytes_HaveNoDiagnostics(BackendType backend)
    {
        var result = GenerateResult(nameof(LimitKernels.BytesAt4096Kernel), backend);
        Assert.Null(result.Warnings);
        Assert.Null(result.LargeParameterBytes);

        result = GenerateResult(nameof(LimitKernels.BytesAbove4096Kernel), backend);
        var warning = Assert.Single(result.Warnings!);
        Assert.Equal("ILGPU1219", warning.Id);
        Assert.Contains("has 4104 bytes of kernel parameters", warning.Message);
    }

    /// <summary>
    /// CUDA kernels with 32,760 bytes of parameters only warn, the first size
    /// above 32,764 bytes (32,768) is an error.
    /// </summary>
    [Fact]
    public void Cuda_ParametersAtHardLimit_WarnAndAboveReport1218()
    {
        var result = GenerateResult(
            nameof(LimitKernels.BytesAtHardLimitKernel),
            BackendType.Cuda);
        var warning = Assert.Single(result.Warnings!);
        Assert.Equal("ILGPU1219", warning.Id);
        Assert.Equal(32760, result.LargeParameterBytes);

        var exception = AssertLimitError(
            nameof(LimitKernels.BytesAboveHardLimitKernel),
            BackendType.Cuda);
        Assert.Contains(
            "has 32768 bytes of kernel parameters, " +
            "more than the 32764 that Cuda supports",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// The compiled kernel of CUDA kernels beyond 4 KB of parameters reports the
    /// parameter size, and the one of kernels within 4 KB does not.
    /// </summary>
    [Fact]
    public void Cuda_ParametersBeyond4KB_EmitParameterSizeInCompiledKernel()
    {
        var wrapper = GenerateWrapper(nameof(LimitKernels.Bytes8192Kernel));
        Assert.Matches(
            @"public override int\? LargeParameterBytes => 8[0-9]{3};",
            wrapper);

        wrapper = GenerateWrapper(nameof(LimitKernels.Bytes512Kernel));
        Assert.DoesNotContain("LargeParameterBytes", wrapper, StringComparison.Ordinal);
    }

    /// <summary>
    /// CUDA kernels with more than 32,764 bytes of parameters are rejected with
    /// ILGPU1218 on every device.
    /// </summary>
    [Fact]
    public void Cuda_ParametersBeyond32764_Reports1218()
    {
        var exception = AssertLimitError(
            nameof(LimitKernels.Bytes32768Kernel),
            BackendType.Cuda);
        Assert.Matches(
            "Kernel 'LimitKernels.Bytes32768Kernel' has 32[0-9]{3} bytes of kernel " +
            "parameters, more than the 32764 that Cuda supports",
            exception.Message);
    }

    /// <summary>
    /// The hidden launch values of 64-bit launch indices push a CUDA kernel beyond
    /// 32,764 bytes: the error suggests 32-bit launch indices, which compile it.
    /// </summary>
    [Fact]
    public void Cuda_HiddenLaunchValues_Reports1218_And32BitIndicesCompile()
    {
        var exception = AssertLimitError(
            nameof(LimitKernels.BytesHintKernel),
            BackendType.Cuda);
        Assert.Contains("--launch-indices 32", exception.Message);

        var result = GenerateResult(
            nameof(LimitKernels.BytesHintKernel),
            BackendType.Cuda,
            new CompilationProperties(LaunchIndexBits: 32));
        Assert.Equal("ILGPU1219", Assert.Single(result.Warnings!).Id);
    }

    /// <summary>
    /// ROCm kernels with more than 4 KB of parameters only warn with ILGPU1219,
    /// like OpenCL kernels, however many parameters they have.
    /// </summary>
    [Theory]
    [InlineData(nameof(LimitKernels.Bytes4096Kernel))]
    [InlineData(nameof(LimitKernels.Bytes8192Kernel))]
    [InlineData(nameof(LimitKernels.Bytes32768Kernel))]
    public void ROCm_ParametersBeyond4KB_Warn1219(string kernel)
    {
        var result = GenerateResult(kernel, BackendType.ROCm);
        var warning = Assert.Single(result.Warnings!);
        Assert.Equal("ILGPU1219", warning.Id);
        Assert.Matches(
            $"Kernel 'LimitKernels.{kernel}' has [0-9]{{4,5}} bytes of kernel " +
            "parameters, more than the 4096 bytes that every ROCm device supports",
            warning.Message);
        Assert.DoesNotContain("Volta", warning.Message);
    }

    /// <summary>
    /// OpenCL devices take at least 1024 bytes of parameters: larger parameters
    /// compile with a warning.
    /// </summary>
    [Fact]
    public async Task OpenCL_LargeParameters_Warns1219()
    {
        Assert.Empty(await GetWarningsAsync(nameof(LimitKernels.Bytes512Kernel)));

        var warning = Assert.Single(
            await GetWarningsAsync(nameof(LimitKernels.Bytes4096Kernel)));
        Assert.Equal("ILGPU1219", warning.Id);
        Assert.Matches(
            "Kernel 'LimitKernels.Bytes4096Kernel' has 4[0-9]{3} bytes of kernel " +
            "parameters, more than the 1024 bytes that every OpenCL device supports",
            warning.Message);
    }

    #endregion

    #region 32-Bit Launch Indices

    /// <summary>
    /// Kernels with 32-bit launch indices take no hidden offsets or grid
    /// dimension, read the grid from the built-ins and run once: their launcher
    /// has no chunk loop and verifies the size of the launch.
    /// </summary>
    [Theory]
    [MemberData(nameof(GpuBackends))]
    public void ThirtyTwoBitIndices_HaveNoHiddenLaunchValues(BackendType backend)
    {
        using var helper = new CompilationHelper(backend);
        var (compiled, wrapper) = helper.GenerateLauncher(
            GetKernel(nameof(LimitKernels.Buffers30Kernel)),
            backend,
            EntryPointLaunch.Implicit(1),
            new CompilationProperties(LaunchIndexBits: 32));

        foreach (var name in new[]
        {
            EntryPointLaunch.OffsetParameterName,
            EntryPointLaunch.GroupOffsetParameterName,
            EntryPointLaunch.GridDimensionParameterName,
            LanguageConfiguration.PackedLaunchParameterName,
        })
        {
            Assert.DoesNotContain(name, compiled.SourceCode, StringComparison.Ordinal);
            Assert.DoesNotContain(name, wrapper, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("_ilgpuc_base", wrapper, StringComparison.Ordinal);
        Assert.Contains("VerifyThreadsPerLaunch(", wrapper, StringComparison.Ordinal);
    }

    #endregion

    #region Helpers

    /// <summary>
    /// Returns the given kernel of <see cref="LimitKernels"/>.
    /// </summary>
    private static MethodInfo GetKernel(string kernelName) =>
        typeof(LimitKernels).GetMethod(
            kernelName,
            BindingFlags.Public | BindingFlags.Static)
        ?? throw new InvalidOperationException(
            $"Kernel method '{kernelName}' not found.");

    /// <summary>
    /// Generates the source of the given kernel for an implicitly grouped launch.
    /// </summary>
    private static string Generate(
        string kernelName,
        BackendType backend,
        CompilationProperties? properties = null)
    {
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(GetKernel(kernelName), backend, properties)
            .SourceCode;
    }

    /// <summary>
    /// Asserts that the given kernel exceeds the parameter limit of the backend.
    /// </summary>
    private static KernelCompilationException AssertLimitError(
        string kernelName,
        BackendType backend)
    {
        var exception = Assert.Throws<KernelCompilationException>(
            () => Generate(kernelName, backend));
        Assert.Equal("ILGPU1218", exception.Id);

        // The error is located at the kernel method, which builds report at
        // the launch site
        var location = Assert.IsType<IR.ModuleValues.Method.MethodLocation>(
            exception.Location);
        Assert.Equal(kernelName, location.Method?.Name);
        return exception;
    }

    /// <summary>
    /// Generates the code of the given kernel for implicitly grouped launches.
    /// </summary>
    private static CodeGenerationResult GenerateResult(
        string kernelName,
        BackendType backend,
        CompilationProperties? properties = null)
    {
        using var helper = new CompilationHelper(backend);
        return helper.GenerateBackendCode(GetKernel(kernelName), backend, properties);
    }

    /// <summary>
    /// Generates the compiled kernel class of the given kernel for CUDA.
    /// </summary>
    private static string GenerateWrapper(string kernelName)
    {
        using var helper = new CompilationHelper(BackendType.Cuda);
        return helper.GenerateLauncher(
            GetKernel(kernelName),
            BackendType.Cuda,
            EntryPointLaunch.Implicit(1)).Wrapper;
    }

    /// <summary>
    /// Compiles the given kernel for OpenCL and returns its warnings.
    /// </summary>
    private static async Task<KernelCompilationWarning[]> GetWarningsAsync(
        string kernelName)
    {
        var result = await new KernelCompiler().CompileKernelAsync(
            GetKernel(kernelName),
            CompilationHelper.CreateBackend(BackendType.OpenCL));
        return [.. result.Warnings];
    }

    #endregion
}

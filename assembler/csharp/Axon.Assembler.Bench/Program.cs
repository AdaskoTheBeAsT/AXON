using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using Axon;
using Axon.Native;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;

namespace Axon.Assembler.Bench;

internal static class Program
{
    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        var effectiveArgs = args.Length > 0 && args[0] == "--" ? args[1..] : args;

        if (effectiveArgs.Length > 0 && effectiveArgs[0] == "--verify")
        {
            RunVerification();
            return 0;
        }

        if (effectiveArgs.Length > 0 && effectiveArgs[0] == "--inproc")
        {
            RunVerification();
            var inProcConfig = ManualConfig.Create(DefaultConfig.Instance)
                .AddJob(Job.ShortRun
                    .WithWarmupCount(3)
                    .WithIterationCount(8)
                    .WithGcServer(GCSettings.IsServerGC)
                    .WithToolchain(InProcessEmitToolchain.Default)
                    .WithId("ShortRunInProc"))
                .WithSummaryStyle(SummaryStyle.Default.WithRatioStyle(RatioStyle.Trend));
            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(effectiveArgs[1..], inProcConfig);
            return 0;
        }

        var defaultConfig = ManualConfig.Create(DefaultConfig.Instance)
            .AddJob(Job.ShortRun
                .WithWarmupCount(3)
                .WithIterationCount(8)
                .WithGcServer(GCSettings.IsServerGC)
                .WithId("ShortRun"))
            .WithSummaryStyle(SummaryStyle.Default.WithRatioStyle(RatioStyle.Trend));
        if (effectiveArgs.Length == 0)
        {
            RunVerification();
            BenchmarkRunner.Run<AssemblerVsPureCSharpBenchmarks>(defaultConfig);
            return 0;
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(effectiveArgs, defaultConfig);
        return 0;
    }

    private static void RunVerification()
    {
        using var native = AxonNativeLibrary.Load();
        using var asmCodec = new AxonNativeEmployeeCodec(native);

        Console.WriteLine("=== AXON C# + x86-64 Assembly Wrapper (AdaskoTheBeAsT.Interop.Unmanaged + BenchmarkDotNet 0.16.0-preview.2) ===");
        Console.WriteLine($"  Runtime:     {RuntimeInformation.FrameworkDescription} | {RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.ProcessArchitecture})");
        Console.WriteLine($"  GC Mode:     {(GCSettings.IsServerGC ? "Server" : "Workstation")} (Latency={GCSettings.LatencyMode})");
        Console.WriteLine($"  CPU:         {native.CpuInfo.BrandString} ({native.CpuInfo.VendorString})");
        Console.WriteLine($"  Native Lib:  {native.LoadedFilePath}");
        Console.WriteLine($"  Active ISA:  {native.ActiveIsaTier} (caps=0x{(ulong)native.CpuInfo.Capabilities:X16})");

        var (_, utf8Rows, structRows, structSgRows) = EmployeeDataset.Generate(1000, seed: 42);
        var pureV1Bytes = AxonSerializer.SerializeToUtf8Bytes(utf8Rows, EmployeeUtf8Sg.AxonTypeInfo);
        var pureBinV3Bytes = AxonBinarySerializer.SerializeBinary(utf8Rows);

        var asmV1Bytes = asmCodec.SerializeV1Alloc(utf8Rows);
        var pureDecodedFromAsm = AxonSerializer.Deserialize(asmV1Bytes, EmployeeUtf8Sg.AxonTypeInfo);
        AssertEmployeesEqual(utf8Rows, pureDecodedFromAsm, "ASM v1 -> Pure C# Deserialize");

        var asmDecodedFromPure = asmCodec.DeserializeV1(pureV1Bytes);
        AssertEmployeesEqual(utf8Rows, asmDecodedFromPure, "Pure C# v1 -> ASM DeserializeV1");

        var structDst = new EmployeeUtf8Struct[utf8Rows.Count];
        if (asmCodec.DeserializeV1Structs(pureV1Bytes, structDst) != utf8Rows.Count)
        {
            throw new InvalidOperationException("Struct v1 decode count mismatch");
        }

        AssertStructsEqual(structRows, structDst, "Pure C# v1 -> ASM DeserializeV1Structs");

        var structSgDst = new EmployeeUtf8StructSg[utf8Rows.Count];
        if (AxonSerializer.Deserialize(pureV1Bytes, structSgDst.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo) != utf8Rows.Count)
        {
            throw new InvalidOperationException("Pure C# Struct v1 decode count mismatch");
        }

        AssertStructSgEqual(structSgRows, structSgDst, "Pure C# v1 -> Pure C# Deserialize(Span<struct>)");

        var asmBinBytes = asmCodec.SerializeBinaryV3Alloc(utf8Rows);
        if (!asmBinBytes.AsSpan().SequenceEqual(pureBinV3Bytes))
        {
            throw new InvalidOperationException(
                $"Binary v3 byte mismatch! ASM={asmBinBytes.Length} B vs Pure C#={pureBinV3Bytes.Length} B");
        }

        var pureBinDecoded = AxonBinarySerializer.DeserializeBinary<EmployeeUtf8Sg>(pureBinV3Bytes);
        AssertEmployeesEqual(utf8Rows, pureBinDecoded, "Pure C# Bin v3 -> Pure C# DeserializeBinary");

        Array.Clear(structSgDst);
        if (AxonBinarySerializer.DeserializeBinary(pureBinV3Bytes, structSgDst.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo) != utf8Rows.Count)
        {
            throw new InvalidOperationException("Pure C# Struct Bin v3 decode count mismatch");
        }

        AssertStructSgEqual(structSgRows, structSgDst, "Pure C# Bin v3 -> Pure C# DeserializeBinary(Span<struct>)");

        var asmBinDecoded = asmCodec.DeserializeBinaryV3(pureBinV3Bytes);
        AssertEmployeesEqual(utf8Rows, asmBinDecoded, "Pure C# Bin v3 -> ASM DeserializeBinaryV3");

        if (asmCodec.DeserializeBinaryV3Structs(pureBinV3Bytes, structDst) != utf8Rows.Count)
        {
            throw new InvalidOperationException("Struct Bin v3 decode count mismatch");
        }

        AssertStructsEqual(structRows, structDst, "Pure C# Bin v3 -> ASM DeserializeBinaryV3Structs");
        Console.WriteLine($"  [PASS] Wire compatibility verified (v1 UTF-8 = {pureV1Bytes.Length:N0} B | Binary v3 = {pureBinV3Bytes.Length:N0} B byte-for-byte identical, class & struct!)");
        Console.WriteLine();
    }

    private static void AssertEmployeesEqual(List<EmployeeUtf8Sg> expected, IList<EmployeeUtf8Sg> actual, string context)
    {
        if (expected.Count != actual.Count)
        {
            throw new InvalidOperationException($"{context}: count mismatch ({expected.Count} vs {actual.Count})");
        }

        for (var i = 0; i < expected.Count; i++)
        {
            var e = expected[i];
            var a = actual[i];
            if (e.Id != a.Id || e.Name != a.Name || e.Email != a.Email || e.Department != a.Department
                || e.Salary != a.Salary || e.YearsExperience != a.YearsExperience || e.Active != a.Active)
            {
                throw new InvalidOperationException($"{context}: row {i} mismatch!");
            }
        }
    }

    private static void AssertStructsEqual(EmployeeUtf8Struct[] expected, EmployeeUtf8Struct[] actual, string context)
    {
        for (var i = 0; i < expected.Length; i++)
        {
            ref readonly var e = ref expected[i];
            ref readonly var a = ref actual[i];
            if (e.Id != a.Id || e.Name != a.Name || e.Email != a.Email || e.Department != a.Department
                || e.Salary != a.Salary || e.YearsExperience != a.YearsExperience || e.Active != a.Active)
            {
                throw new InvalidOperationException($"{context}: row {i} mismatch!");
            }
        }
    }

    private static void AssertStructSgEqual(EmployeeUtf8StructSg[] expected, EmployeeUtf8StructSg[] actual, string context)
    {
        for (var i = 0; i < expected.Length; i++)
        {
            ref readonly var e = ref expected[i];
            ref readonly var a = ref actual[i];
            if (e.Id != a.Id || e.Name != a.Name || e.Email != a.Email || e.Department != a.Department
                || e.Salary != a.Salary || e.YearsExperience != a.YearsExperience || e.Active != a.Active)
            {
                throw new InvalidOperationException($"{context}: row {i} mismatch!");
            }
        }
    }
}

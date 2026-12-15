using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Axon.AotBenchmark;

public static class Program
{
    private const int EmployeeCount = 1000;

    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        var coldMode = false;
        var verifyOnly = false;
        nint? affinityMask = null;

        var idx = 0;
        while (idx < args.Length)
        {
            var arg = args[idx];
            if (string.Equals(arg, "--cold", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "cold", StringComparison.OrdinalIgnoreCase))
            {
                coldMode = true;
            }
            else if (string.Equals(arg, "--verify", StringComparison.OrdinalIgnoreCase))
            {
                verifyOnly = true;
            }
            else if (string.Equals(arg, "--affinity", StringComparison.OrdinalIgnoreCase) && idx + 1 < args.Length)
            {
                idx++;
                affinityMask = ParseAffinityMask(args[idx]);
            }
            else if (string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase))
            {
                PrintUsage();
                return 0;
            }

            idx++;
        }

        ApplyAffinity(affinityMask);

        if (coldMode)
        {
            RunColdStartShot();
            return 0;
        }

        PrintEnvironmentInfo();

        if (verifyOnly)
        {
            VerifyRoundTrips();
            Console.WriteLine("Verification passed.");
            return 0;
        }

        RunSteadyStateSuite();
        VerifyRoundTrips();
        return 0;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("AXON NativeAOT vs RyuJIT Benchmark Probe");
        Console.WriteLine("Usage:");
        Console.WriteLine("  Axon.AotBenchmark [--cold] [--verify] [--affinity <mask>]");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --cold              Single-shot cold-start serialize + parse timing (1,000 rows).");
        Console.WriteLine("  --verify            Verify lossless AXON v1 and Binary v3 round-trips and exit.");
        Console.WriteLine("  --affinity <mask>   Processor affinity mask (decimal or 0x hex, e.g. 0xFFFF for P-cores).");
    }

    private static nint ParseAffinityMask(string text)
    {
        var value = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        return checked((nint)value);
    }

    private static void ApplyAffinity(nint? affinityMask)
    {
        if (!affinityMask.HasValue)
        {
            return;
        }

        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            using var current = Process.GetCurrentProcess();
            current.ProcessorAffinity = affinityMask.Value;
        }
    }

    private static void PrintEnvironmentInfo()
    {
        Console.WriteLine(
            $"Runtime={RuntimeInformation.FrameworkDescription} | OS={RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.ProcessArchitecture}) | DynamicCode={RuntimeFeature.IsDynamicCodeCompiled} | GC={(GCSettings.IsServerGC ? "Server" : "Workstation")}");
        Console.WriteLine(
            $"ISA: Avx2={Avx2.IsSupported}, Vector256={Vector256.IsHardwareAccelerated}, Vector128={Vector128.IsHardwareAccelerated}, Bmi1={Bmi1.IsSupported}, Bmi2={Bmi2.IsSupported}, Popcnt={Popcnt.IsSupported}");
    }

    private static void RunColdStartShot()
    {
        var sw = Stopwatch.StartNew();
        var rows = AotDatasetGenerator.GenerateUtf8Structs(EmployeeCount);
        using var buf = new AxonUtf8Buffer(128 * 1024);

        var tSer0 = sw.Elapsed.TotalMilliseconds;
        AxonSerializer.SerializeTo((ReadOnlySpan<AotEmployeeStruct>)rows, buf, AotEmployeeStruct.AxonTypeInfo);
        var tSer1 = sw.Elapsed.TotalMilliseconds;

        var payload = new ReadOnlyMemory<byte>(buf.ToByteArray());
        var dst = new AotEmployeeStruct[EmployeeCount];

        var tPar0 = sw.Elapsed.TotalMilliseconds;
        var count = AxonSerializer.Deserialize(payload, dst.AsSpan(), AotEmployeeStruct.AxonTypeInfo);
        var tPar1 = sw.Elapsed.TotalMilliseconds;

        if (count != EmployeeCount)
        {
            throw new InvalidOperationException($"Expected {EmployeeCount} deserialized rows, got {count}.");
        }

        Console.WriteLine(
            $"COLD|count={count}|ser_ms={tSer1 - tSer0:F3}|parse_ms={tPar1 - tPar0:F3}|inproc_total_ms={sw.Elapsed.TotalMilliseconds:F3}|Avx2={Avx2.IsSupported}|Vec256={Vector256.IsHardwareAccelerated}|DynamicCode={RuntimeFeature.IsDynamicCodeCompiled}");
    }

    private static void VerifyRoundTrips()
    {
        var strRows = AotDatasetGenerator.GenerateStrings(EmployeeCount);
        var utf8Rows = AotDatasetGenerator.GenerateUtf8Classes(EmployeeCount);
        var structRows = AotDatasetGenerator.GenerateUtf8Structs(EmployeeCount);

        var v1Bytes = AxonSerializer.SerializeToUtf8Bytes(utf8Rows, AotEmployeeUtf8.AxonTypeInfo);
        var parsedStr = AxonSerializer.Deserialize(v1Bytes, AotEmployeeString.AxonTypeInfo);
        var parsedUtf8 = AxonSerializer.Deserialize(v1Bytes, AotEmployeeUtf8.AxonTypeInfo);
        var structDst = new AotEmployeeStruct[EmployeeCount];
        var structCount = AxonSerializer.Deserialize(new ReadOnlyMemory<byte>(v1Bytes), structDst.AsSpan(), AotEmployeeStruct.AxonTypeInfo);

        if (parsedStr.Count != EmployeeCount || parsedUtf8.Count != EmployeeCount || structCount != EmployeeCount)
        {
            throw new InvalidOperationException("AXON v1 UTF-8 round-trip row count mismatch.");
        }

        var binUtf8Bytes = AxonBinarySerializer.SerializeBinary(utf8Rows, AotEmployeeUtf8.AxonTypeInfo);
        var binStrBytes = AxonBinarySerializer.SerializeBinary(strRows, AotEmployeeString.AxonTypeInfo);
        var decUtf8 = AxonBinarySerializer.DeserializeBinary(binUtf8Bytes, AotEmployeeUtf8.AxonTypeInfo);
        var decStr = AxonBinarySerializer.DeserializeBinary(binStrBytes, AotEmployeeString.AxonTypeInfo);
        var decStructCount = AxonBinarySerializer.DeserializeBinary(new ReadOnlyMemory<byte>(binUtf8Bytes), structDst.AsSpan(), AotEmployeeStruct.AxonTypeInfo);

        if (decUtf8.Count != EmployeeCount || decStr.Count != EmployeeCount || decStructCount != EmployeeCount)
        {
            throw new InvalidOperationException("AXON Binary v3 round-trip row count mismatch.");
        }

        for (var i = 0; i < EmployeeCount; i++)
        {
            if (parsedStr[i].Id != strRows[i].Id ||
                parsedStr[i].Salary != strRows[i].Salary ||
                !parsedUtf8[i].Name.Span.SequenceEqual(utf8Rows[i].Name.Span) ||
                structDst[i].Id != structRows[i].Id ||
                structDst[i].Salary != structRows[i].Salary ||
                decStr[i].Id != strRows[i].Id ||
                decUtf8[i].Id != utf8Rows[i].Id)
            {
                throw new InvalidOperationException($"Round-trip mismatch at row {i}.");
            }
        }
    }

    private static void RunSteadyStateSuite()
    {
        var strRows = AotDatasetGenerator.GenerateStrings(EmployeeCount);
        var utf8Rows = AotDatasetGenerator.GenerateUtf8Classes(EmployeeCount);
        var structRows = AotDatasetGenerator.GenerateUtf8Structs(EmployeeCount);
        var structDst = new AotEmployeeStruct[EmployeeCount];
        using var reusable = new AxonUtf8Buffer(128 * 1024);

        var v1Utf8Bytes = AxonSerializer.SerializeToUtf8Bytes(utf8Rows, AotEmployeeUtf8.AxonTypeInfo);
        var v1Utf8Mem = new ReadOnlyMemory<byte>(v1Utf8Bytes);
        var binV3Utf8Bytes = AxonBinarySerializer.SerializeBinary(utf8Rows, AotEmployeeUtf8.AxonTypeInfo);
        var binV3Utf8Mem = new ReadOnlyMemory<byte>(binV3Utf8Bytes);
        var binV3StrBytes = AxonBinarySerializer.SerializeBinary(strRows, AotEmployeeString.AxonTypeInfo);

        var ids = new int[EmployeeCount];
        var decIds = new int[EmployeeCount];
        var bools = new byte[EmployeeCount];
        for (var i = 0; i < EmployeeCount; i++)
        {
            ids[i] = utf8Rows[i].Id;
            bools[i] = utf8Rows[i].Active ? (byte)1 : (byte)0;
        }

        var wire = new byte[EmployeeCount * 6];
        var wireLen = AxonSimdKernels.EncodeDeltaVarInt32(ids, wire);
        var packed = new byte[(EmployeeCount + 7) >> 3];
        var unpacked = new byte[EmployeeCount];
        AxonSimdKernels.PackBooleans(bools, packed);

        RunBench("v1 SER: Utf8String struct (reuse)", () =>
        {
            reusable.Reset();
            AxonSerializer.SerializeTo((ReadOnlySpan<AotEmployeeStruct>)structRows, reusable, AotEmployeeStruct.AxonTypeInfo);
            return reusable.Length;
        });

        RunBench("v1 SER: Utf8String class (reuse)", () =>
        {
            reusable.Reset();
            AxonSerializer.SerializeTo(utf8Rows, reusable, AotEmployeeUtf8.AxonTypeInfo);
            return reusable.Length;
        });

        RunBench("v1 SER: string (alloc)", () =>
            AxonSerializer.SerializeToUtf8Bytes(strRows, AotEmployeeString.AxonTypeInfo).Length);

        RunBench("v1 PARSE: Utf8String struct (zero-GC)", () =>
            AxonSerializer.Deserialize(v1Utf8Mem, structDst.AsSpan(), AotEmployeeStruct.AxonTypeInfo));

        RunBench("v1 PARSE: Utf8String class (zero-copy)", () =>
            AxonSerializer.Deserialize(v1Utf8Bytes, AotEmployeeUtf8.AxonTypeInfo).Count);

        RunBench("v1 PARSE: string", () =>
            AxonSerializer.Deserialize(v1Utf8Bytes, AotEmployeeString.AxonTypeInfo).Count);

        RunBench("BinV3 ENC: Utf8String struct (reuse)", () =>
        {
            reusable.Reset();
            AxonBinarySerializer.SerializeBinaryTo((ReadOnlySpan<AotEmployeeStruct>)structRows, reusable, AotEmployeeStruct.AxonTypeInfo);
            return reusable.Length;
        });

        RunBench("BinV3 ENC: string (alloc)", () =>
            AxonBinarySerializer.SerializeBinary(strRows, AotEmployeeString.AxonTypeInfo).Length);

        RunBench("BinV3 DEC: Utf8String struct (zero-GC)", () =>
            AxonBinarySerializer.DeserializeBinary(binV3Utf8Mem, structDst.AsSpan(), AotEmployeeStruct.AxonTypeInfo));

        RunBench("BinV3 DEC: Utf8String class (zero-copy)", () =>
            AxonBinarySerializer.DeserializeBinary(binV3Utf8Bytes, AotEmployeeUtf8.AxonTypeInfo).Count);

        RunBench("BinV3 DEC: string", () =>
            AxonBinarySerializer.DeserializeBinary(binV3StrBytes, AotEmployeeString.AxonTypeInfo).Count);

        RunBench("Kernel: PackBooleans SIMD (1K)", () => AxonSimdKernels.PackBooleans(bools, packed), batch: 500);
        RunBench("Kernel: UnpackBooleans SIMD (1K)", () => AxonSimdKernels.UnpackBooleans(packed, unpacked), batch: 500);
        RunBench("Kernel: DeltaVarInt32 Enc SIMD (1K)", () => AxonSimdKernels.EncodeDeltaVarInt32(ids, wire), batch: 200);
        RunBench("Kernel: DeltaVarInt32 Dec SIMD (1K)", () => AxonSimdKernels.DecodeDeltaVarInt32(wire.AsSpan(0, wireLen), decIds), batch: 200);
    }

    private static void RunBench(string name, Func<int> action, int batch = 1)
    {
        var swFirst = Stopwatch.StartNew();
        long sink = action();
        swFirst.Stop();
        var firstUs = swFirst.Elapsed.TotalMicroseconds;

        // Warmup (~500ms and at least 200 iterations so TieredPGO finishes promotion under RyuJIT)
        var swWarm = Stopwatch.StartNew();
        var warmIters = 0;
        while (swWarm.ElapsedMilliseconds < 500 || warmIters < 200)
        {
            for (var b = 0; b < batch; b++)
            {
                sink ^= action();
            }

            warmIters++;
        }

        var opsPerSample = Math.Max(1, (int)(warmIters * (200.0 / Math.Max(1.0, swWarm.Elapsed.TotalMilliseconds))));
        var samples = new double[9];
        for (var s = 0; s < samples.Length; s++)
        {
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < opsPerSample; i++)
            {
                for (var b = 0; b < batch; b++)
                {
                    sink ^= action();
                }
            }

            sw.Stop();
            samples[s] = sw.Elapsed.TotalMicroseconds / (opsPerSample * (double)batch);
        }

        Array.Sort(samples);
        var median = samples[samples.Length / 2];
        if (sink == long.MinValue)
        {
            Console.Write(string.Empty);
        }

        Console.WriteLine($"{name,-42} | first: {firstUs,10:F2} us | median: {median,8:F3} us (min={samples[0]:F3}, max={samples[^1]:F3})");
    }
}

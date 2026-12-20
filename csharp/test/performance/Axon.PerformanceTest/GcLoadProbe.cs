using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Axon;

namespace Axon.Performance;

/// <summary>
/// Multi-threaded retention and tail-latency load probe comparing short-lived (Gen0)
/// versus long-lived (Gen1/Gen2 promoted) deserialization across <see cref="string"/>,
/// <see cref="Utf8String"/> class (zero-copy and <see cref="Utf8String.ToOwned"/>),
/// <see cref="Utf8String"/> struct (<see cref="Span{T}"/>), and <see cref="JsonSerializer"/>.
/// </summary>
internal static class GcLoadProbe
{
    private const int EmployeeCount = 1000;

#pragma warning disable S3776 // CLI load-probe entry point orchestrates argument parsing and benchmark scenarios.
    public static void Run(string[] args)
#pragma warning restore S3776
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        var threads = Math.Min(8, Math.Max(1, Environment.ProcessorCount / 2));
        var retainPerThread = 256;
        var durationSeconds = 4.0;
        var warmupSeconds = 1.5;
        var formatFilter = "both";
        var modeFilter = "both";
        nint? affinityMask = null;

        var idx = 0;
        while (idx < args.Length)
        {
            var arg = args[idx];
            if (arg.Equals("--threads", StringComparison.OrdinalIgnoreCase) && idx + 1 < args.Length)
            {
                threads = Math.Max(1, int.Parse(args[++idx], CultureInfo.InvariantCulture));
            }
            else if (arg.Equals("--retain", StringComparison.OrdinalIgnoreCase) && idx + 1 < args.Length)
            {
                retainPerThread = Math.Max(0, int.Parse(args[++idx], CultureInfo.InvariantCulture));
            }
            else if (arg.Equals("--duration", StringComparison.OrdinalIgnoreCase) && idx + 1 < args.Length)
            {
                durationSeconds = Math.Max(0.5, double.Parse(args[++idx], CultureInfo.InvariantCulture));
            }
            else if (arg.Equals("--warmup", StringComparison.OrdinalIgnoreCase) && idx + 1 < args.Length)
            {
                warmupSeconds = Math.Max(0.2, double.Parse(args[++idx], CultureInfo.InvariantCulture));
            }
            else if (arg.Equals("--format", StringComparison.OrdinalIgnoreCase) && idx + 1 < args.Length)
            {
                formatFilter = args[++idx].ToLowerInvariant();
            }
            else if (arg.Equals("--mode", StringComparison.OrdinalIgnoreCase) && idx + 1 < args.Length)
            {
                modeFilter = args[++idx].ToLowerInvariant();
            }
            else if (arg.Equals("--affinity", StringComparison.OrdinalIgnoreCase) && idx + 1 < args.Length)
            {
                affinityMask = ParseAffinityMask(args[++idx]);
            }
            else if (arg.Equals("--help", StringComparison.OrdinalIgnoreCase) || arg.Equals("-h", StringComparison.OrdinalIgnoreCase))
            {
                PrintUsage();
                return;
            }

            idx++;
        }

        if (affinityMask.HasValue && (OperatingSystem.IsWindows() || OperatingSystem.IsLinux()))
        {
            using var current = Process.GetCurrentProcess();
            current.ProcessorAffinity = affinityMask.Value;
        }

        var employeesSg = TestDataGenerator.GenerateEmployeesSg(EmployeeCount);
        var employeesUtf8 = TestDataGenerator.GenerateEmployeesUtf8Sg(EmployeeCount);

        var v1Bytes = AxonSerializer.SerializeToUtf8Bytes(employeesUtf8, EmployeeUtf8Sg.AxonTypeInfo);
        var v1Mem = new ReadOnlyMemory<byte>(v1Bytes);
        var binV3StrBytes = AxonBinarySerializer.SerializeBinary(employeesSg, EmployeeSg.AxonTypeInfo);
        var binV3Utf8Bytes = AxonBinarySerializer.SerializeBinary(employeesUtf8, EmployeeUtf8Sg.AxonTypeInfo);
        var binV3Utf8Mem = new ReadOnlyMemory<byte>(binV3Utf8Bytes);
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(employeesSg, PerfJsonContext.Default.ListEmployeeSg);

        // Sanity-verify exact row count across all codecs before benchmarking.
        var verifyScratch = new EmployeeUtf8StructSg[EmployeeCount];
        if (AxonSerializer.Deserialize(v1Bytes, EmployeeSg.AxonTypeInfo).Count != EmployeeCount
            || AxonSerializer.Deserialize(v1Bytes, EmployeeUtf8Sg.AxonTypeInfo).Count != EmployeeCount
            || AxonSerializer.Deserialize(v1Mem, verifyScratch.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo) != EmployeeCount
            || AxonBinarySerializer.DeserializeBinary<EmployeeSg>(binV3StrBytes).Count != EmployeeCount
            || AxonBinarySerializer.DeserializeBinary<EmployeeUtf8Sg>(binV3Utf8Bytes).Count != EmployeeCount
            || AxonBinarySerializer.DeserializeBinary(binV3Utf8Mem, verifyScratch.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo) != EmployeeCount)
        {
            throw new InvalidOperationException("GC load probe sanity verification failed.");
        }

        var gcMode = GCSettings.IsServerGC ? "Server" : "Workstation";
        var gcVars = GC.GetConfigurationVariables();
        var datasEnabled = !gcVars.TryGetValue("GCDynamicAdaptationMode", out var datasObj)
            || Convert.ToInt64(datasObj, CultureInfo.InvariantCulture) != 0;
        var datasLabel = "n/a";
        if (GCSettings.IsServerGC)
        {
            datasLabel = datasEnabled ? "On" : "Off";
        }

        var heapCount = gcVars.TryGetValue("GCHeapCount", out var hcObj) ? hcObj?.ToString() : "auto";
        var totalRetainedBatches = threads * retainPerThread;
        Console.WriteLine(new string('=', 138));
        Console.WriteLine($"AXON GC Retention & Tail-Latency Load Probe ({EmployeeCount:N0} Employees/op)");
        Console.WriteLine(
            $"Runtime={RuntimeInformation.FrameworkDescription} | OS={RuntimeInformation.OSDescription.Trim()} ({RuntimeInformation.ProcessArchitecture}) | GC={gcMode} (DATAS={datasLabel}, Heaps={heapCount}, CPUs={Environment.ProcessorCount}, Latency={GCSettings.LatencyMode})");
        Console.WriteLine(
            $"Threads={threads} | RetainPerThread={retainPerThread} ({totalRetainedBatches:N0} live batches = {(long)totalRetainedBatches * EmployeeCount:N0} live rows) | Warmup={warmupSeconds:F1}s | Duration={durationSeconds:F1}s | Affinity={(affinityMask.HasValue ? $"0x{affinityMask.Value:X}" : "default")}");
        Console.WriteLine(
            $"Wire sizes: v1={v1Bytes.Length:N0} B | BinV3={binV3Utf8Bytes.Length:N0} B | JSON={jsonBytes.Length:N0} B | sizeof(EmployeeUtf8StructSg)={Unsafe.SizeOf<EmployeeUtf8StructSg>()} B");
        Console.WriteLine(new string('=', 138));

        var runV1 = formatFilter is "both" or "v1";
        var runBinV3 = formatFilter is "both" or "binv3";
        var runEphemeral = modeFilter is "both" or "ephemeral";
        var runRetained = modeFilter is "both" or "retained" && retainPerThread > 0;

        if (runEphemeral)
        {
            Console.WriteLine($"\n--- MODE A: Short-Lived / Ephemeral (retain = 0, {threads} concurrent threads) ---");
            PrintHeader();

            if (runV1)
            {
                PrintResult(RunScenario(
                    "v1: AXON string (SG, owned)",
                    threads,
                    0,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var rows = AxonSerializer.Deserialize(payload, EmployeeSg.AxonTypeInfo);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return null;
                    },
                    v1Bytes,
                    v1Mem));

                PrintResult(RunScenario(
                    "v1: AXON Utf8String class (zero-copy)",
                    threads,
                    0,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var rows = AxonSerializer.Deserialize(payload, EmployeeUtf8Sg.AxonTypeInfo);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return null;
                    },
                    v1Bytes,
                    v1Mem));

                PrintResult(RunScenario(
                    "v1: AXON Utf8String struct (Span, 0 B)",
                    threads,
                    0,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, _, mem) =>
                    {
                        var count = AxonSerializer.Deserialize(mem, state.StructScratch.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo);
                        state.Sink ^= count ^ state.StructScratch[0].Id ^ state.StructScratch[count - 1].Id;
                        return null;
                    },
                    v1Bytes,
                    v1Mem));

                PrintResult(RunScenario(
                    "v1: System.Text.Json string (SG)",
                    threads,
                    0,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
#pragma warning disable S8969 // Source-generated JsonTypeInfo returns nullable List<EmployeeSg>?; non-null in benchmark fixture.
                        var rows = JsonSerializer.Deserialize(payload, PerfJsonContext.Default.ListEmployeeSg)!;
#pragma warning restore S8969
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return null;
                    },
                    jsonBytes,
                    default));
            }

            if (runBinV3)
            {
                PrintResult(RunScenario(
                    "BinV3: AXON string (SG, owned)",
                    threads,
                    0,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var rows = AxonBinarySerializer.DeserializeBinary<EmployeeSg>(payload);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return null;
                    },
                    binV3StrBytes,
                    default));

                PrintResult(RunScenario(
                    "BinV3: AXON Utf8String class (zero-copy)",
                    threads,
                    0,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var rows = AxonBinarySerializer.DeserializeBinary<EmployeeUtf8Sg>(payload);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return null;
                    },
                    binV3Utf8Bytes,
                    binV3Utf8Mem));

                PrintResult(RunScenario(
                    "BinV3: AXON Utf8String struct (Span, 0 B)",
                    threads,
                    0,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, _, mem) =>
                    {
                        var count = AxonBinarySerializer.DeserializeBinary(mem, state.StructScratch.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo);
                        state.Sink ^= count ^ state.StructScratch[0].Id ^ state.StructScratch[count - 1].Id;
                        return null;
                    },
                    binV3Utf8Bytes,
                    binV3Utf8Mem));
            }
        }

        if (runRetained)
        {
            Console.WriteLine(
                $"\n--- MODE B: Retained Ring Buffer (Gen1/Gen2 promotion: {retainPerThread}/thread x {threads} threads = {totalRetainedBatches:N0} live batches) ---");
            PrintHeader();

            if (runV1)
            {
                PrintResult(RunScenario(
                    "v1: AXON string (SG, owned)",
                    threads,
                    retainPerThread,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var rows = AxonSerializer.Deserialize(payload, EmployeeSg.AxonTypeInfo);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return rows;
                    },
                    v1Bytes,
                    v1Mem));

                PrintResult(RunScenario(
                    "v1: AXON Utf8String class (per-req buf)",
                    threads,
                    retainPerThread,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var reqBuf = ClonePayload(payload);
                        var rows = AxonSerializer.Deserialize(reqBuf, EmployeeUtf8Sg.AxonTypeInfo);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return rows;
                    },
                    v1Bytes,
                    v1Mem));

                PrintResult(RunScenario(
                    "v1: AXON Utf8String class (.ToOwned())",
                    threads,
                    retainPerThread,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var rows = AxonSerializer.Deserialize(payload, EmployeeUtf8Sg.AxonTypeInfo);
                        DetachUtf8Strings(rows);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return rows;
                    },
                    v1Bytes,
                    v1Mem));

                PrintResult(RunScenario(
                    "v1: AXON Utf8String struct (arr+buf)",
                    threads,
                    retainPerThread,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var reqBuf = ClonePayload(payload);
                        var dst = new EmployeeUtf8StructSg[EmployeeCount];
                        var count = AxonSerializer.Deserialize(new ReadOnlyMemory<byte>(reqBuf), dst.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo);
                        state.Sink ^= count ^ dst[0].Id ^ dst[count - 1].Id;
                        return dst;
                    },
                    v1Bytes,
                    v1Mem));

                PrintResult(RunScenario(
                    "v1: System.Text.Json string (SG)",
                    threads,
                    retainPerThread,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
#pragma warning disable S8969 // Source-generated JsonTypeInfo returns nullable List<EmployeeSg>?; non-null in benchmark fixture.
                        var rows = JsonSerializer.Deserialize(payload, PerfJsonContext.Default.ListEmployeeSg)!;
#pragma warning restore S8969
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return rows;
                    },
                    jsonBytes,
                    default));
            }

            if (runBinV3)
            {
                PrintResult(RunScenario(
                    "BinV3: AXON string (SG, owned)",
                    threads,
                    retainPerThread,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var rows = AxonBinarySerializer.DeserializeBinary<EmployeeSg>(payload);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return rows;
                    },
                    binV3StrBytes,
                    default));

                PrintResult(RunScenario(
                    "BinV3: AXON Utf8String class (per-req)",
                    threads,
                    retainPerThread,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var reqBuf = ClonePayload(payload);
                        var rows = AxonBinarySerializer.DeserializeBinary<EmployeeUtf8Sg>(reqBuf);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return rows;
                    },
                    binV3Utf8Bytes,
                    binV3Utf8Mem));

                PrintResult(RunScenario(
                    "BinV3: AXON Utf8String class (.ToOwned)",
                    threads,
                    retainPerThread,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var rows = AxonBinarySerializer.DeserializeBinary<EmployeeUtf8Sg>(payload);
                        DetachUtf8Strings(rows);
                        state.Sink ^= rows[0].Id ^ rows[^1].Id;
                        return rows;
                    },
                    binV3Utf8Bytes,
                    binV3Utf8Mem));

                PrintResult(RunScenario(
                    "BinV3: AXON Utf8String struct (arr+buf)",
                    threads,
                    retainPerThread,
                    warmupSeconds,
                    durationSeconds,
                    () => new ThreadState(EmployeeCount),
                    static (state, payload, _) =>
                    {
                        var reqBuf = ClonePayload(payload);
                        var dst = new EmployeeUtf8StructSg[EmployeeCount];
                        var count = AxonBinarySerializer.DeserializeBinary(new ReadOnlyMemory<byte>(reqBuf), dst.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo);
                        state.Sink ^= count ^ dst[0].Id ^ dst[count - 1].Id;
                        return dst;
                    },
                    binV3Utf8Bytes,
                    binV3Utf8Mem));
            }
        }
    }

    private static byte[] ClonePayload(byte[] source)
    {
        var copy = GC.AllocateUninitializedArray<byte>(source.Length);
        source.AsSpan().CopyTo(copy);
        return copy;
    }

    private static void DetachUtf8Strings(IList<EmployeeUtf8Sg> rows)
    {
        if (rows is List<EmployeeUtf8Sg> list)
        {
            foreach (var row in CollectionsMarshal.AsSpan(list))
            {
                row.Name = row.Name.ToOwned();
                row.Email = row.Email.ToOwned();
                row.Department = row.Department.ToOwned();
            }

            return;
        }

        foreach (var row in rows)
        {
            row.Name = row.Name.ToOwned();
            row.Email = row.Email.ToOwned();
            row.Department = row.Department.ToOwned();
        }
    }

#pragma warning disable S3776, S107 // Multi-threaded retention probe runner accepts explicit scenario parameters.
    private static ScenarioResult RunScenario(
        string name,
        int threadCount,
        int retainPerThread,
        double warmupSeconds,
        double durationSeconds,
        Func<ThreadState> stateFactory,
        Func<ThreadState, byte[], ReadOnlyMemory<byte>, object?> work,
        byte[] payload,
        ReadOnlyMemory<byte> payloadMem)
#pragma warning restore S3776, S107
    {
        ForceFullGc();

        var histograms = new LatencyHistogram[threadCount];
        var rings = new object?[]?[threadCount];
        for (var i = 0; i < threadCount; i++)
        {
            histograms[i] = new LatencyHistogram();
            if (retainPerThread > 0)
            {
                rings[i] = new object?[retainPerThread];
            }
        }

        var warmupTicks = (long)(warmupSeconds * Stopwatch.Frequency);
        var measureTicks = (long)(durationSeconds * Stopwatch.Frequency);
        var minWarmupOps = retainPerThread > 0 ? retainPerThread * 2 : 64;

        using var barrier = new Barrier(threadCount);

        long startTimestamp = 0;
        long endTimestamp = 0;
        int g0Start = 0, g1Start = 0, g2Start = 0;
        int g0End = 0, g1End = 0, g2End = 0;
        TimeSpan pauseStart = default;
        TimeSpan pauseEnd = default;
        long allocStart = 0;
        long allocEnd = 0;
        long liveHeapEnd = 0;

        var workers = new Thread[threadCount];
        for (var t = 0; t < threadCount; t++)
        {
            var tid = t;
            workers[t] = new Thread(() =>
            {
                var state = stateFactory();
                var hist = histograms[tid];
                var ring = rings[tid];
                var ringIdx = 0;

                // Phase 1: Warmup + full ring-buffer prefill so Gen1/Gen2 promotion is at steady state.
                var warmStart = Stopwatch.GetTimestamp();
                var warmOps = 0;
                while (warmOps < minWarmupOps || (Stopwatch.GetTimestamp() - warmStart) < warmupTicks)
                {
                    var obj = work(state, payload, payloadMem);
                    if (ring is not null)
                    {
                        ring[ringIdx] = obj;
                        ringIdx++;
                        if (ringIdx == ring.Length)
                        {
                            ringIdx = 0;
                        }
                    }

                    warmOps++;
                }

                barrier.SignalAndWait();
                if (tid == 0)
                {
                    g0Start = GC.CollectionCount(0);
                    g1Start = GC.CollectionCount(1);
                    g2Start = GC.CollectionCount(2);
                    pauseStart = GC.GetTotalPauseDuration();
                    allocStart = GC.GetTotalAllocatedBytes(precise: false);
                    startTimestamp = Stopwatch.GetTimestamp();
                }

                barrier.SignalAndWait();

                // Phase 2: Timed measurement window with zero-allocation per-op latency recording.
                var deadline = startTimestamp + measureTicks;
                while (true)
                {
                    var t0 = Stopwatch.GetTimestamp();
                    if (t0 >= deadline)
                    {
                        break;
                    }

                    var obj = work(state, payload, payloadMem);
                    if (ring is not null)
                    {
                        ring[ringIdx] = obj;
                        ringIdx++;
                        if (ringIdx == ring.Length)
                        {
                            ringIdx = 0;
                        }
                    }

                    var t1 = Stopwatch.GetTimestamp();
                    hist.RecordTicks(t1 - t0);
                }

                barrier.SignalAndWait();
                if (tid == 0)
                {
                    endTimestamp = Stopwatch.GetTimestamp();
                    g0End = GC.CollectionCount(0);
                    g1End = GC.CollectionCount(1);
                    g2End = GC.CollectionCount(2);
                    pauseEnd = GC.GetTotalPauseDuration();
                    allocEnd = GC.GetTotalAllocatedBytes(precise: false);
                    liveHeapEnd = GC.GetTotalMemory(forceFullCollection: false);
                }

                // Keep ring and sink live past the final GC snapshot.
                barrier.SignalAndWait();
                if (state.Sink == long.MinValue)
                {
                    Console.Write(string.Empty);
                }

                if (ring is not null)
                {
                    Array.Clear(ring);
                }
            })
            {
                IsBackground = true,
                Name = $"GcLoadWorker-{tid}",
            };
        }

        for (var t = 0; t < threadCount; t++)
        {
            workers[t].Start();
        }

        for (var t = 0; t < threadCount; t++)
        {
            workers[t].Join();
        }

        var merged = new LatencyHistogram();
        for (var t = 0; t < threadCount; t++)
        {
            merged.MergeFrom(histograms[t]);
        }

        Array.Clear(rings);
        ForceFullGc();

        var wallSec = (endTimestamp - startTimestamp) / (double)Stopwatch.Frequency;
        var pauseMs = (pauseEnd - pauseStart).TotalMilliseconds;
        var pausePct = wallSec > 0 ? (pauseMs / (wallSec * 1000.0)) * 100.0 : 0.0;
        var opsPerSec = wallSec > 0 ? merged.Count / wallSec : 0.0;
        var allocKbPerOp = merged.Count > 0 ? (allocEnd - allocStart) / (double)merged.Count / 1024.0 : 0.0;

        return new ScenarioResult(
            name,
            merged.Count,
            opsPerSec,
            merged.MeanMicroseconds,
            merged.PercentileMicroseconds(0.50),
            merged.PercentileMicroseconds(0.95),
            merged.PercentileMicroseconds(0.99),
            merged.PercentileMicroseconds(0.999),
            merged.MaxMicroseconds,
            g0End - g0Start,
            g1End - g1Start,
            g2End - g2Start,
            pauseMs,
            pausePct,
            liveHeapEnd / (1024.0 * 1024.0),
            allocKbPerOp);
    }

#pragma warning disable S1215 // Explicit full GC between isolated load scenarios avoids cross-scenario heap contamination.
    private static void ForceFullGc()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }
#pragma warning restore S1215

    private static void PrintHeader()
    {
        Console.WriteLine(
            $"{"Scenario",-41} | {"Ops/s",9} | {"Mean",8} | {"p50",8} | {"p95",8} | {"p99",8} | {"p99.9",9} | {"Max",9} | {"G0/G1/G2",13} | {"GC%",6} | {"HeapMB",7} | {"KB/op",7}");
        Console.WriteLine(new string('-', 154));
    }

    private static void PrintResult(ScenarioResult r)
    {
        var gcCounts = $"{r.Gen0}/{r.Gen1}/{r.Gen2}";
        Console.WriteLine(
            $"{r.Name,-41} | {r.OpsPerSec,9:N0} | {FormatLatency(r.MeanUs),8} | {FormatLatency(r.P50Us),8} | {FormatLatency(r.P95Us),8} | {FormatLatency(r.P99Us),8} | {FormatLatency(r.P999Us),9} | {FormatLatency(r.MaxUs),9} | {gcCounts,13} | {r.PausePct,5:F1}% | {r.LiveHeapMb,7:F1} | {r.AllocKbPerOp,7:F1}");
    }

    private static string FormatLatency(double us) =>
        us >= 10_000.0 ? $"{us / 1000.0:F2}ms" : $"{us:F1}us";

    private static nint ParseAffinityMask(string text)
    {
        var value = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? long.Parse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
        return checked((nint)value);
    }

    private static void PrintUsage()
    {
        Console.WriteLine("AXON GC Retention & Tail-Latency Load Probe");
        Console.WriteLine("Usage: Axon.PerformanceTest --gc-load [options]");
        Console.WriteLine("  --threads <N>       Concurrent worker threads (default: min(8, ProcessorCount/2))");
        Console.WriteLine("  --retain <N>        Live batches retained per thread in ring buffer (default: 256)");
        Console.WriteLine("  --duration <sec>    Measurement window per scenario in seconds (default: 4.0)");
        Console.WriteLine("  --warmup <sec>      Warmup window per scenario in seconds (default: 1.5)");
        Console.WriteLine("  --format <mode>     v1 | binv3 | both (default: both)");
        Console.WriteLine("  --mode <mode>       ephemeral | retained | both (default: both)");
        Console.WriteLine("  --affinity <mask>   Processor affinity mask (e.g. 0xFFFF for P-cores)");
    }

    private sealed class ThreadState(int employeeCount)
    {
        public EmployeeUtf8StructSg[] StructScratch { get; } = new EmployeeUtf8StructSg[employeeCount];

        public long Sink { get; set; }
    }

    private readonly record struct ScenarioResult(
        string Name,
        long Ops,
        double OpsPerSec,
        double MeanUs,
        double P50Us,
        double P95Us,
        double P99Us,
        double P999Us,
        double MaxUs,
        int Gen0,
        int Gen1,
        int Gen2,
        double PauseMs,
        double PausePct,
        double LiveHeapMb,
        double AllocKbPerOp);

    /// <summary>
    /// Lock-free, zero-allocation multi-resolution latency histogram (15,501 buckets = ~124 KB/thread).
    /// Covers 0..1 ms at 0.5 us, 1..10 ms at 5 us, 10..100 ms at 50 us, and 100 ms..10 s at 1 ms.
    /// </summary>
    private sealed class LatencyHistogram
    {
        private const int Tier0Count = 2000;   // 0 .. 1,000 us @ 0.5 us
        private const int Tier1Count = 1800;   // 1,000 .. 10,000 us @ 5 us
        private const int Tier2Count = 1800;   // 10,000 .. 100,000 us @ 50 us
        private const int Tier3Count = 9900;   // 100,000 .. 10,000,000 us @ 1,000 us
        private const int TotalBuckets = Tier0Count + Tier1Count + Tier2Count + Tier3Count + 1;

        private static readonly double TicksToUs = 1_000_000.0 / Stopwatch.Frequency;

        private readonly long[] _buckets = new long[TotalBuckets];
        private long _count;
        private long _sumTicks;
        private long _maxTicks;

        public long Count => _count;

        public double MeanMicroseconds => _count > 0 ? (_sumTicks / (double)_count) * TicksToUs : 0.0;

        public double MaxMicroseconds => _maxTicks * TicksToUs;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RecordTicks(long ticks)
        {
            if (ticks < 0)
            {
                ticks = 0;
            }

            _count++;
            _sumTicks += ticks;
            if (ticks > _maxTicks)
            {
                _maxTicks = ticks;
            }

            var us = ticks * TicksToUs;
            int idx;
            if (us < 1_000.0)
            {
                idx = (int)(us * 2.0);
            }
            else if (us < 10_000.0)
            {
                idx = Tier0Count + (int)((us - 1_000.0) * 0.2);
            }
            else if (us < 100_000.0)
            {
                idx = Tier0Count + Tier1Count + (int)((us - 10_000.0) * 0.02);
            }
            else if (us < 10_000_000.0)
            {
                idx = Tier0Count + Tier1Count + Tier2Count + (int)((us - 100_000.0) * 0.001);
            }
            else
            {
                idx = TotalBuckets - 1;
            }

            _buckets[idx]++;
        }

        public void MergeFrom(LatencyHistogram other)
        {
            _count += other._count;
            _sumTicks += other._sumTicks;
            if (other._maxTicks > _maxTicks)
            {
                _maxTicks = other._maxTicks;
            }

            for (var i = 0; i < TotalBuckets; i++)
            {
                _buckets[i] += other._buckets[i];
            }
        }

        public double PercentileMicroseconds(double quantile)
        {
            if (_count == 0)
            {
                return 0.0;
            }

            var target = (long)Math.Ceiling(_count * quantile);
            long cumulative = 0;
            for (var i = 0; i < TotalBuckets; i++)
            {
                cumulative += _buckets[i];
                if (cumulative >= target)
                {
                    return Math.Min(BucketUpperBoundUs(i), MaxMicroseconds);
                }
            }

            return MaxMicroseconds;
        }

        private double BucketUpperBoundUs(int idx)
        {
            if (idx < Tier0Count)
            {
                return (idx + 1) * 0.5;
            }

            idx -= Tier0Count;
            if (idx < Tier1Count)
            {
                return 1_000.0 + ((idx + 1) * 5.0);
            }

            idx -= Tier1Count;
            if (idx < Tier2Count)
            {
                return 10_000.0 + ((idx + 1) * 50.0);
            }

            idx -= Tier2Count;
            if (idx < Tier3Count)
            {
                return 100_000.0 + ((idx + 1) * 1_000.0);
            }

            return MaxMicroseconds;
        }
    }
}

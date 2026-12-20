using System.IO.Compression;
using System.Text.Json;
using Axon;
using BenchmarkDotNet.Running;
using ToonDotNet = ToonFormat.Toon;
using ToonFormatEncoder = Toon.Format.ToonEncoder;
using ToonNetSerializer = ToonNet.Core.Serialization.ToonSerializer;

namespace Axon.Performance;

public static class Program
{
    private const string AxonV2Label = "AXON v2 (CompactLlm)";
    private const string ToonNetLabel = "TOON (ToonNet.Core)";
    private const string ToonFormatLabel = "TOON (Toon.Format)";
    private const string UsersBlockName = "Users";

    private static readonly AxonSerializerOptions AxonCommaOptions = new()
    {
        Delimiter = AxonDelimiter.Comma,
    };

    private static readonly AxonSerializerOptions AxonTabOptions = new()
    {
        Delimiter = AxonDelimiter.Tab,
    };

    public static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--tokens")
        {
            PrintTokenEfficiencyReport();
            return;
        }

        if (args.Length > 0 && args[0] == "--wire")
        {
            PrintWireSizeReport();
            return;
        }

        if (args.Length > 0 && args[0] == "--verify")
        {
            RunVerificationChecks();
            return;
        }

        if (args.Length > 0 && args[0] == "--gc-load")
        {
            GcLoadProbe.Run(args[1..]);
            return;
        }

        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
    }

    private static void PrintTokenEfficiencyReport()
    {
        Console.WriteLine(new string('=', 105));
        Console.WriteLine("             REAL BPE TOKEN EFFICIENCY REPORT (Microsoft.ML.Tokenizers: o200k_base & cl100k_base)");
        Console.WriteLine(new string('=', 105));

        var employees = TestDataGenerator.GenerateEmployeesSg(100);
        var orders = TestDataGenerator.GenerateOrdersSg(100);
        var repos = TestDataGenerator.GenerateReposSg(500);
        var metrics = TestDataGenerator.GenerateMetricsSg(1000);
        var nestedUsers = TestDataGenerator.GenerateNestedUsers(50, ordersPerUser: 2, itemsPerOrder: 3);

        PrintDataset(
            "1. 100 Employees (7 cols)",
            JsonSerializer.Serialize(employees, PerfJsonContext.Default.ListEmployeeSg),
            [
                ("AXON v1 (| pipe)", AxonSerializer.Serialize(employees, EmployeeSg.AxonTypeInfo)),
                ("AXON v1 (, comma)", AxonSerializer.Serialize(employees, EmployeeSg.AxonTypeInfo, AxonCommaOptions)),
                ("AXON v1 (\\t tab)", AxonSerializer.Serialize(employees, EmployeeSg.AxonTypeInfo, AxonTabOptions)),
                (AxonV2Label, AxonSerializer.Serialize(employees, EmployeeSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm)),
                (ToonNetLabel, ToonNetSerializer.Serialize(employees)),
                (ToonFormatLabel, ToonFormatEncoder.Encode(employees)),
            ]);

        PrintDataset(
            "2. 100 Orders (16 cols, nullable ShippedDate)",
            JsonSerializer.Serialize(orders, PerfJsonContext.Default.ListOrderSg),
            [
                ("AXON v1 (| pipe)", AxonSerializer.Serialize(orders, OrderSg.AxonTypeInfo)),
                ("AXON v1 (, comma)", AxonSerializer.Serialize(orders, OrderSg.AxonTypeInfo, AxonCommaOptions)),
                (AxonV2Label, AxonSerializer.Serialize(orders, OrderSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm)),
                (ToonNetLabel, ToonNetSerializer.Serialize(orders)),
                (ToonFormatLabel, ToonFormatEncoder.Encode(orders)),
            ]);

        PrintDataset(
            "3. 500 GitHubRepos (22 cols, 3 DateTimes)",
            JsonSerializer.Serialize(repos, PerfJsonContext.Default.ListGitHubRepoSg),
            [
                ("AXON v1 (| pipe)", AxonSerializer.Serialize(repos, GitHubRepoSg.AxonTypeInfo)),
                ("AXON v1 (, comma)", AxonSerializer.Serialize(repos, GitHubRepoSg.AxonTypeInfo, AxonCommaOptions)),
                (AxonV2Label, AxonSerializer.Serialize(repos, GitHubRepoSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm)),
                (ToonNetLabel, ToonNetSerializer.Serialize(repos)),
                (ToonFormatLabel, ToonFormatEncoder.Encode(repos)),
            ]);

        PrintDataset(
            "4. 1,000 Metrics (6 cols, TimeSeries lossless)",
            JsonSerializer.Serialize(metrics, PerfJsonContext.Default.ListMetricRecordSg),
            [
                ("AXON v1 Standard (|)", AxonSerializer.Serialize(metrics, MetricRecordSg.AxonTypeInfo)),
                ("AXON v1 Standard (,)", AxonSerializer.Serialize(metrics, MetricRecordSg.AxonTypeInfo, AxonCommaOptions)),
                ("AXON v1 TimeSeries (|)", AxonSerializer.SerializeTimeSeries(metrics, MetricRecordSg.AxonTypeInfo)),
                ("AXON v1 TimeSeries (,)", AxonSerializer.SerializeTimeSeries(metrics, MetricRecordSg.AxonTypeInfo, AxonCommaOptions)),
                (AxonV2Label, AxonSerializer.Serialize(metrics, MetricRecordSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm)),
                (ToonNetLabel, ToonNetSerializer.Serialize(metrics)),
                (ToonFormatLabel, ToonFormatEncoder.Encode(metrics)),
            ]);

        PrintDataset(
            "5. Nested Graph (50 Users -> 100 Orders -> 300 Items)",
            JsonSerializer.Serialize(nestedUsers, PerfJsonContext.Default.ListNestedUser),
            [
                ("AXON v1 Relational (|)", AxonSerializer.Serialize(nestedUsers, UsersBlockName)),
                ("AXON v1 Relational (,)", AxonSerializer.Serialize(nestedUsers, AxonCommaOptions, UsersBlockName)),
                ("AXON v2 CompactLlm Rel", AxonSerializer.Serialize(nestedUsers, AxonSerializerOptions.CompactLlm, UsersBlockName)),
                ("TOON Nested (ToonNet)", ToonNetSerializer.Serialize(nestedUsers)),
                ("TOON Nested (Official)", ToonFormatEncoder.Encode(nestedUsers)),
            ]);
    }

    private static void PrintWireSizeReport()
    {
        Console.WriteLine(new string('=', 96));
        Console.WriteLine("               WIRE SIZE REPORT (Raw UTF-8, Columnar Binary v3, Zstandard, GZip)");
        Console.WriteLine(new string('=', 96));

        var employees = TestDataGenerator.GenerateEmployees(1000);
        var employeesSg = TestDataGenerator.GenerateEmployeesSg(1000);
        var repos = TestDataGenerator.GenerateRepos(500);
        var reposSg = TestDataGenerator.GenerateReposSg(500);
        var metrics = TestDataGenerator.GenerateMetrics(1000);
        var metricsSg = TestDataGenerator.GenerateMetricsSg(1000);

        PrintWireDataset(
            "1. 1,000 Employees (7 cols)",
            JsonSerializer.SerializeToUtf8Bytes(employeesSg, PerfJsonContext.Default.ListEmployeeSg),
            AxonSerializer.SerializeToUtf8Bytes(employeesSg, EmployeeSg.AxonTypeInfo),
            AxonSerializer.SerializeToUtf8Bytes(employeesSg, EmployeeSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm),
            AxonBinarySerializer.SerializeBinary(employees),
            AxonBinarySerializer.SerializeBinary(employees, AxonCompressionAlgorithm.Zstandard));

        PrintWireDataset(
            "2. 500 GitHubRepos (22 cols, 3 DateTimes)",
            JsonSerializer.SerializeToUtf8Bytes(reposSg, PerfJsonContext.Default.ListGitHubRepoSg),
            AxonSerializer.SerializeToUtf8Bytes(reposSg, GitHubRepoSg.AxonTypeInfo),
            AxonSerializer.SerializeToUtf8Bytes(reposSg, GitHubRepoSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm),
            AxonBinarySerializer.SerializeBinary(repos),
            AxonBinarySerializer.SerializeBinary(repos, AxonCompressionAlgorithm.Zstandard));

        PrintWireDataset(
            "3. 1,000 Metrics (6 cols, TimeSeries)",
            JsonSerializer.SerializeToUtf8Bytes(metricsSg, PerfJsonContext.Default.ListMetricRecordSg),
            AxonSerializer.SerializeToUtf8Bytes(metricsSg, MetricRecordSg.AxonTypeInfo),
            AxonSerializer.SerializeToUtf8Bytes(metricsSg, MetricRecordSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm),
            AxonBinarySerializer.SerializeBinary(metrics),
            AxonBinarySerializer.SerializeBinary(metrics, AxonCompressionAlgorithm.Zstandard));
    }

    private static void PrintWireDataset(
        string title,
        byte[] jsonUtf8,
        byte[] axonV1Utf8,
        byte[] axonV2Utf8,
        byte[] binaryV3,
        byte[] binaryV3Zstd)
    {
        var jsonGzip = AxonCompression.Compress(jsonUtf8, AxonCompressionAlgorithm.GZip);
        var jsonZstd = AxonCompression.CompressZstandard(jsonUtf8);
        var axonV1Zstd = AxonCompression.CompressZstandard(axonV1Utf8);
        var axonV2Zstd = AxonCompression.CompressZstandard(axonV2Utf8);

        (string Label, int Bytes)[] rows =
        [
            ("JSON UTF-8 (compact)", jsonUtf8.Length),
            ("JSON UTF-8 + GZip", jsonGzip.Length),
            ("JSON UTF-8 + Zstd (q3)", jsonZstd.Length),
            ("AXON v1 UTF-8", axonV1Utf8.Length),
            ("AXON v2 CompactLlm UTF-8", axonV2Utf8.Length),
            ("AXON v1 UTF-8 + Zstd", axonV1Zstd.Length),
            ("AXON v2 UTF-8 + Zstd", axonV2Zstd.Length),
            ("AXON Binary v3 (columnar)", binaryV3.Length),
            ("AXON Binary v3 + Zstd", binaryV3Zstd.Length),
        ];

        Console.WriteLine($"\n{title}");
        Console.WriteLine(new string('-', 72));
        Console.WriteLine($"{"Format",-30} {"Bytes",12} {"vs JSON",12} {"Ratio",12}");
        Console.WriteLine(new string('-', 72));
        foreach (var (label, bytes) in rows)
        {
            var delta = (double)(bytes - jsonUtf8.Length) / jsonUtf8.Length * 100.0;
            var ratio = (double)jsonUtf8.Length / bytes;
            Console.WriteLine($"{label,-30} {bytes,12:N0} {delta,11:F1}% {ratio,11:F2}x");
        }
    }

    private static void PrintDataset(string title, string json, (string Label, string Payload)[] variants)
    {
        var jsonM = TokenCounter.GetMetrics(json);
        Console.WriteLine($"\n{title}");
        Console.WriteLine(new string('-', 105));
        Console.WriteLine($"{"Format",-26} {"UTF-8 Bytes",12} {"o200k_base",12} {"vs JSON",10} {"cl100k_base",12} {"vs JSON",10} {"B/Tok",8}");
        Console.WriteLine(new string('-', 105));
        Console.WriteLine($"{"JSON (compact)",-26} {jsonM.Bytes,12:N0} {jsonM.TokensO200k,12:N0} {"0.0%",10} {jsonM.TokensCl100k,12:N0} {"0.0%",10} {jsonM.BytesPerTokenO200k,8:F2}");

        foreach (var (label, payload) in variants)
        {
            var m = TokenCounter.GetMetrics(payload);
            var deltaO = (double)(m.TokensO200k - jsonM.TokensO200k) / jsonM.TokensO200k * 100.0;
            var deltaC = (double)(m.TokensCl100k - jsonM.TokensCl100k) / jsonM.TokensCl100k * 100.0;
            Console.WriteLine($"{label,-26} {m.Bytes,12:N0} {m.TokensO200k,12:N0} {deltaO,9:F1}% {m.TokensCl100k,12:N0} {deltaC,9:F1}% {m.BytesPerTokenO200k,8:F2}");
        }
    }

#pragma warning disable S3776 // Linear end-to-end verification checklist across all benchmark datasets.
    private static void RunVerificationChecks()
#pragma warning restore S3776
    {
        Console.WriteLine("Running strict lossless round-trip verification across all datasets...");

        // 1. Employees SG + Reflection
        var empSg = TestDataGenerator.GenerateEmployeesSg(100);
        var empAxon = AxonSerializer.Serialize(empSg, EmployeeSg.AxonTypeInfo);
        var empRestored = AxonSerializer.DeserializeFast(empAxon, EmployeeSg.AxonTypeInfo, strict: true);
        Ensure(
            empRestored.Count == empSg.Count && empRestored[0].Salary == empSg[0].Salary && empRestored[^1].Email == empSg[^1].Email,
            "EmployeeSg round-trip");

        // 2. Orders SG (nullable DateTime? ShippedDate in strict mode)
        var ordersSg = TestDataGenerator.GenerateOrdersSg(100);
        var ordersAxon = AxonSerializer.Serialize(ordersSg, OrderSg.AxonTypeInfo);
        var ordersRestored = AxonSerializer.DeserializeFast(ordersAxon, OrderSg.AxonTypeInfo, strict: true);
        Ensure(ordersRestored.Count == ordersSg.Count, "OrderSg count");
        for (var i = 0; i < ordersSg.Count; i++)
        {
            Ensure(
                ordersRestored[i].OrderId == ordersSg[i].OrderId
                && ordersRestored[i].ShippedDate == ordersSg[i].ShippedDate
                && ordersRestored[i].Total == ordersSg[i].Total,
                $"OrderSg[{i}]");
        }

        // 3. GitHubRepos SG (22 cols)
        var reposSg = TestDataGenerator.GenerateReposSg(500);
        var reposAxon = AxonSerializer.Serialize(reposSg, GitHubRepoSg.AxonTypeInfo);
        var reposRestored = AxonSerializer.DeserializeFast(reposAxon, GitHubRepoSg.AxonTypeInfo, strict: true);
        Ensure(reposRestored.Count == reposSg.Count && reposRestored[^1].PushedAt == reposSg[^1].PushedAt, "GitHubRepoSg round-trip");

        // 4. Metrics TimeSeries lossless round-trip
        var metricsSg = TestDataGenerator.GenerateMetricsSg(1000);
        var tsAxon = AxonSerializer.SerializeTimeSeries(metricsSg, MetricRecordSg.AxonTypeInfo);
        var tsRestored = AxonSerializer.DeserializeFast(tsAxon, MetricRecordSg.AxonTypeInfo, strict: true);
        Ensure(tsRestored.Count == metricsSg.Count, "MetricRecordSg TimeSeries count");
        for (var i = 0; i < metricsSg.Count; i++)
        {
            Ensure(
                tsRestored[i].Timestamp == metricsSg[i].Timestamp
                && BitConverter.DoubleToInt64Bits(tsRestored[i].Revenue) == BitConverter.DoubleToInt64Bits(metricsSg[i].Revenue)
                && BitConverter.DoubleToInt64Bits(tsRestored[i].BounceRate) == BitConverter.DoubleToInt64Bits(metricsSg[i].BounceRate),
                $"MetricRecordSg[{i}]");
        }

        // 5. Nested relational round-trip
        var nested = TestDataGenerator.GenerateNestedUsers(50, 2, 3);
        var relAxon = AxonSerializer.Serialize(nested, UsersBlockName);
        var relRestored = AxonSerializer.Deserialize<NestedUser>(relAxon, strict: true);
        Ensure(
            relRestored.Count == 50
            && relRestored[0].Orders.Count == 2
            && relRestored[0].Orders[0].Items.Count == 3
            && relRestored[49].Orders[1].Items[2].Sku == nested[49].Orders[1].Items[2].Sku,
            "NestedUser relational round-trip");

        // 5b. AXON v2 CompactLlm strict lossless round-trip across ALL 5 datasets (UTF-16 + UTF-8)
        var empV2 = AxonSerializer.Serialize(empSg, EmployeeSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        var empV2Restored = AxonSerializer.Deserialize(empV2, EmployeeSg.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        Ensure(empV2Restored.Count == empSg.Count, "EmployeeSg v2 count");
        for (var i = 0; i < empSg.Count; i++)
        {
            Ensure(
                empV2Restored[i].Id == empSg[i].Id
                && empV2Restored[i].Name == empSg[i].Name
                && empV2Restored[i].Email == empSg[i].Email
                && empV2Restored[i].Department == empSg[i].Department
                && empV2Restored[i].Salary == empSg[i].Salary
                && empV2Restored[i].YearsExperience == empSg[i].YearsExperience
                && empV2Restored[i].Active == empSg[i].Active,
                $"EmployeeSg v2[{i}]");
        }

        var empV2Utf8 = AxonSerializer.SerializeToUtf8Bytes(empSg, EmployeeSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        var empV2Utf8Restored = AxonSerializer.Deserialize(empV2Utf8, EmployeeSg.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        Ensure(empV2Utf8Restored.Count == empSg.Count && empV2Utf8Restored[^1].Department == empSg[^1].Department, "EmployeeSg v2 UTF-8");

        var ordV2 = AxonSerializer.Serialize(ordersSg, OrderSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        var ordV2Restored = AxonSerializer.Deserialize(ordV2, OrderSg.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        Ensure(ordV2Restored.Count == ordersSg.Count, "OrderSg v2 count");
        for (var i = 0; i < ordersSg.Count; i++)
        {
            Ensure(
                ordV2Restored[i].OrderId == ordersSg[i].OrderId
                && ordV2Restored[i].ShippedDate == ordersSg[i].ShippedDate
                && ordV2Restored[i].OrderDate == ordersSg[i].OrderDate
                && ordV2Restored[i].Status == ordersSg[i].Status
                && ordV2Restored[i].Total == ordersSg[i].Total,
                $"OrderSg v2[{i}]");
        }

        var repoV2 = AxonSerializer.Serialize(reposSg, GitHubRepoSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        var repoV2Restored = AxonSerializer.Deserialize(repoV2, GitHubRepoSg.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        Ensure(repoV2Restored.Count == reposSg.Count, "GitHubRepoSg v2 count");
        for (var i = 0; i < reposSg.Count; i++)
        {
            Ensure(
                repoV2Restored[i].Id == reposSg[i].Id
                && repoV2Restored[i].FullName == reposSg[i].FullName
                && repoV2Restored[i].Language == reposSg[i].Language
                && repoV2Restored[i].License == reposSg[i].License
                && repoV2Restored[i].CreatedAt == reposSg[i].CreatedAt
                && repoV2Restored[i].UpdatedAt == reposSg[i].UpdatedAt
                && repoV2Restored[i].PushedAt == reposSg[i].PushedAt
                && repoV2Restored[i].Fork == reposSg[i].Fork
                && repoV2Restored[i].Archived == reposSg[i].Archived
                && repoV2Restored[i].Private == reposSg[i].Private
                && repoV2Restored[i].Disabled == reposSg[i].Disabled
                && repoV2Restored[i].DefaultBranch == reposSg[i].DefaultBranch,
                $"GitHubRepoSg v2[{i}]");
        }

        var metV2 = AxonSerializer.Serialize(metricsSg, MetricRecordSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        var metV2Restored = AxonSerializer.Deserialize(metV2, MetricRecordSg.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        Ensure(metV2Restored.Count == metricsSg.Count, "MetricRecordSg v2 count");
        for (var i = 0; i < metricsSg.Count; i++)
        {
            Ensure(
                metV2Restored[i].Timestamp == metricsSg[i].Timestamp
                && BitConverter.DoubleToInt64Bits(metV2Restored[i].Revenue) == BitConverter.DoubleToInt64Bits(metricsSg[i].Revenue)
                && BitConverter.DoubleToInt64Bits(metV2Restored[i].BounceRate) == BitConverter.DoubleToInt64Bits(metricsSg[i].BounceRate),
                $"MetricRecordSg v2[{i}]");
        }

        var relV2 = AxonSerializer.Serialize(nested, AxonSerializerOptions.CompactLlm, UsersBlockName);
        var relV2Restored = AxonSerializer.Deserialize<NestedUser>(relV2, strict: true);
        Ensure(
            relV2Restored.Count == 50
            && relV2Restored[0].Orders.Count == 2
            && relV2Restored[0].Orders[0].Items.Count == 3
            && relV2Restored[49].Orders[1].Items[2].Sku == nested[49].Orders[1].Items[2].Sku,
            "NestedUser v2 relational round-trip");

        // 5c. Binary v3 columnar + Zstandard strict lossless round-trip
        var empFull = TestDataGenerator.GenerateEmployees(100);
        var binV3 = AxonBinarySerializer.SerializeBinary(empFull, AxonCompressionAlgorithm.Zstandard);
        var binRestored = AxonBinarySerializer.DeserializeBinary<Employee>(binV3);
        Ensure(binRestored.Count == empFull.Count && binRestored[^1].Salary == empFull[^1].Salary, "Binary v3 + Zstd round-trip");

        var zstdPayload = AxonCompression.SerializeZstandard(empSg.ToArray().AsSpan(), EmployeeSg.AxonTypeInfo);
        var zstdRestored = AxonCompression.DeserializeZstandard(zstdPayload, EmployeeSg.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        Ensure(zstdRestored.Count == empSg.Count && zstdRestored[^1].Email == empSg[^1].Email, "AXON UTF-8 + Zstd round-trip");

        // 6. Verify decimal precision comparison against Toon.DotNet
        var emp = TestDataGenerator.GenerateEmployees(10);
        var tdRestored = ToonDotNet.Decode<List<Employee>>(ToonDotNet.Encode(emp));
        var tdExact = tdRestored is not null && tdRestored[0].Salary == emp[0].Salary;
        Console.WriteLine($"  AXON decimal exact match: True ({empSg[0].Salary} -> {empRestored[0].Salary})");
        Console.WriteLine($"  Toon.DotNet decimal exact match: {tdExact} ({emp[0].Salary} -> {tdRestored?[0].Salary})");
        Console.WriteLine("All AXON strict round-trip verification checks PASSED.");
    }

    private static void Ensure(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"Verification failed: {message}");
        }
    }
}

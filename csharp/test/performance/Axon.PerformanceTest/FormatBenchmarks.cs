using System.Runtime;
using System.Text.Json;
using Axon;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;
using Cysharp.AI.Converters;
using ToonDotNet = ToonFormat.Toon;
using ToonFormatDecoder = Toon.Format.ToonDecoder;
using ToonFormatEncoder = Toon.Format.ToonEncoder;
using ToonNetSerializer = ToonNet.Core.Serialization.ToonSerializer;

namespace Axon.Performance;

public sealed class PerfBenchmarkConfig : ManualConfig
{
    public PerfBenchmarkConfig()
    {
        AddJob(Job.ShortRun
            .WithWarmupCount(3)
            .WithIterationCount(8)
            .WithGcServer(GCSettings.IsServerGC)
            .WithId("ShortRun"));

        SummaryStyle = SummaryStyle.Default.WithRatioStyle(RatioStyle.Trend);
    }
}

[Config(typeof(PerfBenchmarkConfig))]
[MemoryDiagnoser]
[RankColumn]
public class EmployeeSerializeBenchmarks
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private List<Employee> _employees = null!;
    private List<EmployeeSg> _employeesSg = null!;
    private EmployeeSg[] _employeesSgArray = null!;

    [GlobalSetup]
    public void Setup()
    {
        _employees = TestDataGenerator.GenerateEmployees(1000);
        _employeesSg = TestDataGenerator.GenerateEmployeesSg(1000);
        _employeesSgArray = [.. _employeesSg];
    }

    [Benchmark(Description = "AXON (SourceGen)")]
    public string AxonSourceGen() => AxonSerializer.Serialize(_employeesSg, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "AXON (Reflection)")]
    public string AxonReflection() => AxonSerializer.Serialize(_employees);

    [Benchmark(Description = "ToonNet.Core 4.0.2 (SourceGen)")]
    public string ToonNetCoreSourceGen() => ToonNetSerializer.Serialize(_employeesSg);

    [Benchmark(Description = "ToonNet.Core 4.0.2 (Reflection)")]
    public string ToonNetCoreReflection() => ToonNetSerializer.Serialize(_employees);

    [Benchmark(Description = "Cysharp ToonEncoder 2.0.0 (SG)")]
    public string CysharpSourceGen() => Axon_Performance_EmployeeSgTabularArrayConverter.EncodeAsTabularArray(_employeesSgArray);

    [Benchmark(Description = "System.Text.Json (SourceGen)")]
    public string StjSourceGen() => JsonSerializer.Serialize(_employeesSg, PerfJsonContext.Default.ListEmployeeSg);

    [Benchmark(Baseline = true, Description = "System.Text.Json (Reflection)")]
    public string StjReflection() => JsonSerializer.Serialize(_employees, JsonOptions);

    [Benchmark(Description = "Toon.DotNet 4.1.1")]
    public string ToonDotNetEncode() => ToonDotNet.Encode(_employees);

    [Benchmark(Description = "Toon.Format 1.0.0 (Official)")]
    public string ToonFormatOfficial() => ToonFormatEncoder.Encode(_employees);
}

[Config(typeof(PerfBenchmarkConfig))]
[MemoryDiagnoser]
[RankColumn]
public class EmployeeDeserializeBenchmarks
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly AxonSerializerOptions DedupOptions = new()
    {
        DeduplicateStrings = true,
    };

    private string _axonSg = null!;
    private string _axonRefl = null!;
    private string _toonNetSg = null!;
    private string _toonNetRefl = null!;
    private string _toonFormat = null!;
    private string _toonDotNet = null!;
    private string _jsonSg = null!;
    private string _jsonRefl = null!;

    [GlobalSetup]
    public void Setup()
    {
        var employees = TestDataGenerator.GenerateEmployees(1000);
        var employeesSg = TestDataGenerator.GenerateEmployeesSg(1000);

        _axonSg = AxonSerializer.Serialize(employeesSg, EmployeeSg.AxonTypeInfo);
        _axonRefl = AxonSerializer.Serialize(employees);
        _toonNetSg = ToonNetSerializer.Serialize(employeesSg);
        _toonNetRefl = ToonNetSerializer.Serialize(employees);
        _toonFormat = ToonFormatEncoder.Encode(employees);
        _toonDotNet = ToonDotNet.Encode(employees);
        _jsonSg = JsonSerializer.Serialize(employeesSg, PerfJsonContext.Default.ListEmployeeSg);
        _jsonRefl = JsonSerializer.Serialize(employees, JsonOptions);
    }

    [Benchmark(Description = "AXON Parse (untyped)")]
    public object AxonParseUntyped() => AxonParser.Parse(_axonRefl);

    [Benchmark(Description = "AXON Deserialize (SourceGen)")]
    public IList<EmployeeSg> AxonSourceGen() => AxonSerializer.Deserialize(_axonSg, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "AXON Deserialize (SG, strict)")]
    public IList<EmployeeSg> AxonSourceGenStrict() => AxonSerializer.DeserializeFast(_axonSg, EmployeeSg.AxonTypeInfo, strict: true);

    [Benchmark(Description = "AXON Deserialize (SG, dedup)")]
    public IList<EmployeeSg> AxonSourceGenDedup() => AxonSerializer.Deserialize(_axonSg, EmployeeSg.AxonTypeInfo, DedupOptions);

    [Benchmark(Description = "AXON Deserialize (Reflection)")]
    public IList<Employee> AxonReflection() => AxonSerializer.Deserialize<Employee>(_axonRefl);

    [Benchmark(Description = "AXON DeserializeFast (Refl, strict)")]
    public IList<Employee> AxonReflectionStrict() => AxonSerializer.DeserializeFast<Employee>(_axonRefl, strict: true);

    [Benchmark(Description = "ToonNet.Core 4.0.2 (SourceGen)")]
    public List<EmployeeSg>? ToonNetCoreSourceGen() => ToonNetSerializer.Deserialize<List<EmployeeSg>>(_toonNetSg);

    [Benchmark(Description = "ToonNet.Core 4.0.2 (Reflection)")]
    public List<Employee>? ToonNetCoreReflection() => ToonNetSerializer.Deserialize<List<Employee>>(_toonNetRefl);

    [Benchmark(Description = "System.Text.Json (SourceGen)")]
    public List<EmployeeSg>? StjSourceGen() => JsonSerializer.Deserialize(_jsonSg, PerfJsonContext.Default.ListEmployeeSg);

    [Benchmark(Baseline = true, Description = "System.Text.Json (Reflection)")]
    public List<Employee>? StjReflection() => JsonSerializer.Deserialize<List<Employee>>(_jsonRefl, JsonOptions);

    [Benchmark(Description = "Toon.Format 1.0.0 (Official)")]
    public List<Employee>? ToonFormatOfficial() => ToonFormatDecoder.Decode<List<Employee>>(_toonFormat);

    [Benchmark(Description = "Toon.DotNet 4.1.1")]
    public List<Employee>? ToonDotNetDecode() => ToonDotNet.Decode<List<Employee>>(_toonDotNet);
}

[Config(typeof(PerfBenchmarkConfig))]
[MemoryDiagnoser]
[RankColumn]
public class WideRepoBenchmarks
{
    private List<GitHubRepo> _repos = null!;
    private List<GitHubRepoSg> _reposSg = null!;
    private GitHubRepoSg[] _reposSgArray = null!;
    private string _axonSg = null!;
    private string _axonRefl = null!;
    private string _toonNetSg = null!;
    private string _toonNetRefl = null!;
    private string _toonFormat = null!;
    private string _toonDotNet = null!;
    private string _jsonSg = null!;

    [GlobalSetup]
    public void Setup()
    {
        _repos = TestDataGenerator.GenerateRepos(500);
        _reposSg = TestDataGenerator.GenerateReposSg(500);
        _reposSgArray = [.. _reposSg];

        _axonSg = AxonSerializer.Serialize(_reposSg, GitHubRepoSg.AxonTypeInfo);
        _axonRefl = AxonSerializer.Serialize(_repos);
        _toonNetSg = ToonNetSerializer.Serialize(_reposSg);
        _toonNetRefl = ToonNetSerializer.Serialize(_repos);
        _toonFormat = ToonFormatEncoder.Encode(_repos);
        _toonDotNet = ToonDotNet.Encode(_repos);
        _jsonSg = JsonSerializer.Serialize(_reposSg, PerfJsonContext.Default.ListGitHubRepoSg);
    }

    [Benchmark(Description = "SER: AXON (SourceGen)")]
    public string SerAxonSourceGen() => AxonSerializer.Serialize(_reposSg, GitHubRepoSg.AxonTypeInfo);

    [Benchmark(Description = "SER: AXON (Reflection)")]
    public string SerAxonReflection() => AxonSerializer.Serialize(_repos);

    [Benchmark(Description = "SER: ToonNet.Core 4.0.2 (SG)")]
    public string SerToonNetCoreSourceGen() => ToonNetSerializer.Serialize(_reposSg);

    [Benchmark(Description = "SER: ToonNet.Core 4.0.2 (Refl)")]
    public string SerToonNetCoreReflection() => ToonNetSerializer.Serialize(_repos);

    [Benchmark(Description = "SER: Cysharp ToonEncoder (SG)")]
    public string SerCysharpSourceGen() => Axon_Performance_GitHubRepoSgTabularArrayConverter.EncodeAsTabularArray(_reposSgArray);

    [Benchmark(Baseline = true, Description = "SER: System.Text.Json (SG)")]
    public string SerStjSourceGen() => JsonSerializer.Serialize(_reposSg, PerfJsonContext.Default.ListGitHubRepoSg);

    [Benchmark(Description = "SER: Toon.Format 1.0.0 (Official)")]
    public string SerToonFormatOfficial() => ToonFormatEncoder.Encode(_repos);

    [Benchmark(Description = "SER: Toon.DotNet 4.1.1")]
    public string SerToonDotNetEncode() => ToonDotNet.Encode(_repos);

    [Benchmark(Description = "DESER: AXON (SourceGen)")]
    public IList<GitHubRepoSg> DeserAxonSourceGen() => AxonSerializer.Deserialize(_axonSg, GitHubRepoSg.AxonTypeInfo);

    [Benchmark(Description = "DESER: AXON (SG, strict)")]
    public IList<GitHubRepoSg> DeserAxonSourceGenStrict() => AxonSerializer.DeserializeFast(_axonSg, GitHubRepoSg.AxonTypeInfo, strict: true);

    [Benchmark(Description = "DESER: AXON (SG, dedup)")]
    public IList<GitHubRepoSg> DeserAxonSourceGenDedup() => AxonSerializer.Deserialize(_axonSg, GitHubRepoSg.AxonTypeInfo, new AxonSerializerOptions { DeduplicateStrings = true });

    [Benchmark(Description = "DESER: AXON (Reflection)")]
    public IList<GitHubRepo> DeserAxonReflection() => AxonSerializer.Deserialize<GitHubRepo>(_axonRefl);

    [Benchmark(Description = "DESER: ToonNet.Core 4.0.2 (SG)")]
    public List<GitHubRepoSg>? DeserToonNetCoreSourceGen() => ToonNetSerializer.Deserialize<List<GitHubRepoSg>>(_toonNetSg);

    [Benchmark(Description = "DESER: ToonNet.Core 4.0.2 (Refl)")]
    public List<GitHubRepo>? DeserToonNetCoreReflection() => ToonNetSerializer.Deserialize<List<GitHubRepo>>(_toonNetRefl);

    [Benchmark(Description = "DESER: System.Text.Json (SG)")]
    public List<GitHubRepoSg>? DeserStjSourceGen() => JsonSerializer.Deserialize(_jsonSg, PerfJsonContext.Default.ListGitHubRepoSg);

    [Benchmark(Description = "DESER: Toon.Format 1.0.0 (Official)")]
    public List<GitHubRepo>? DeserToonFormatOfficial() => ToonFormatDecoder.Decode<List<GitHubRepo>>(_toonFormat);

    [Benchmark(Description = "DESER: Toon.DotNet 4.1.1")]
    public List<GitHubRepo>? DeserToonDotNetDecode() => ToonDotNet.Decode<List<GitHubRepo>>(_toonDotNet);
}

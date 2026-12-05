using System.Buffers;
using System.Text.Json;
using Axon;
using BenchmarkDotNet.Attributes;

namespace Axon.Performance;

[Config(typeof(PerfBenchmarkConfig))]
[MemoryDiagnoser]
[RankColumn]
public class Utf8AndWireBenchmarks : IDisposable
{
    private static readonly AxonSerializerOptions DedupOptions = new()
    {
        DeduplicateStrings = true,
    };

    private List<Employee> _employees = null!;
    private List<EmployeeSg> _employeesSg = null!;
    private EmployeeSg[] _employeesSgArray = null!;
    private List<EmployeeUtf8Sg> _employeesUtf8 = null!;
    private AxonUtf8Buffer? _reusableBuffer;
    private byte[] _axonUtf8 = null!;
    private byte[] _axonV2Utf8 = null!;
    private byte[] _jsonUtf8 = null!;
    private byte[] _binaryV3 = null!;
    private byte[] _binaryV3Utf8 = null!;
    private byte[] _axonZstd = null!;

    [GlobalSetup]
    public void Setup()
    {
        _employees = TestDataGenerator.GenerateEmployees(1000);
        _employeesSg = TestDataGenerator.GenerateEmployeesSg(1000);
        _employeesSgArray = [.. _employeesSg];
        _employeesUtf8 = TestDataGenerator.GenerateEmployeesUtf8Sg(1000);
        _reusableBuffer?.Dispose();
        _reusableBuffer = new AxonUtf8Buffer(128 * 1024);

        _axonUtf8 = AxonSerializer.SerializeToUtf8Bytes(_employeesUtf8, EmployeeUtf8Sg.AxonTypeInfo);
        _axonV2Utf8 = AxonSerializer.SerializeToUtf8Bytes(_employeesUtf8, EmployeeUtf8Sg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        _jsonUtf8 = JsonSerializer.SerializeToUtf8Bytes(_employeesSg, PerfJsonContext.Default.ListEmployeeSg);
        _binaryV3 = AxonBinarySerializer.SerializeBinary(_employees);
        _binaryV3Utf8 = AxonBinarySerializer.SerializeBinary(_employeesUtf8);
        _axonZstd = AxonCompression.SerializeZstandard(_employeesSgArray.AsSpan(), EmployeeSg.AxonTypeInfo);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _reusableBuffer?.Dispose();
            _reusableBuffer = null;
        }
    }

    [Benchmark(Description = "SER UTF-8: AXON Utf8String (SG, reuse buf)")]
    public int SerAxonUtf8StringReuseBuf()
    {
        var buf = _reusableBuffer!;
        buf.Reset();
        AxonSerializer.SerializeTo(_employeesUtf8, buf, EmployeeUtf8Sg.AxonTypeInfo);
        return buf.Length;
    }

    [Benchmark(Description = "SER UTF-8: AXON Utf8String (SG, alloc)")]
    public byte[] SerAxonUtf8StringAlloc() => AxonSerializer.SerializeToUtf8Bytes(_employeesUtf8, EmployeeUtf8Sg.AxonTypeInfo);

    [Benchmark(Description = "SER UTF-8: AXON string (SG, alloc)")]
    public byte[] SerAxonUtf8Sg() => AxonSerializer.SerializeToUtf8Bytes(_employeesSg, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "SER UTF-8: AXON v2 CompactLlm (Utf8String)")]
    public byte[] SerAxonV2Utf8StringSg() => AxonSerializer.SerializeToUtf8Bytes(_employeesUtf8, EmployeeUtf8Sg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);

    [Benchmark(Description = "SER UTF-8: AXON v2 CompactLlm (string)")]
    public byte[] SerAxonV2Utf8Sg() => AxonSerializer.SerializeToUtf8Bytes(_employeesSg, EmployeeSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);

    [Benchmark(Baseline = true, Description = "SER UTF-8: System.Text.Json (SG)")]
    public byte[] SerStjUtf8Sg() => JsonSerializer.SerializeToUtf8Bytes(_employeesSg, PerfJsonContext.Default.ListEmployeeSg);

    [Benchmark(Description = "SER Binary v3: AXON Columnar (Utf8String)")]
    public byte[] SerAxonBinaryV3Utf8() => AxonBinarySerializer.SerializeBinary(_employeesUtf8);

    [Benchmark(Description = "SER Binary v3: AXON Columnar (string)")]
    public byte[] SerAxonBinaryV3() => AxonBinarySerializer.SerializeBinary(_employees);

    [Benchmark(Description = "SER Zstd: AXON UTF-8 + Zstd")]
    public byte[] SerAxonZstd() => AxonCompression.SerializeZstandard(_employeesSgArray.AsSpan(), EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: AXON Utf8String (SG, zero-copy)")]
    public IList<EmployeeUtf8Sg> DeserAxonUtf8StringSg() => AxonSerializer.Deserialize(_axonUtf8, EmployeeUtf8Sg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: AXON string (SG)")]
    public IList<EmployeeSg> DeserAxonUtf8Sg() => AxonSerializer.Deserialize(_axonUtf8, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: AXON string (SG, dedup)")]
    public IList<EmployeeSg> DeserAxonUtf8SgDedup() => AxonSerializer.Deserialize(_axonUtf8, EmployeeSg.AxonTypeInfo, DedupOptions);

    [Benchmark(Description = "DESER UTF-8: AXON v2 CompactLlm (Utf8String)")]
    public IList<EmployeeUtf8Sg> DeserAxonV2Utf8StringSg() => AxonSerializer.Deserialize(_axonV2Utf8, EmployeeUtf8Sg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: AXON v2 CompactLlm (string)")]
    public IList<EmployeeSg> DeserAxonV2Utf8Sg() => AxonSerializer.Deserialize(_axonV2Utf8, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: System.Text.Json (SG)")]
    public List<EmployeeSg>? DeserStjUtf8Sg() => JsonSerializer.Deserialize(_jsonUtf8, PerfJsonContext.Default.ListEmployeeSg);

    [Benchmark(Description = "DESER Binary v3: AXON Columnar (Utf8String)")]
    public IList<EmployeeUtf8Sg> DeserAxonBinaryV3Utf8() => AxonBinarySerializer.DeserializeBinary<EmployeeUtf8Sg>(_binaryV3Utf8);

    [Benchmark(Description = "DESER Binary v3: AXON Columnar (string)")]
    public IList<Employee> DeserAxonBinaryV3() => AxonBinarySerializer.DeserializeBinary<Employee>(_binaryV3);

    [Benchmark(Description = "DESER Zstd: AXON UTF-8 + Zstd")]
    public IList<EmployeeSg> DeserAxonZstd() => AxonCompression.DeserializeZstandard(_axonZstd, EmployeeSg.AxonTypeInfo);
}

[Config(typeof(PerfBenchmarkConfig))]
[MemoryDiagnoser]
[RankColumn]
public class WideRepoUtf8Benchmarks : IDisposable
{
    private List<GitHubRepo> _repos = null!;
    private List<GitHubRepoSg> _reposSg = null!;
    private List<GitHubRepoUtf8Sg> _reposUtf8 = null!;
    private AxonUtf8Buffer? _reusableBuffer;
    private byte[] _axonUtf8 = null!;
    private byte[] _axonV2Utf8 = null!;
    private byte[] _jsonUtf8 = null!;
    private byte[] _binaryV3 = null!;
    private byte[] _binaryV3Utf8 = null!;

    [GlobalSetup]
    public void Setup()
    {
        _repos = TestDataGenerator.GenerateRepos(500);
        _reposSg = TestDataGenerator.GenerateReposSg(500);
        _reposUtf8 = TestDataGenerator.GenerateReposUtf8Sg(500);
        _reusableBuffer?.Dispose();
        _reusableBuffer = new AxonUtf8Buffer(256 * 1024);

        _axonUtf8 = AxonSerializer.SerializeToUtf8Bytes(_reposUtf8, GitHubRepoUtf8Sg.AxonTypeInfo);
        _axonV2Utf8 = AxonSerializer.SerializeToUtf8Bytes(_reposUtf8, GitHubRepoUtf8Sg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        _jsonUtf8 = JsonSerializer.SerializeToUtf8Bytes(_reposSg, PerfJsonContext.Default.ListGitHubRepoSg);
        _binaryV3 = AxonBinarySerializer.SerializeBinary(_repos);
        _binaryV3Utf8 = AxonBinarySerializer.SerializeBinary(_reposUtf8);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _reusableBuffer?.Dispose();
            _reusableBuffer = null;
        }
    }

    [Benchmark(Description = "SER UTF-8: AXON Utf8String (SG, reuse buf)")]
    public int SerAxonUtf8StringReuseBuf()
    {
        var buf = _reusableBuffer!;
        buf.Reset();
        AxonSerializer.SerializeTo(_reposUtf8, buf, GitHubRepoUtf8Sg.AxonTypeInfo);
        return buf.Length;
    }

    [Benchmark(Description = "SER UTF-8: AXON Utf8String (SG, alloc)")]
    public byte[] SerAxonUtf8StringAlloc() => AxonSerializer.SerializeToUtf8Bytes(_reposUtf8, GitHubRepoUtf8Sg.AxonTypeInfo);

    [Benchmark(Description = "SER UTF-8: AXON string (SG, alloc)")]
    public byte[] SerAxonUtf8Sg() => AxonSerializer.SerializeToUtf8Bytes(_reposSg, GitHubRepoSg.AxonTypeInfo);

    [Benchmark(Description = "SER Binary v3: AXON Columnar (Utf8String)")]
    public byte[] SerAxonBinaryV3Utf8() => AxonBinarySerializer.SerializeBinary(_reposUtf8);

    [Benchmark(Description = "SER Binary v3: AXON Columnar (string)")]
    public byte[] SerAxonBinaryV3() => AxonBinarySerializer.SerializeBinary(_repos);

    [Benchmark(Baseline = true, Description = "SER UTF-8: System.Text.Json (SG)")]
    public byte[] SerStjUtf8Sg() => JsonSerializer.SerializeToUtf8Bytes(_reposSg, PerfJsonContext.Default.ListGitHubRepoSg);

    [Benchmark(Description = "DESER UTF-8: AXON Utf8String (SG, zero-copy)")]
    public IList<GitHubRepoUtf8Sg> DeserAxonUtf8StringSg() => AxonSerializer.Deserialize(_axonUtf8, GitHubRepoUtf8Sg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: AXON string (SG)")]
    public IList<GitHubRepoSg> DeserAxonUtf8Sg() => AxonSerializer.Deserialize(_axonUtf8, GitHubRepoSg.AxonTypeInfo);

    [Benchmark(Description = "DESER Binary v3: AXON Columnar (Utf8String)")]
    public IList<GitHubRepoUtf8Sg> DeserAxonBinaryV3Utf8() => AxonBinarySerializer.DeserializeBinary<GitHubRepoUtf8Sg>(_binaryV3Utf8);

    [Benchmark(Description = "DESER Binary v3: AXON Columnar (string)")]
    public IList<GitHubRepo> DeserAxonBinaryV3() => AxonBinarySerializer.DeserializeBinary<GitHubRepo>(_binaryV3);

    [Benchmark(Description = "DESER UTF-8: AXON v2 CompactLlm (Utf8String)")]
    public IList<GitHubRepoUtf8Sg> DeserAxonV2Utf8StringSg() => AxonSerializer.Deserialize(_axonV2Utf8, GitHubRepoUtf8Sg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: System.Text.Json (SG)")]
    public List<GitHubRepoSg>? DeserStjUtf8Sg() => JsonSerializer.Deserialize(_jsonUtf8, PerfJsonContext.Default.ListGitHubRepoSg);
}

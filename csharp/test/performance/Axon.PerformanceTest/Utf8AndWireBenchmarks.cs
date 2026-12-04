using System.Text.Json;
using Axon;
using BenchmarkDotNet.Attributes;

namespace Axon.Performance;

[Config(typeof(PerfBenchmarkConfig))]
[MemoryDiagnoser]
[RankColumn]
public class Utf8AndWireBenchmarks
{
    private static readonly AxonSerializerOptions DedupOptions = new()
    {
        DeduplicateStrings = true,
    };

    private List<Employee> _employees = null!;
    private List<EmployeeSg> _employeesSg = null!;
    private EmployeeSg[] _employeesSgArray = null!;
    private byte[] _axonUtf8 = null!;
    private byte[] _axonV2Utf8 = null!;
    private byte[] _jsonUtf8 = null!;
    private byte[] _binaryV3 = null!;
    private byte[] _axonZstd = null!;

    [GlobalSetup]
    public void Setup()
    {
        _employees = TestDataGenerator.GenerateEmployees(1000);
        _employeesSg = TestDataGenerator.GenerateEmployeesSg(1000);
        _employeesSgArray = [.. _employeesSg];

        _axonUtf8 = AxonSerializer.SerializeToUtf8Bytes(_employeesSg, EmployeeSg.AxonTypeInfo);
        _axonV2Utf8 = AxonSerializer.SerializeToUtf8Bytes(_employeesSg, EmployeeSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        _jsonUtf8 = JsonSerializer.SerializeToUtf8Bytes(_employeesSg, PerfJsonContext.Default.ListEmployeeSg);
        _binaryV3 = AxonBinarySerializer.SerializeBinary(_employees);
        _axonZstd = AxonCompression.SerializeZstandard(_employeesSgArray.AsSpan(), EmployeeSg.AxonTypeInfo);
    }

    [Benchmark(Description = "SER UTF-8: AXON (SG)")]
    public byte[] SerAxonUtf8Sg() => AxonSerializer.SerializeToUtf8Bytes(_employeesSg, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "SER UTF-8: AXON v2 CompactLlm")]
    public byte[] SerAxonV2Utf8Sg() => AxonSerializer.SerializeToUtf8Bytes(_employeesSg, EmployeeSg.AxonTypeInfo, AxonSerializerOptions.CompactLlm);

    [Benchmark(Baseline = true, Description = "SER UTF-8: System.Text.Json (SG)")]
    public byte[] SerStjUtf8Sg() => JsonSerializer.SerializeToUtf8Bytes(_employeesSg, PerfJsonContext.Default.ListEmployeeSg);

    [Benchmark(Description = "SER Binary v3: AXON Columnar")]
    public byte[] SerAxonBinaryV3() => AxonBinarySerializer.SerializeBinary(_employees);

    [Benchmark(Description = "SER Zstd: AXON UTF-8 + Zstd")]
    public byte[] SerAxonZstd() => AxonCompression.SerializeZstandard(_employeesSgArray.AsSpan(), EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: AXON (SG)")]
    public IList<EmployeeSg> DeserAxonUtf8Sg() => AxonSerializer.Deserialize(_axonUtf8, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: AXON (SG, dedup)")]
    public IList<EmployeeSg> DeserAxonUtf8SgDedup() => AxonSerializer.Deserialize(_axonUtf8, EmployeeSg.AxonTypeInfo, DedupOptions);

    [Benchmark(Description = "DESER UTF-8: AXON v2 CompactLlm")]
    public IList<EmployeeSg> DeserAxonV2Utf8Sg() => AxonSerializer.Deserialize(_axonV2Utf8, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "DESER UTF-8: System.Text.Json (SG)")]
    public List<EmployeeSg>? DeserStjUtf8Sg() => JsonSerializer.Deserialize(_jsonUtf8, PerfJsonContext.Default.ListEmployeeSg);

    [Benchmark(Description = "DESER Binary v3: AXON Columnar")]
    public IList<Employee> DeserAxonBinaryV3() => AxonBinarySerializer.DeserializeBinary<Employee>(_binaryV3);

    [Benchmark(Description = "DESER Zstd: AXON UTF-8 + Zstd")]
    public IList<EmployeeSg> DeserAxonZstd() => AxonCompression.DeserializeZstandard(_axonZstd, EmployeeSg.AxonTypeInfo);
}

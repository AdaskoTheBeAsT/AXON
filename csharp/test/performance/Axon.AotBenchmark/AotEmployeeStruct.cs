namespace Axon.AotBenchmark;

[AxonSerializable]
public partial struct AotEmployeeStruct
{
    public int Id { get; set; }

    public Utf8String Name { get; set; }

    public Utf8String Email { get; set; }

    public Utf8String Department { get; set; }

    public decimal Salary { get; set; }

    public int YearsExperience { get; set; }

    public bool Active { get; set; }
}

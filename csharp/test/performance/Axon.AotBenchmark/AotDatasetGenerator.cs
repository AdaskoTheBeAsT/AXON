namespace Axon.AotBenchmark;

internal static class AotDatasetGenerator
{
    private static readonly string[] Departments =
    [
        "Engineering",
        "Sales",
        "Marketing",
        "Product",
        "Finance",
        "HR",
        "Legal",
        "Operations",
    ];

    private static readonly string[] FirstNames =
    [
        "Alice",
        "Bob",
        "Carol",
        "David",
        "Emma",
        "Frank",
        "Grace",
        "Henry",
        "Ivy",
        "Jack",
    ];

    private static readonly string[] LastNames =
    [
        "Smith",
        "Johnson",
        "Williams",
        "Brown",
        "Jones",
        "Garcia",
        "Miller",
        "Davis",
        "Wilson",
        "Taylor",
    ];

    public static List<AotEmployeeString> GenerateStrings(int count, int seed = 42)
    {
#pragma warning disable S2245 // Deterministic seeded PRNG for reproducible benchmark data.
        var rng = new Random(seed);
#pragma warning restore S2245
        var list = new List<AotEmployeeString>(count);
        for (var i = 1; i <= count; i++)
        {
            var first = FirstNames[rng.Next(FirstNames.Length)];
            var last = LastNames[rng.Next(LastNames.Length)];
            list.Add(new AotEmployeeString
            {
                Id = i,
                Name = $"{first} {last}",
                Email = $"{first.ToLowerInvariant()}.{last.ToLowerInvariant()}{i}@acme.com",
                Department = Departments[rng.Next(Departments.Length)],
                Salary = Math.Round((decimal)(55000 + rng.Next(120000) + rng.NextDouble()), 2),
                YearsExperience = rng.Next(1, 25),
                Active = rng.Next(10) != 0,
            });
        }

        return list;
    }

    public static List<AotEmployeeUtf8> GenerateUtf8Classes(int count, int seed = 42)
    {
        var source = GenerateStrings(count, seed);
        var list = new List<AotEmployeeUtf8>(count);
        foreach (var item in source)
        {
            list.Add(new AotEmployeeUtf8
            {
                Id = item.Id,
                Name = Utf8String.FromString(item.Name),
                Email = Utf8String.FromString(item.Email),
                Department = Utf8String.FromString(item.Department),
                Salary = item.Salary,
                YearsExperience = item.YearsExperience,
                Active = item.Active,
            });
        }

        return list;
    }

    public static AotEmployeeStruct[] GenerateUtf8Structs(int count, int seed = 42)
    {
        var source = GenerateStrings(count, seed);
        var array = new AotEmployeeStruct[count];
        for (var i = 0; i < count; i++)
        {
            var item = source[i];
            array[i] = new AotEmployeeStruct
            {
                Id = item.Id,
                Name = Utf8String.FromString(item.Name),
                Email = Utf8String.FromString(item.Email),
                Department = Utf8String.FromString(item.Department),
                Salary = item.Salary,
                YearsExperience = item.YearsExperience,
                Active = item.Active,
            };
        }

        return array;
    }
}

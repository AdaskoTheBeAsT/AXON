using Axon;

namespace Axon.Assembler.Bench;

[AxonSerializable]
public sealed partial class EmployeeSg
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string Department { get; set; } = string.Empty;

    public decimal Salary { get; set; }

    public int YearsExperience { get; set; }

    public bool Active { get; set; }
}

[AxonSerializable]
public sealed partial class EmployeeUtf8Sg
{
    public int Id { get; set; }

    public Utf8String Name { get; set; }

    public Utf8String Email { get; set; }

    public Utf8String Department { get; set; }

    public decimal Salary { get; set; }

    public int YearsExperience { get; set; }

    public bool Active { get; set; }
}

[AxonSerializable]
public partial struct EmployeeUtf8StructSg
{
    public int Id { get; set; }

    public Utf8String Name { get; set; }

    public Utf8String Email { get; set; }

    public Utf8String Department { get; set; }

    public decimal Salary { get; set; }

    public int YearsExperience { get; set; }

    public bool Active { get; set; }
}

public struct EmployeeUtf8Struct
{
    public int Id { get; set; }

    public Utf8String Name { get; set; }

    public Utf8String Email { get; set; }

    public Utf8String Department { get; set; }

    public decimal Salary { get; set; }

    public int YearsExperience { get; set; }

    public bool Active { get; set; }
}

internal static class EmployeeDataset
{
    private static readonly string[] FirstNames =
    [
        "Alice", "Bob", "Carol", "Dave", "Eve", "Frank", "Grace", "Henry", "Ivy", "Jack",
        "Kate", "Leo", "Mia", "Noah", "Olivia", "Peter", "Quinn", "Rose", "Sam", "Tina",
    ];

    private static readonly string[] LastNames =
    [
        "Smith", "Johnson", "Williams", "Brown", "Jones", "Garcia", "Miller", "Davis",
        "Rodriguez", "Martinez", "Hernandez", "Lopez", "Gonzalez", "Wilson", "Anderson",
    ];

    private static readonly string[] Departments =
    [
        "Engineering", "Sales", "Marketing", "Finance", "HR", "Operations", "Legal", "Support",
    ];

    public static (
        List<EmployeeSg> StringRows,
        List<EmployeeUtf8Sg> Utf8Rows,
        EmployeeUtf8Struct[] StructRows,
        EmployeeUtf8StructSg[] StructSgRows) Generate(int count = 1000, int seed = 42)
    {
#pragma warning disable S2245 // Deterministic seeded PRNG for reproducible benchmark data.
        var random = new Random(seed);
#pragma warning restore S2245
        var stringRows = new List<EmployeeSg>(count);
        var utf8Rows = new List<EmployeeUtf8Sg>(count);
        var structRows = new EmployeeUtf8Struct[count];
        var structSgRows = new EmployeeUtf8StructSg[count];

        for (var i = 0; i < count; i++)
        {
            var firstName = FirstNames[random.Next(FirstNames.Length)];
            var lastName = LastNames[random.Next(LastNames.Length)];
            var name = $"{firstName} {lastName}";
            var email = $"{firstName.ToLowerInvariant()}.{lastName.ToLowerInvariant()}@example.com";
            var dept = Departments[random.Next(Departments.Length)];
            var salary = Math.Round((decimal)((random.NextDouble() * 150000) + 50000), 2);
            var years = random.Next(1, 30);
            var active = random.NextDouble() > 0.1;

            stringRows.Add(new EmployeeSg
            {
                Id = i + 1,
                Name = name,
                Email = email,
                Department = dept,
                Salary = salary,
                YearsExperience = years,
                Active = active,
            });

            var uName = Utf8String.FromString(name);
            var uEmail = Utf8String.FromString(email);
            var uDept = Utf8String.FromString(dept);

            utf8Rows.Add(new EmployeeUtf8Sg
            {
                Id = i + 1,
                Name = uName,
                Email = uEmail,
                Department = uDept,
                Salary = salary,
                YearsExperience = years,
                Active = active,
            });

            structRows[i] = new EmployeeUtf8Struct
            {
                Id = i + 1,
                Name = uName,
                Email = uEmail,
                Department = uDept,
                Salary = salary,
                YearsExperience = years,
                Active = active,
            };

            structSgRows[i] = new EmployeeUtf8StructSg
            {
                Id = i + 1,
                Name = uName,
                Email = uEmail,
                Department = uDept,
                Salary = salary,
                YearsExperience = years,
                Active = active,
            };
        }

        return (stringRows, utf8Rows, structRows, structSgRows);
    }
}

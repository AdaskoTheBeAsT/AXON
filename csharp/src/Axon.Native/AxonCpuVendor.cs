namespace Axon.Native;

/// <summary>
/// CPU vendor identifier detected via native x86-64 <c>CPUID</c> leaf 0.
/// </summary>
public enum AxonCpuVendor : uint
{
    /// <summary>Unrecognized or non-Intel/AMD x86-64 vendor.</summary>
    Unknown = 0,

    /// <summary>Intel Corporation (<c>GenuineIntel</c>).</summary>
    Intel = 1,

    /// <summary>Advanced Micro Devices, Inc. (<c>AuthenticAMD</c>).</summary>
    Amd = 2,
}

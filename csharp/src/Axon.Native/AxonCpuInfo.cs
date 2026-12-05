namespace Axon.Native;

/// <summary>
/// Managed representation of the hardware capabilities reported by <c>axon_asm_detect_cpu</c>.
/// </summary>
public sealed record AxonCpuInfo(
    AxonCpuVendor Vendor,
    AxonIsaTier BestIsaTier,
    AxonCpuCapabilities Capabilities,
    uint MaxBasicLeaf,
    uint MaxExtendedLeaf,
    uint SteppingModelFamily,
    string VendorString,
    string BrandString);

namespace Axon;

/// <summary>
/// Supported wire compression algorithms for AXON UTF-8 and binary v3 payloads.
/// </summary>
public enum AxonCompressionAlgorithm : byte
{
    /// <summary>No compression.</summary>
    None = 0,

    /// <summary>Brotli compression (available on all supported .NET targets).</summary>
    Brotli = 1,

    /// <summary>GZip compression (available on all supported .NET targets).</summary>
    GZip = 2,

#if NET11_0_OR_GREATER
    /// <summary>Zstandard compression via native .NET 11 <see cref="System.IO.Compression.ZstandardEncoder"/>.</summary>
    Zstandard = 3,
#endif
}

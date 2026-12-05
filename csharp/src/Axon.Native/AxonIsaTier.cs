namespace Axon.Native;

/// <summary>
/// Active SIMD ISA execution tier selected by the AXON x86-64 assembly dispatcher.
/// </summary>
public enum AxonIsaTier : uint
{
    /// <summary>Scalar 1-byte-per-iteration fallback.</summary>
    Scalar = 0,

    /// <summary>SSE4.2 16-byte-per-iteration XMM SIMD path.</summary>
    Sse42 = 1,

    /// <summary>AVX2 + BMI1 + POPCNT 32-byte-per-iteration YMM SIMD path (Intel Raptor Lake / AMD Zen 2–3).</summary>
    Avx2 = 2,

    /// <summary>AVX-512BW + VL 64-byte-per-iteration ZMM SIMD path (AMD Zen 4–5 / Intel Xeon &amp; Ice Lake+).</summary>
    Avx512 = 3,
}

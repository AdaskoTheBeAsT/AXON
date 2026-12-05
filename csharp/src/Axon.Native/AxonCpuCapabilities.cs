namespace Axon.Native;

/// <summary>
/// Hardware capability flags detected by the AXON x86-64 assembly <c>CPUID</c> + <c>XGETBV</c> probe.
/// Passing a subset of flags to native kernels safely restricts dispatch to that ISA tier.
/// </summary>
[Flags]
public enum AxonCpuCapabilities : ulong
{
    /// <summary>No SIMD extensions enabled (forces pure scalar x86-64 path).</summary>
    None = 0UL,

    /// <summary>SSE2 (CPUID.1:EDX[26]).</summary>
    Sse2 = 1UL << 0,

    /// <summary>SSSE3 (CPUID.1:ECX[9]).</summary>
    Ssse3 = 1UL << 1,

    /// <summary>SSE4.1 (CPUID.1:ECX[19]).</summary>
    Sse41 = 1UL << 2,

    /// <summary>SSE4.2 (CPUID.1:ECX[20]).</summary>
    Sse42 = 1UL << 3,

    /// <summary>Hardware POPCNT (CPUID.1:ECX[23]).</summary>
    Popcnt = 1UL << 4,

    /// <summary>PCLMULQDQ carry-less multiply (CPUID.1:ECX[1]).</summary>
    Pclmulqdq = 1UL << 5,

    /// <summary>AVX with OS XCR0 YMM state enabled (CPUID.1:ECX[28] + XGETBV).</summary>
    Avx = 1UL << 6,

    /// <summary>AVX2 with OS XCR0 YMM state enabled (CPUID.7.0:EBX[5] + XGETBV).</summary>
    Avx2 = 1UL << 7,

    /// <summary>BMI1 (<c>tzcnt</c>, <c>blsr</c>; CPUID.7.0:EBX[3]).</summary>
    Bmi1 = 1UL << 8,

    /// <summary>BMI2 (<c>pext</c>, <c>pdep</c>; CPUID.7.0:EBX[8]).</summary>
    Bmi2 = 1UL << 9,

    /// <summary>FMA3 with OS AVX state enabled (CPUID.1:ECX[12]).</summary>
    Fma = 1UL << 10,

    /// <summary>AVX-512 Foundation with OS ZMM/opmask state enabled (CPUID.7.0:EBX[16] + XGETBV).</summary>
    Avx512F = 1UL << 11,

    /// <summary>AVX-512 Byte and Word instructions (CPUID.7.0:EBX[30] + XGETBV).</summary>
    Avx512Bw = 1UL << 12,

    /// <summary>AVX-512 Vector Length extensions (CPUID.7.0:EBX[31] + XGETBV).</summary>
    Avx512Vl = 1UL << 13,

    /// <summary>AVX-512 Vector Byte Manipulation Instructions (CPUID.7.0:ECX[1] + XGETBV).</summary>
    Avx512Vbmi = 1UL << 14,

    /// <summary>Intel AVX-VNNI (CPUID.7.1:EAX[4]; Alder Lake / Raptor Lake).</summary>
    AvxVnni = 1UL << 15,

    /// <summary>AMD ABM / LZCNT and Intel Haswell+ LZCNT (CPUID.80000001h:ECX[5]).</summary>
    AmdLzcnt = 1UL << 16,

    /// <summary>AMD-specific SSE4a extension (CPUID.80000001h:ECX[6]).</summary>
    AmdSse4a = 1UL << 17,

    /// <summary>AMD/Intel PREFETCHW / 3DNowPrefetch (CPUID.80000001h:ECX[8]).</summary>
    AmdPrefetchw = 1UL << 18,

    /// <summary>Intel Hybrid P+E core architecture (CPUID.7.0:EDX[15]).</summary>
    IntelHybrid = 1UL << 19,

    /// <summary>All known Intel and AMD capability flags (auto-selects highest hardware-supported ISA tier).</summary>
    Auto = Sse2 | Ssse3 | Sse41 | Sse42 | Popcnt | Pclmulqdq | Avx | Avx2 | Bmi1 | Bmi2 | Fma
        | Avx512F | Avx512Bw | Avx512Vl | Avx512Vbmi | AvxVnni | AmdLzcnt | AmdSse4a | AmdPrefetchw | IntelHybrid,
}

#ifndef AXON_ASM_H
#define AXON_ASM_H

#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

#if defined(_WIN32)
#  if defined(AXON_ASM_BUILD_DLL)
#    define AXON_ASM_API __declspec(dllexport)
#  elif defined(AXON_ASM_STATIC)
#    define AXON_ASM_API
#  else
#    define AXON_ASM_API __declspec(dllimport)
#  endif
#else
#  define AXON_ASM_API __attribute__((visibility("default")))
#endif

/* CPU Vendor IDs */
#define AXON_VENDOR_UNKNOWN 0u
#define AXON_VENDOR_INTEL   1u
#define AXON_VENDOR_AMD     2u

/* Active ISA dispatch tiers */
#define AXON_ISA_SCALAR     0u
#define AXON_ISA_SSE42      1u
#define AXON_ISA_AVX2       2u
#define AXON_ISA_AVX512     3u

/* Intel & AMD x86-64 CPU Capability Flags (64-bit bitmask) */
#define AXON_CPU_NONE           (0ULL)
#define AXON_CPU_SSE2           (1ULL << 0)
#define AXON_CPU_SSSE3          (1ULL << 1)
#define AXON_CPU_SSE41          (1ULL << 2)
#define AXON_CPU_SSE42          (1ULL << 3)
#define AXON_CPU_POPCNT         (1ULL << 4)
#define AXON_CPU_PCLMULQDQ      (1ULL << 5)
#define AXON_CPU_AVX            (1ULL << 6)
#define AXON_CPU_AVX2           (1ULL << 7)
#define AXON_CPU_BMI1           (1ULL << 8)
#define AXON_CPU_BMI2           (1ULL << 9)
#define AXON_CPU_FMA            (1ULL << 10)
#define AXON_CPU_AVX512F        (1ULL << 11)
#define AXON_CPU_AVX512BW       (1ULL << 12)
#define AXON_CPU_AVX512VL       (1ULL << 13)
#define AXON_CPU_AVX512VBMI     (1ULL << 14)
#define AXON_CPU_AVX_VNNI       (1ULL << 15) /* Intel Alder/Raptor Lake (e.g. i9-13980HX) */
#define AXON_CPU_AMD_LZCNT      (1ULL << 16) /* AMD ABM/LZCNT + Intel Haswell+ */
#define AXON_CPU_AMD_SSE4A      (1ULL << 17) /* AMD-specific SSE4a */
#define AXON_CPU_AMD_PREFETCHW  (1ULL << 18) /* AMD/Intel 3DNowPrefetch */
#define AXON_CPU_INTEL_HYBRID   (1ULL << 19) /* Intel Hybrid P+E core architecture */

/* Pass AXON_ISA_AUTO as isa_flags to automatically select the fastest hardware-supported tier */
#define AXON_ISA_AUTO           (0xFFFFFFFFFFFFFFFFULL)

/* Fixed 96-byte ABI struct populated by axon_asm_detect_cpu (8-byte aligned) */
typedef struct AxonCpuInfo {
    uint32_t vendor_id;              /* offset 0:  AXON_VENDOR_* */
    uint32_t best_isa_tier;          /* offset 4:  AXON_ISA_* */
    uint64_t capabilities;           /* offset 8:  AXON_CPU_* bitmask */
    uint32_t max_basic_leaf;         /* offset 16: CPUID leaf 0 EAX */
    uint32_t max_ext_leaf;           /* offset 20: CPUID leaf 0x80000000 EAX */
    uint32_t stepping_model_family;  /* offset 24: CPUID leaf 1 EAX */
    uint32_t reserved;               /* offset 28: reserved (0) */
    char     vendor_string[16];      /* offset 32: NUL-terminated 12-byte vendor ID */
    char     brand_string[48];       /* offset 48: 48-byte CPUID brand string */
} AxonCpuInfo;

/* Hardware detection and ISA tier selection */
AXON_ASM_API void     axon_asm_detect_cpu(AxonCpuInfo* out_info);
AXON_ASM_API uint64_t axon_asm_get_capabilities(void);
AXON_ASM_API uint32_t axon_asm_select_tier(uint64_t requested_flags);
AXON_ASM_API uint32_t axon_asm_version(void);

/* SIMD-accelerated AXON UTF-8 text scanning & copy kernels (safely intersect requested_flags with HW caps) */
AXON_ASM_API size_t   axon_asm_find_line_end(const uint8_t* ptr, size_t len, uint64_t isa_flags);
AXON_ASM_API int32_t  axon_asm_needs_escape(const uint8_t* ptr, size_t len, uint8_t delim, uint64_t isa_flags);
/* Fused SIMD validate-and-copy: returns len if clean (bytes copied to dst), or (size_t)-1 if escaping is required */
AXON_ASM_API size_t   axon_asm_copy_if_clean(const uint8_t* src, size_t len, uint8_t delim, uint8_t* dst, uint64_t isa_flags);
AXON_ASM_API size_t   axon_asm_find_delim_or_special(const uint8_t* ptr, size_t len, uint8_t delim, uint64_t isa_flags);
AXON_ASM_API size_t   axon_asm_index_row_delims(
    const uint8_t* ptr,
    size_t len,
    uint8_t delim,
    uint32_t* out_offsets,
    size_t max_offsets,
    int32_t* out_has_special,
    uint64_t isa_flags);
/* Single-pass SIMD structural indexer emitting offsets of BOTH delim AND '\n' */
AXON_ASM_API size_t   axon_asm_index_fields(
    const uint8_t* ptr,
    size_t len,
    uint8_t delim,
    uint32_t* out_offsets,
    size_t max_offsets,
    int32_t* out_has_special,
    uint64_t isa_flags);
AXON_ASM_API size_t   axon_asm_count_rows(const uint8_t* ptr, size_t len, uint64_t isa_flags);

/* Scalar branch-minimized integer parse/format kernels */
AXON_ASM_API int32_t  axon_asm_parse_i64(const uint8_t* ptr, size_t len, int64_t* out_value);
/* Caller guarantees out_buf has >= 24 bytes capacity */
AXON_ASM_API size_t   axon_asm_format_i64(int64_t value, uint8_t* out_buf);

/* AXON Binary v3 columnar ZigZag + Delta + LEB128 VarInt and bit-packed boolean kernels */
AXON_ASM_API size_t   axon_asm_zigzag_delta_encode_i64(
    const int64_t* input,
    size_t count,
    uint8_t* out_buf,
    size_t out_cap);
AXON_ASM_API size_t   axon_asm_zigzag_delta_decode_i64(
    const uint8_t* in_buf,
    size_t in_len,
    int64_t* output,
    size_t count);
AXON_ASM_API size_t   axon_asm_zigzag_delta_encode_i32(
    const int32_t* input,
    size_t count,
    uint8_t* out_buf,
    size_t out_cap);
AXON_ASM_API size_t   axon_asm_zigzag_delta_decode_i32(
    const uint8_t* in_buf,
    size_t in_len,
    int32_t* output,
    size_t count);
AXON_ASM_API size_t   axon_asm_pack_bools(
    const uint8_t* input,
    size_t count,
    uint8_t* out_bits,
    uint64_t isa_flags);
AXON_ASM_API void     axon_asm_unpack_bools(
    const uint8_t* in_bits,
    size_t count,
    uint8_t* output);

#ifdef __cplusplus
}
#endif

#endif /* AXON_ASM_H */

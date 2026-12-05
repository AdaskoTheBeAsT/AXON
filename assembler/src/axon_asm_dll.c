#ifndef AXON_ASM_BUILD_DLL
#define AXON_ASM_BUILD_DLL
#endif
#include "axon_asm.h"

#ifdef _WIN32
#  define WIN32_LEAN_AND_MEAN
#  include <windows.h>
#endif

/* Global hardware capability cache read directly by the assembly dispatch kernels.
 * Hidden visibility on ELF lets System V PIC assembly read [rip + g_axon_hw_caps]
 * directly without a GOT indirection. */
#if !defined(_WIN32) && (defined(__GNUC__) || defined(__clang__))
__attribute__((visibility("hidden")))
#endif
uint64_t g_axon_hw_caps = 0;

static volatile int g_axon_hw_initialized = 0;

static void axon_asm_init_caps_once(void) {
#if !defined(_WIN32) && (defined(__GNUC__) || defined(__clang__))
    if (!__atomic_load_n(&g_axon_hw_initialized, __ATOMIC_ACQUIRE)) {
        AxonCpuInfo info;
        axon_asm_detect_cpu(&info);
        __atomic_store_n(&g_axon_hw_caps, info.capabilities, __ATOMIC_RELEASE);
        __atomic_store_n(&g_axon_hw_initialized, 1, __ATOMIC_RELEASE);
    }
#else
    if (!g_axon_hw_initialized) {
        AxonCpuInfo info;
        axon_asm_detect_cpu(&info);
        g_axon_hw_caps = info.capabilities;
        g_axon_hw_initialized = 1;
    }
#endif
}

uint64_t axon_asm_get_capabilities(void) {
    axon_asm_init_caps_once();
    return g_axon_hw_caps;
}

uint32_t axon_asm_select_tier(uint64_t requested_flags) {
    axon_asm_init_caps_once();
    uint64_t eff = requested_flags & g_axon_hw_caps;
    uint64_t avx512_mask = AXON_CPU_AVX512F | AXON_CPU_AVX512BW | AXON_CPU_AVX512VL;
    uint64_t avx2_mask   = AXON_CPU_AVX2 | AXON_CPU_BMI1;
    if ((eff & avx512_mask) == avx512_mask) {
        return AXON_ISA_AVX512;
    }
    if ((eff & avx2_mask) == avx2_mask) {
        return AXON_ISA_AVX2;
    }
    if (eff & (AXON_CPU_SSE42 | AXON_CPU_SSE2)) {
        return AXON_ISA_SSE42;
    }
    return AXON_ISA_SCALAR;
}

uint32_t axon_asm_version(void) {
    /* Major 2, Minor 0, Patch 0 => 0x00020000 */
    return 0x00020000u;
}

#ifdef _WIN32
BOOL WINAPI DllMain(HINSTANCE hinstDLL, DWORD fdwReason, LPVOID lpvReserved) {
    (void)hinstDLL;
    (void)lpvReserved;
    if (fdwReason == DLL_PROCESS_ATTACH) {
        axon_asm_init_caps_once();
    }
    return TRUE;
}
#elif defined(__GNUC__) || defined(__clang__)
__attribute__((constructor))
static void axon_asm_so_init(void) {
    axon_asm_init_caps_once();
}
#endif

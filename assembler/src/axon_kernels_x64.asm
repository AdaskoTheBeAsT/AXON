; =============================================================================
; AXON v2.0 High-Performance x86-64 SIMD Assembly Kernels (MASM / ml64)
; =============================================================================
; Target: Windows x64 ABI (RCX, RDX, R8, R9, [RSP+40]...)
; Supports runtime Intel & AMD CPUID + XGETBV capability detection and
; multi-tier dispatch:
;   - Tier 0: Scalar x86-64
;   - Tier 1: SSE4.2 (16 bytes/iter XMM pcmpeqb + pmovmskb)
;   - Tier 2: AVX2 + BMI1 + POPCNT (32 bytes/iter YMM — optimal for 13th Gen
;             Intel Core i9-13980HX Raptor Lake & AMD Zen 2 / Zen 3)
;   - Tier 3: AVX-512BW + VL (64 bytes/iter ZMM — optimal for AMD Zen 4/5 &
;             Intel Xeon / Ice Lake / Sapphire Rapids)
;
; ABI hygiene:
;   - Uses ONLY volatile vector registers (XMM0-XMM5 / YMM0-YMM5 / ZMM0-ZMM5, k1-k2).
;   - Never clobbers non-volatile XMM6-XMM15.
;   - Executes VZEROUPPER before returning from any YMM/ZMM path.
; =============================================================================

OPTION CASEMAP:NONE

CAP_SSE2           EQU 00000001h
CAP_SSSE3          EQU 00000002h
CAP_SSE41          EQU 00000004h
CAP_SSE42          EQU 00000008h
CAP_POPCNT         EQU 00000010h
CAP_PCLMULQDQ      EQU 00000020h
CAP_AVX            EQU 00000040h
CAP_AVX2           EQU 00000080h
CAP_BMI1           EQU 00000100h
CAP_BMI2           EQU 00000200h
CAP_FMA            EQU 00000400h
CAP_AVX512F        EQU 00000800h
CAP_AVX512BW       EQU 00001000h
CAP_AVX512VL       EQU 00002000h
CAP_AVX512VBMI     EQU 00004000h
CAP_AVX_VNNI       EQU 00008000h
CAP_AMD_LZCNT      EQU 00010000h
CAP_AMD_SSE4A      EQU 00020000h
CAP_AMD_PREFETCHW  EQU 00040000h
CAP_INTEL_HYBRID   EQU 00080000h

MASK_TIER_AVX512   EQU (CAP_AVX512F OR CAP_AVX512BW OR CAP_AVX512VL)
MASK_TIER_AVX2     EQU (CAP_AVX2 OR CAP_BMI1)

EXTERN g_axon_hw_caps:QWORD

CONST SEGMENT READONLY ALIGN(64)

ALIGN 64
CONST_LF64     BYTE 64 DUP (0Ah)
ALIGN 64
CONST_CR64     BYTE 64 DUP (0Dh)
ALIGN 64
CONST_TAB64    BYTE 64 DUP (09h)
ALIGN 64
CONST_QUOTE64  BYTE 64 DUP (22h)
ALIGN 64
CONST_BSLASH64 BYTE 64 DUP (5Ch)

ALIGN 16
DIGIT_PAIRS BYTE \
    "00010203040506070809", \
    "10111213141516171819", \
    "20212223242526272829", \
    "30313233343536373839", \
    "40414243444546474849", \
    "50515253545556575859", \
    "60616263646566676869", \
    "70717273747576777879", \
    "80818283848586878889", \
    "90919293949596979899"

ALIGN 64
ESC_LUT \
    BYTE 9 DUP (0), 1, 1, 0, 0, 1, 20 DUP (0), 1, 57 DUP (0), 1, 163 DUP (0)

ALIGN 32
CONST_UB_SHUF32 \
    BYTE 8 DUP (0), 8 DUP (1), 8 DUP (2), 8 DUP (3)

ALIGN 32
CONST_UB_BITMASK32 \
    BYTE 01h, 02h, 04h, 08h, 10h, 20h, 40h, 80h, \
         01h, 02h, 04h, 08h, 10h, 20h, 40h, 80h, \
         01h, 02h, 04h, 08h, 10h, 20h, 40h, 80h, \
         01h, 02h, 04h, 08h, 10h, 20h, 40h, 80h

ALIGN 32
CONST_ONES32 \
    BYTE 32 DUP (01h)

ALIGN 32
CONST_NOT7BIT32 \
    DWORD 8 DUP (0FFFFFF80h)

ALIGN 32
CONST_PACK_D2B32 \
    BYTE 00h, 04h, 08h, 0Ch, 12 DUP (80h), \
         00h, 04h, 08h, 0Ch, 12 DUP (80h)

ALIGN 32
CONST_DWORD_ONE32 \
    DWORD 8 DUP (00000001h)

CONST ENDS

.code

; =============================================================================
; void axon_asm_detect_cpu(AxonCpuInfo* out_info)
; =============================================================================
PUBLIC axon_asm_detect_cpu
axon_asm_detect_cpu PROC
    push rbx
    push rsi
    push rdi
    push r12
    push r13

    mov rdi, rcx
    test rdi, rdi
    jz detect_done

    ; Zero-initialize 96 bytes (12 qwords)
    xor eax, eax
    mov rcx, 12
    mov rsi, rdi
    rep stosq
    mov rdi, rsi

    xor r12, r12
    xor r13d, r13d

    ; CPUID Leaf 0
    xor eax, eax
    xor ecx, ecx
    cpuid
    mov r13d, eax
    mov dword ptr [rdi + 16], eax
    mov dword ptr [rdi + 32], ebx
    mov dword ptr [rdi + 36], edx
    mov dword ptr [rdi + 40], ecx
    mov byte  ptr [rdi + 44], 0

    ; Intel: "GenuineIntel"
    cmp ebx, 756E6547h
    jne check_amd_vendor
    cmp edx, 49656E69h
    jne check_amd_vendor
    cmp ecx, 6C65746Eh
    jne check_amd_vendor
    mov dword ptr [rdi + 0], 1
    jmp leaf1_check

check_amd_vendor:
    ; AMD: "AuthenticAMD"
    cmp ebx, 68747541h
    jne leaf1_check
    cmp edx, 69746E65h
    jne leaf1_check
    cmp ecx, 444D4163h
    jne leaf1_check
    mov dword ptr [rdi + 0], 2

leaf1_check:
    cmp r13d, 1
    jb ext_leaves

    mov eax, 1
    xor ecx, ecx
    cpuid
    mov dword ptr [rdi + 24], eax

    bt edx, 26
    jnc @F
    or r12, CAP_SSE2
@@:
    bt ecx, 1
    jnc @F
    or r12, CAP_PCLMULQDQ
@@:
    bt ecx, 9
    jnc @F
    or r12, CAP_SSSE3
@@:
    bt ecx, 19
    jnc @F
    or r12, CAP_SSE41
@@:
    bt ecx, 20
    jnc @F
    or r12, CAP_SSE42
@@:
    bt ecx, 23
    jnc @F
    or r12, CAP_POPCNT
@@:
    xor esi, esi
    mov r8d, ecx
    bt r8d, 27
    jnc leaf7_check

    xor ecx, ecx
    xgetbv
    mov r9d, eax

    and eax, 06h
    cmp eax, 06h
    jne leaf7_check
    or esi, 1

    bt r8d, 28
    jnc @F
    or r12, CAP_AVX
@@:
    bt r8d, 12
    jnc @F
    or r12, CAP_FMA
@@:
    mov eax, r9d
    and eax, 0E6h
    cmp eax, 0E6h
    jne leaf7_check
    or esi, 2

leaf7_check:
    cmp r13d, 7
    jb ext_leaves

    mov eax, 7
    xor ecx, ecx
    cpuid
    mov r10d, eax

    bt ebx, 3
    jnc @F
    or r12, CAP_BMI1
@@:
    bt ebx, 8
    jnc @F
    or r12, CAP_BMI2
@@:
    bt edx, 15
    jnc @F
    or r12, CAP_INTEL_HYBRID
@@:
    test esi, 1
    jz leaf7_sub1
    bt ebx, 5
    jnc @F
    or r12, CAP_AVX2
@@:
    test esi, 2
    jz leaf7_sub1
    bt ebx, 16
    jnc @F
    or r12, CAP_AVX512F
@@:
    bt ebx, 30
    jnc @F
    or r12, CAP_AVX512BW
@@:
    bt ebx, 31
    jnc @F
    or r12, CAP_AVX512VL
@@:
    bt ecx, 1
    jnc @F
    or r12, CAP_AVX512VBMI
@@:

leaf7_sub1:
    cmp r10d, 1
    jb ext_leaves
    test esi, 1
    jz ext_leaves
    mov eax, 7
    mov ecx, 1
    cpuid
    bt eax, 4
    jnc ext_leaves
    or r12, CAP_AVX_VNNI

ext_leaves:
    mov eax, 80000000h
    xor ecx, ecx
    cpuid
    mov dword ptr [rdi + 20], eax
    mov r11d, eax

    cmp r11d, 80000001h
    jb brand_string_done

    mov eax, 80000001h
    xor ecx, ecx
    cpuid
    bt ecx, 5
    jnc @F
    or r12, CAP_AMD_LZCNT
@@:
    bt ecx, 6
    jnc @F
    or r12, CAP_AMD_SSE4A
@@:
    bt ecx, 8
    jnc @F
    or r12, CAP_AMD_PREFETCHW
@@:

    cmp r11d, 80000004h
    jb brand_string_done

    mov eax, 80000002h
    cpuid
    mov dword ptr [rdi + 48], eax
    mov dword ptr [rdi + 52], ebx
    mov dword ptr [rdi + 56], ecx
    mov dword ptr [rdi + 60], edx

    mov eax, 80000003h
    cpuid
    mov dword ptr [rdi + 64], eax
    mov dword ptr [rdi + 68], ebx
    mov dword ptr [rdi + 72], ecx
    mov dword ptr [rdi + 76], edx

    mov eax, 80000004h
    cpuid
    mov dword ptr [rdi + 80], eax
    mov dword ptr [rdi + 84], ebx
    mov dword ptr [rdi + 88], ecx
    mov dword ptr [rdi + 92], edx

brand_string_done:
    mov qword ptr [rdi + 8], r12

    xor eax, eax
    mov rcx, r12
    and rcx, MASK_TIER_AVX512
    cmp rcx, MASK_TIER_AVX512
    jne try_tier_avx2
    mov eax, 3
    jmp store_tier

try_tier_avx2:
    mov rcx, r12
    and rcx, MASK_TIER_AVX2
    cmp rcx, MASK_TIER_AVX2
    jne try_tier_sse42
    mov eax, 2
    jmp store_tier

try_tier_sse42:
    test r12, CAP_SSE42
    jz store_tier
    mov eax, 1

store_tier:
    mov dword ptr [rdi + 4], eax

detect_done:
    pop r13
    pop r12
    pop rdi
    pop rsi
    pop rbx
    ret
axon_asm_detect_cpu ENDP


; =============================================================================
; size_t axon_asm_find_line_end(const uint8_t* ptr, size_t len, uint64_t isa_flags)
; =============================================================================
PUBLIC axon_asm_find_line_end
axon_asm_find_line_end PROC
    test rdx, rdx
    jz fl_ret_zero
    test rcx, rcx
    jz fl_ret_zero

    and r8, qword ptr [g_axon_hw_caps]
    xor rax, rax

    mov r9, r8
    and r9, MASK_TIER_AVX512
    cmp r9, MASK_TIER_AVX512
    je fl_avx512

    test r8, CAP_AVX2
    jnz fl_avx2

    test r8, (CAP_SSE42 OR CAP_SSE2)
    jnz fl_sse

    jmp fl_scalar

fl_avx512:
    cmp rdx, 64
    jb fl_avx2
    vmovdqa64 zmm1, zmmword ptr [CONST_LF64]
    mov r10, rdx
    sub r10, 64
fl_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rcx + rax]
    vpcmpeqb k1, zmm0, zmm1
    kmovq r11, k1
    test r11, r11
    jnz fl_avx512_found
    add rax, 64
    cmp rax, r10
    jbe fl_avx512_loop
    vzeroupper
    jmp fl_scalar
fl_avx512_found:
    tzcnt r11, r11
    add rax, r11
    vzeroupper
    ret

fl_avx2:
    cmp rdx, 32
    jb fl_sse_check_tail
    vmovdqa ymm1, ymmword ptr [CONST_LF64]
    mov r10, rdx
    sub r10, 32
fl_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rcx + rax]
    vpcmpeqb ymm0, ymm0, ymm1
    vpmovmskb r11d, ymm0
    test r11d, r11d
    jnz fl_avx2_found
    add rax, 32
    cmp rax, r10
    jbe fl_avx2_loop
    vzeroupper
    jmp fl_scalar
fl_avx2_found:
    bsf r11d, r11d
    add rax, r11
    vzeroupper
    ret

fl_sse_check_tail:
    test r8, (CAP_SSE42 OR CAP_SSE2)
    jz fl_scalar
fl_sse:
    cmp rdx, 16
    jb fl_scalar
    movdqa xmm1, xmmword ptr [CONST_LF64]
    mov r10, rdx
    sub r10, 16
fl_sse_loop:
    movdqu xmm0, xmmword ptr [rcx + rax]
    pcmpeqb xmm0, xmm1
    pmovmskb r11d, xmm0
    test r11d, r11d
    jnz fl_sse_found
    add rax, 16
    cmp rax, r10
    jbe fl_sse_loop
    jmp fl_scalar
fl_sse_found:
    bsf r11d, r11d
    add rax, r11
    ret

fl_scalar:
    cmp rax, rdx
    jae fl_done
fl_scalar_loop:
    cmp byte ptr [rcx + rax], 0Ah
    je fl_done
    inc rax
    cmp rax, rdx
    jb fl_scalar_loop
fl_done:
    ret
fl_ret_zero:
    xor rax, rax
    ret
axon_asm_find_line_end ENDP


; =============================================================================
; int32_t axon_asm_needs_escape(const uint8_t* ptr, size_t len, uint8_t delim, uint64_t isa_flags)
; =============================================================================
PUBLIC axon_asm_needs_escape
axon_asm_needs_escape PROC
    test rdx, rdx
    jz ne_ret_0
    test rcx, rcx
    jz ne_ret_0

    movzx r8d, r8b
    and r9, qword ptr [g_axon_hw_caps]
    xor rax, rax

    mov r10, r9
    and r10, MASK_TIER_AVX512
    cmp r10, MASK_TIER_AVX512
    je ne_avx512

    test r9, CAP_AVX2
    jnz ne_avx2

    test r9, (CAP_SSE42 OR CAP_SSE2)
    jnz ne_sse

    jmp ne_scalar

ne_avx512:
    cmp rdx, 64
    jb ne_avx2
    vpbroadcastb zmm1, r8d
    mov r10, rdx
    sub r10, 64
ne_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rcx + rax]
    vpcmpeqb k1, zmm0, zmm1
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_QUOTE64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_BSLASH64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_LF64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_CR64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_TAB64]
    korq k1, k1, k2
    kmovq r11, k1
    test r11, r11
    jnz ne_avx_hit
    add rax, 64
    cmp rax, r10
    jbe ne_avx512_loop
    vzeroupper
    jmp ne_scalar

ne_avx2:
    cmp rdx, 32
    jb ne_sse_tail
    vmovd xmm1, r8d
    vpbroadcastb ymm1, xmm1
    mov r10, rdx
    sub r10, 32
ne_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rcx + rax]
    vpcmpeqb ymm2, ymm0, ymm1
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_QUOTE64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_BSLASH64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_LF64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_CR64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_TAB64]
    vpor ymm2, ymm2, ymm3
    vpmovmskb r11d, ymm2
    test r11d, r11d
    jnz ne_avx_hit
    add rax, 32
    cmp rax, r10
    jbe ne_avx2_loop
    vzeroupper
    jmp ne_scalar

ne_avx_hit:
    vzeroupper
    mov eax, 1
    ret

ne_sse_tail:
    test r9, (CAP_SSE42 OR CAP_SSE2)
    jz ne_scalar
ne_sse:
    cmp rdx, 16
    jb ne_scalar
    movd xmm1, r8d
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    mov r10, rdx
    sub r10, 16
ne_sse_loop:
    movdqu xmm0, xmmword ptr [rcx + rax]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_QUOTE64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_BSLASH64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_LF64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_CR64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_TAB64]
    por xmm2, xmm3
    pmovmskb r11d, xmm2
    test r11d, r11d
    jnz ne_ret_1
    add rax, 16
    cmp rax, r10
    jbe ne_sse_loop

ne_scalar:
    cmp rax, rdx
    jae ne_ret_0
    lea r10, [ESC_LUT]
ne_scalar_loop:
    movzx r11d, byte ptr [rcx + rax]
    cmp r11d, r8d
    je ne_ret_1
    cmp byte ptr [r10 + r11], 0
    jne ne_ret_1
    inc rax
    cmp rax, rdx
    jb ne_scalar_loop
ne_ret_0:
    xor eax, eax
    ret
ne_ret_1:
    mov eax, 1
    ret
axon_asm_needs_escape ENDP


; =============================================================================
; size_t axon_asm_find_delim_or_special(const uint8_t* ptr, size_t len, uint8_t delim, uint64_t isa_flags)
; =============================================================================
PUBLIC axon_asm_find_delim_or_special
axon_asm_find_delim_or_special PROC
    test rdx, rdx
    jz fd_ret_zero
    test rcx, rcx
    jz fd_ret_zero

    movzx r8d, r8b
    and r9, qword ptr [g_axon_hw_caps]
    xor rax, rax

    mov r10, r9
    and r10, MASK_TIER_AVX512
    cmp r10, MASK_TIER_AVX512
    je fd_avx512

    test r9, CAP_AVX2
    jnz fd_avx2

    test r9, (CAP_SSE42 OR CAP_SSE2)
    jnz fd_sse

    jmp fd_scalar

fd_avx512:
    cmp rdx, 64
    jb fd_avx2
    vpbroadcastb zmm1, r8d
    mov r10, rdx
    sub r10, 64
fd_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rcx + rax]
    vpcmpeqb k1, zmm0, zmm1
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_QUOTE64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_BSLASH64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_LF64]
    korq k1, k1, k2
    kmovq r11, k1
    test r11, r11
    jnz fd_avx512_found
    add rax, 64
    cmp rax, r10
    jbe fd_avx512_loop
    vzeroupper
    jmp fd_scalar
fd_avx512_found:
    tzcnt r11, r11
    add rax, r11
    vzeroupper
    ret

fd_avx2:
    cmp rdx, 32
    jb fd_sse_tail
    vmovd xmm1, r8d
    vpbroadcastb ymm1, xmm1
    mov r10, rdx
    sub r10, 32
fd_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rcx + rax]
    vpcmpeqb ymm2, ymm0, ymm1
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_QUOTE64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_BSLASH64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_LF64]
    vpor ymm2, ymm2, ymm3
    vpmovmskb r11d, ymm2
    test r11d, r11d
    jnz fd_avx2_found
    add rax, 32
    cmp rax, r10
    jbe fd_avx2_loop
    vzeroupper
    jmp fd_scalar
fd_avx2_found:
    bsf r11d, r11d
    add rax, r11
    vzeroupper
    ret

fd_sse_tail:
    test r9, (CAP_SSE42 OR CAP_SSE2)
    jz fd_scalar
fd_sse:
    cmp rdx, 16
    jb fd_scalar
    movd xmm1, r8d
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    mov r10, rdx
    sub r10, 16
fd_sse_loop:
    movdqu xmm0, xmmword ptr [rcx + rax]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_QUOTE64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_BSLASH64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_LF64]
    por xmm2, xmm3
    pmovmskb r11d, xmm2
    test r11d, r11d
    jnz fd_sse_found
    add rax, 16
    cmp rax, r10
    jbe fd_sse_loop
    jmp fd_scalar
fd_sse_found:
    bsf r11d, r11d
    add rax, r11
    ret

fd_scalar:
    cmp rax, rdx
    jae fd_done
fd_scalar_loop:
    movzx r11d, byte ptr [rcx + rax]
    cmp r11d, r8d
    je fd_done
    cmp r11d, 22h
    je fd_done
    cmp r11d, 5Ch
    je fd_done
    cmp r11d, 0Ah
    je fd_done
    inc rax
    cmp rax, rdx
    jb fd_scalar_loop
fd_done:
    ret
fd_ret_zero:
    xor rax, rax
    ret
axon_asm_find_delim_or_special ENDP


; =============================================================================
; size_t axon_asm_index_row_delims(...)
; =============================================================================
PUBLIC axon_asm_index_row_delims
axon_asm_index_row_delims PROC
    push rbx
    push rsi
    push rdi
    push r12
    push r13
    push r14
    push r15

    mov r12, qword ptr [rsp + 96]      ; max_offsets
    mov r13, qword ptr [rsp + 104]     ; out_has_special
    mov r14, qword ptr [rsp + 112]     ; isa_flags

    xor r15d, r15d
    xor rax, rax

    test rdx, rdx
    jz idx_finish
    test rcx, rcx
    jz idx_finish

    movzx r8d, r8b
    and r14, qword ptr [g_axon_hw_caps]
    xor rsi, rsi

    mov r10, r14
    and r10, MASK_TIER_AVX512
    cmp r10, MASK_TIER_AVX512
    je idx_avx512

    mov r10, r14
    and r10, MASK_TIER_AVX2
    cmp r10, MASK_TIER_AVX2
    je idx_avx2

    test r14, (CAP_SSE42 OR CAP_SSE2)
    jnz idx_sse

    jmp idx_scalar

idx_avx512:
    cmp rdx, 64
    jb idx_avx2_check
    vpbroadcastb zmm1, r8d
    mov rdi, rdx
    sub rdi, 64
idx_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rcx + rsi]
    vpcmpeqb k1, zmm0, zmm1
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_QUOTE64]
    kmovq rbx, k2
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_BSLASH64]
    kmovq r10, k2
    or rbx, r10
    setnz r10b
    or r15b, r10b
    kmovq rbx, k1
    test rbx, rbx
    jz idx_avx512_next
idx_avx512_bits:
    tzcnt r10, rbx
    add r10, rsi
    cmp rax, r12
    jae idx_avx512_skip_store
    mov dword ptr [r9 + rax*4], r10d
idx_avx512_skip_store:
    inc rax
    blsr rbx, rbx
    jnz idx_avx512_bits
idx_avx512_next:
    add rsi, 64
    cmp rsi, rdi
    jbe idx_avx512_loop
    vzeroupper
    jmp idx_scalar

idx_avx2_check:
    mov r10, r14
    and r10, MASK_TIER_AVX2
    cmp r10, MASK_TIER_AVX2
    jne idx_sse_check
idx_avx2:
    cmp rdx, 32
    jb idx_sse_check
    vmovd xmm1, r8d
    vpbroadcastb ymm1, xmm1
    mov rdi, rdx
    sub rdi, 32
idx_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rcx + rsi]
    vpcmpeqb ymm2, ymm0, ymm1
    vpmovmskb ebx, ymm2
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_QUOTE64]
    vpcmpeqb ymm4, ymm0, ymmword ptr [CONST_BSLASH64]
    vpor ymm3, ymm3, ymm4
    vpmovmskb r10d, ymm3
    test r10d, r10d
    setnz r10b
    or r15b, r10b
    test ebx, ebx
    jz idx_avx2_next
idx_avx2_bits:
    tzcnt r10d, ebx
    lea r11, [rsi + r10]
    cmp rax, r12
    jae idx_avx2_skip_store
    mov dword ptr [r9 + rax*4], r11d
idx_avx2_skip_store:
    inc rax
    blsr ebx, ebx
    jnz idx_avx2_bits
idx_avx2_next:
    add rsi, 32
    cmp rsi, rdi
    jbe idx_avx2_loop
    vzeroupper
    jmp idx_scalar

idx_sse_check:
    test r14, (CAP_SSE42 OR CAP_SSE2)
    jz idx_scalar
idx_sse:
    cmp rdx, 16
    jb idx_scalar
    movd xmm1, r8d
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    mov rdi, rdx
    sub rdi, 16
idx_sse_loop:
    movdqu xmm0, xmmword ptr [rcx + rsi]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    pmovmskb ebx, xmm2
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_QUOTE64]
    movdqa xmm4, xmm0
    pcmpeqb xmm4, xmmword ptr [CONST_BSLASH64]
    por xmm3, xmm4
    pmovmskb r10d, xmm3
    test r10d, r10d
    setnz r10b
    or r15b, r10b
    test ebx, ebx
    jz idx_sse_next
idx_sse_bits:
    bsf r10d, ebx
    lea r11, [rsi + r10]
    cmp rax, r12
    jae idx_sse_skip_store
    mov dword ptr [r9 + rax*4], r11d
idx_sse_skip_store:
    inc rax
    lea r11d, [ebx - 1]
    and ebx, r11d
    jnz idx_sse_bits
idx_sse_next:
    add rsi, 16
    cmp rsi, rdi
    jbe idx_sse_loop

idx_scalar:
    cmp rsi, rdx
    jae idx_finish
idx_scalar_loop:
    movzx ebx, byte ptr [rcx + rsi]
    cmp ebx, r8d
    jne idx_sc_chk_spec
    cmp rax, r12
    jae idx_sc_skip_store
    mov dword ptr [r9 + rax*4], esi
idx_sc_skip_store:
    inc rax
    jmp idx_sc_next
idx_sc_chk_spec:
    cmp ebx, 22h
    je idx_sc_set_spec
    cmp ebx, 5Ch
    jne idx_sc_next
idx_sc_set_spec:
    mov r15d, 1
idx_sc_next:
    inc rsi
    cmp rsi, rdx
    jb idx_scalar_loop

idx_finish:
    test r13, r13
    jz idx_epilogue
    movzx r15d, r15b
    mov dword ptr [r13], r15d
idx_epilogue:
    pop r15
    pop r14
    pop r13
    pop r12
    pop rdi
    pop rsi
    pop rbx
    ret
axon_asm_index_row_delims ENDP


; =============================================================================
; size_t axon_asm_count_rows(const uint8_t* ptr, size_t len, uint64_t isa_flags)
; =============================================================================
PUBLIC axon_asm_count_rows
axon_asm_count_rows PROC
    xor rax, rax
    test rdx, rdx
    jz cr_done
    test rcx, rcx
    jz cr_done

    and r8, qword ptr [g_axon_hw_caps]
    xor r9, r9

    mov r10, r8
    and r10, (MASK_TIER_AVX512 OR CAP_POPCNT)
    cmp r10, (MASK_TIER_AVX512 OR CAP_POPCNT)
    je cr_avx512

    mov r10, r8
    and r10, (CAP_AVX2 OR CAP_POPCNT)
    cmp r10, (CAP_AVX2 OR CAP_POPCNT)
    je cr_avx2

    mov r10, r8
    and r10, (CAP_SSE42 OR CAP_POPCNT)
    cmp r10, (CAP_SSE42 OR CAP_POPCNT)
    je cr_sse

    jmp cr_scalar

cr_avx512:
    cmp rdx, 64
    jb cr_avx2
    vmovdqa64 zmm1, zmmword ptr [CONST_LF64]
    mov r10, rdx
    sub r10, 64
cr_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rcx + r9]
    vpcmpeqb k1, zmm0, zmm1
    kmovq r11, k1
    popcnt r11, r11
    add rax, r11
    add r9, 64
    cmp r9, r10
    jbe cr_avx512_loop
    vzeroupper
    jmp cr_scalar

cr_avx2:
    cmp rdx, 32
    jb cr_sse_tail
    vmovdqa ymm1, ymmword ptr [CONST_LF64]
    mov r10, rdx
    sub r10, 32
cr_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rcx + r9]
    vpcmpeqb ymm0, ymm0, ymm1
    vpmovmskb r11d, ymm0
    popcnt r11d, r11d
    add rax, r11
    add r9, 32
    cmp r9, r10
    jbe cr_avx2_loop
    vzeroupper
    jmp cr_scalar

cr_sse_tail:
    mov r10, r8
    and r10, (CAP_SSE42 OR CAP_POPCNT)
    cmp r10, (CAP_SSE42 OR CAP_POPCNT)
    jne cr_scalar
cr_sse:
    cmp rdx, 16
    jb cr_scalar
    movdqa xmm1, xmmword ptr [CONST_LF64]
    mov r10, rdx
    sub r10, 16
cr_sse_loop:
    movdqu xmm0, xmmword ptr [rcx + r9]
    pcmpeqb xmm0, xmm1
    pmovmskb r11d, xmm0
    popcnt r11d, r11d
    add rax, r11
    add r9, 16
    cmp r9, r10
    jbe cr_sse_loop

cr_scalar:
    cmp r9, rdx
    jae cr_done
cr_scalar_loop:
    xor r11d, r11d
    cmp byte ptr [rcx + r9], 0Ah
    sete r11b
    add rax, r11
    inc r9
    cmp r9, rdx
    jb cr_scalar_loop
cr_done:
    ret
axon_asm_count_rows ENDP


; =============================================================================
; int32_t axon_asm_parse_i64(const uint8_t* ptr, size_t len, int64_t* out_value)
; RCX = ptr, RDX = len, R8 = out_value
; =============================================================================
PUBLIC axon_asm_parse_i64
axon_asm_parse_i64 PROC
    push rbx

    test rcx, rcx
    jz pi_fail
    test rdx, rdx
    jz pi_fail
    test r8, r8
    jz pi_fail

    lea rdx, [rcx + rdx]               ; rdx = end pointer
    xor r9d, r9d                       ; r9d = is_negative
    movzx eax, byte ptr [rcx]
    cmp al, 2Dh                        ; '-'
    jne pi_chk_plus
    mov r9d, 1
    inc rcx
    jmp pi_after_sign
pi_chk_plus:
    cmp al, 2Bh                        ; '+'
    jne pi_after_sign
    inc rcx
pi_after_sign:
    cmp rcx, rdx
    jae pi_fail

    xor r10, r10                       ; unsigned accumulator
    mov r11, 0CCCCCCCCCCCCCCCh         ; floor(2^63 / 10) = 922337203685477580
    lea ebx, [r9d + 7]                 ; max last digit when r10 == r11 (7 pos, 8 neg)

pi_loop:
    movzx eax, byte ptr [rcx]
    sub eax, 30h
    cmp eax, 9
    ja pi_fail

    cmp r10, r11
    jae pi_check_ovf
pi_accum:
    lea r10, [r10 + r10*4]
    lea r10, [rax + r10*2]
    inc rcx
    cmp rcx, rdx
    jb pi_loop

    test r9d, r9d
    jz pi_store
    neg r10
pi_store:
    mov qword ptr [r8], r10
    mov eax, 1
    pop rbx
    ret

pi_check_ovf:
    ja pi_fail
    cmp eax, ebx
    ja pi_fail
    jmp pi_accum

pi_fail:
    xor eax, eax
    pop rbx
    ret
axon_asm_parse_i64 ENDP


; =============================================================================
; size_t axon_asm_format_i64(int64_t value, uint8_t* out_buf)
; RCX = value, RDX = out_buf (caller guarantees >= 24 bytes)
; Zero-div 2-digit lookup formatter using exact 64-bit reciprocal multiply!
; =============================================================================
PUBLIC axon_asm_format_i64
axon_asm_format_i64 PROC
    ; Ultra-fast leaf path for common non-negative integers 0..99 (no stack frame)
    cmp rcx, 100
    jae fi_general
    cmp rcx, 10
    jb fi_fast_1d
    lea r11, [DIGIT_PAIRS]
    movzx eax, word ptr [r11 + rcx*2]
    mov word ptr [rdx], ax
    mov eax, 2
    ret
fi_fast_1d:
    add cl, 30h
    mov byte ptr [rdx], cl
    mov eax, 1
    ret

fi_general:
    push rbx
    push rsi
    push rdi
    sub rsp, 48                        ; [rsp..rsp+32] digits, [rsp+32..rsp+48] safe over-read pad

    mov rdi, rdx                       ; rdi = write cursor
    mov rbx, rdx                       ; rbx = original out_buf

    test rcx, rcx
    jns fi_nonneg
    mov byte ptr [rdi], 2Dh            ; '-'
    inc rdi
    neg rcx                            ; safe even for INT64_MIN (yields 2^63 unsigned)

fi_nonneg:
    mov r8, rcx                        ; r8 = unsigned magnitude
    lea rsi, [rsp + 32]                ; write backwards from [rsp + 32]
    lea r11, [DIGIT_PAIRS]
    mov r10, 028F5C28F5C28F5C3h        ; exact magic multiplier for / 100

    cmp r8, 100
    jb fi_final

fi_loop:
    mov rax, r8
    shr rax, 2
    mul r10                            ; rdx = floor((r8 >> 2) * M / 2^64)
    shr rdx, 2                         ; rdx = q = floor(r8 / 100)
    imul r9, rdx, 100
    sub r8, r9                         ; r8 = rem (0..99)
    movzx eax, word ptr [r11 + r8*2]
    sub rsi, 2
    mov word ptr [rsi], ax
    mov r8, rdx
    cmp r8, 100
    jae fi_loop

fi_final:
    cmp r8, 10
    jb fi_one_digit
    movzx eax, word ptr [r11 + r8*2]
    sub rsi, 2
    mov word ptr [rsi], ax
    jmp fi_copy

fi_one_digit:
    add r8b, 30h
    dec rsi
    mov byte ptr [rsi], r8b

fi_copy:
    lea rcx, [rsp + 32]
    sub rcx, rsi                       ; rcx = digit byte count (1..20)
    ; Bounds-safe 16B+4B vector copy (out_buf >= 24 B, stack >= 48 B)
    movdqu xmm0, xmmword ptr [rsi]
    movdqu xmmword ptr [rdi], xmm0
    cmp rcx, 16
    jbe fi_copy_done
    mov eax, dword ptr [rsi + 16]
    mov dword ptr [rdi + 16], eax
fi_copy_done:
    add rdi, rcx
    mov rax, rdi
    sub rax, rbx                       ; return total bytes written (including optional '-')

    add rsp, 48
    pop rdi
    pop rsi
    pop rbx
    ret
axon_asm_format_i64 ENDP


; =============================================================================
; size_t axon_asm_zigzag_delta_encode_i64(
;     const int64_t* input, size_t count, uint8_t* out_buf, size_t out_cap)
; RCX = input, RDX = count, R8 = out_buf, R9 = out_cap
; AXON Binary v3 wire-compatible columnar Delta + ZigZag + LEB128 VarInt encoder.
; =============================================================================
PUBLIC axon_asm_zigzag_delta_encode_i64
axon_asm_zigzag_delta_encode_i64 PROC
    push rbx
    push rsi
    push rdi

    xor rax, rax                       ; bytes written
    test rdx, rdx
    jz ze_done
    test rcx, rcx
    jz ze_done
    test r8, r8
    jz ze_done

    xor r10, r10                       ; prev = 0
    xor rsi, rsi                       ; index = 0
    mov rdi, r8                        ; out cursor
    lea rbx, [r8 + r9]                 ; out end

ze_row_loop:
    mov r11, qword ptr [rcx + rsi*8]   ; val = input[i]
    mov rax, r11
    sub rax, r10                       ; delta = val - prev
    mov r10, r11                       ; prev = val

    ; ZigZag64: (delta << 1) ^ (delta >> 63)
    mov r11, rax
    sar r11, 63
    shl rax, 1
    xor rax, r11

ze_varint_loop:
    cmp rdi, rbx
    jae ze_overflow
    cmp rax, 80h
    jb ze_varint_last
    mov r11b, al
    or r11b, 80h
    mov byte ptr [rdi], r11b
    inc rdi
    shr rax, 7
    jmp ze_varint_loop

ze_varint_last:
    mov byte ptr [rdi], al
    inc rdi

    inc rsi
    cmp rsi, rdx
    jb ze_row_loop

    mov rax, rdi
    sub rax, r8
    jmp ze_done

ze_overflow:
    xor rax, rax

ze_done:
    pop rdi
    pop rsi
    pop rbx
    ret
axon_asm_zigzag_delta_encode_i64 ENDP


; =============================================================================
; size_t axon_asm_zigzag_delta_decode_i64(
;     const uint8_t* in_buf, size_t in_len, int64_t* output, size_t count)
; RCX = in_buf, RDX = in_len, R8 = output, R9 = count
; AXON Binary v3 wire-compatible columnar VarInt + ZigZag + Delta decoder.
; Returns bytes consumed from in_buf (or 0 on truncated input when count > 0).
; =============================================================================
PUBLIC axon_asm_zigzag_delta_decode_i64
axon_asm_zigzag_delta_decode_i64 PROC
    push rbx
    push rsi
    push rdi
    push r12

    xor rax, rax
    test r9, r9
    jz zd_done
    test rcx, rcx
    jz zd_done
    test r8, r8
    jz zd_done

    mov r12, rcx                       ; in_buf start
    mov rsi, rcx                       ; in cursor
    lea rdi, [rcx + rdx]               ; in end
    xor r10, r10                       ; prev accumulator = 0
    xor rbx, rbx                       ; output row index = 0

zd_row_loop:
    xor rax, rax                       ; decoded uint64
    xor ecx, ecx                       ; shift = 0

zd_varint_loop:
    cmp rsi, rdi
    jae zd_truncated
    movzx r11d, byte ptr [rsi]
    inc rsi
    mov edx, r11d
    and edx, 7Fh
    shl rdx, cl
    or rax, rdx
    test r11b, 80h
    jz zd_varint_done
    add ecx, 7
    cmp ecx, 70
    jae zd_truncated
    jmp zd_varint_loop

zd_varint_done:
    ; ZigZag64 decode: (u >> 1) ^ -(u & 1)
    mov r11, rax
    shr rax, 1
    and r11, 1
    neg r11
    xor rax, r11

    add r10, rax
    mov qword ptr [r8 + rbx*8], r10

    inc rbx
    cmp rbx, r9
    jb zd_row_loop

    mov rax, rsi
    sub rax, r12                       ; bytes consumed
    jmp zd_done

zd_truncated:
    xor rax, rax

zd_done:
    pop r12
    pop rdi
    pop rsi
    pop rbx
    ret
axon_asm_zigzag_delta_decode_i64 ENDP


; =============================================================================
; size_t axon_asm_copy_if_clean(
;     const uint8_t* src, size_t len, uint8_t delim, uint8_t* dst, uint64_t isa_flags)
; RCX = src, RDX = len, R8B = delim, R9 = dst, [RSP+40] before pushes = isa_flags
; =============================================================================
PUBLIC axon_asm_copy_if_clean
axon_asm_copy_if_clean PROC
    push rbx
    push rsi

    xor rax, rax
    test rdx, rdx
    jz cic_done
    test rcx, rcx
    jz cic_dirty
    test r9, r9
    jz cic_dirty

    movzx r8d, r8b
    mov rbx, qword ptr [rsp + 56]      ; isa_flags (40 + 2*8)
    and rbx, qword ptr [g_axon_hw_caps]

    cmp rdx, 32
    jb cic_sse_check
    test rbx, CAP_AVX2
    jz cic_sse_check

    vmovd xmm1, r8d
    vpbroadcastb ymm1, xmm1
    mov r10, rdx
    sub r10, 32
cic_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rcx + rax]
    vpcmpeqb ymm2, ymm0, ymm1
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_QUOTE64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_BSLASH64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_LF64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_CR64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_TAB64]
    vpor ymm2, ymm2, ymm3
    vpmovmskb r11d, ymm2
    test r11d, r11d
    jnz cic_dirty_avx
    vmovdqu ymmword ptr [r9 + rax], ymm0
    add rax, 32
    cmp rax, r10
    jbe cic_avx2_loop
    vzeroupper
    jmp cic_scalar

cic_dirty_avx:
    vzeroupper
    jmp cic_dirty

cic_sse_check:
    cmp rdx, 16
    jb cic_scalar
    test rbx, (CAP_SSE42 OR CAP_SSE2)
    jz cic_scalar

    movd xmm1, r8d
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    mov r10, rdx
    sub r10, 16
cic_sse_loop:
    movdqu xmm0, xmmword ptr [rcx + rax]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_QUOTE64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_BSLASH64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_LF64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_CR64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_TAB64]
    por xmm2, xmm3
    pmovmskb r11d, xmm2
    test r11d, r11d
    jnz cic_dirty
    movdqu xmmword ptr [r9 + rax], xmm0
    add rax, 16
    cmp rax, r10
    jbe cic_sse_loop

cic_scalar:
    cmp rax, rdx
    jae cic_done
    lea rsi, [ESC_LUT]
cic_scalar_loop:
    movzx r11d, byte ptr [rcx + rax]
    mov byte ptr [r9 + rax], r11b
    cmp r11d, r8d
    je cic_dirty
    cmp byte ptr [rsi + r11], 0
    jne cic_dirty
    inc rax
    cmp rax, rdx
    jb cic_scalar_loop

cic_done:
    pop rsi
    pop rbx
    ret

cic_dirty:
    mov rax, -1
    pop rsi
    pop rbx
    ret
axon_asm_copy_if_clean ENDP


; =============================================================================
; size_t axon_asm_index_fields(
;     const uint8_t* ptr, size_t len, uint8_t delim, uint32_t* out_offsets,
;     size_t max_offsets, int32_t* out_has_special, uint64_t isa_flags)
; Single-pass SIMD indexer emitting offsets of BOTH delim AND '\n'.
; =============================================================================
PUBLIC axon_asm_index_fields
axon_asm_index_fields PROC
    push rbx
    push rsi
    push rdi
    push r12
    push r13
    push r14
    push r15

    mov r12, qword ptr [rsp + 96]      ; max_offsets
    mov r13, qword ptr [rsp + 104]     ; out_has_special
    mov r14, qword ptr [rsp + 112]     ; isa_flags

    xor r15d, r15d
    xor rax, rax

    test rdx, rdx
    jz if_finish
    test rcx, rcx
    jz if_finish

    movzx r8d, r8b
    and r14, qword ptr [g_axon_hw_caps]
    xor rsi, rsi

    mov r10, r14
    and r10, MASK_TIER_AVX512
    cmp r10, MASK_TIER_AVX512
    je if_avx512

    mov r10, r14
    and r10, MASK_TIER_AVX2
    cmp r10, MASK_TIER_AVX2
    je if_avx2

    test r14, (CAP_SSE42 OR CAP_SSE2)
    jnz if_sse

    jmp if_scalar

if_avx512:
    cmp rdx, 64
    jb if_avx2_check
    vpbroadcastb zmm1, r8d
    mov rdi, rdx
    sub rdi, 64
if_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rcx + rsi]
    vpcmpeqb k1, zmm0, zmm1
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_LF64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_QUOTE64]
    kmovq rbx, k2
    vpcmpeqb k2, zmm0, zmmword ptr [CONST_BSLASH64]
    kmovq r10, k2
    or rbx, r10
    setnz r10b
    or r15b, r10b
    kmovq rbx, k1
    test rbx, rbx
    jz if_avx512_next
if_avx512_bits:
    tzcnt r10, rbx
    add r10, rsi
    cmp rax, r12
    jae if_avx512_skip_store
    mov dword ptr [r9 + rax*4], r10d
if_avx512_skip_store:
    inc rax
    blsr rbx, rbx
    jnz if_avx512_bits
if_avx512_next:
    add rsi, 64
    cmp rsi, rdi
    jbe if_avx512_loop
    vzeroupper
    jmp if_scalar

if_avx2_check:
    mov r10, r14
    and r10, MASK_TIER_AVX2
    cmp r10, MASK_TIER_AVX2
    jne if_sse_check
if_avx2:
    cmp rdx, 32
    jb if_sse_check
    vmovd xmm1, r8d
    vpbroadcastb ymm1, xmm1
    vmovdqa ymm5, ymmword ptr [CONST_LF64]
    mov rdi, rdx
    sub rdi, 32
if_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rcx + rsi]
    vpcmpeqb ymm2, ymm0, ymm1
    vpcmpeqb ymm3, ymm0, ymm5
    vpor ymm2, ymm2, ymm3
    vpmovmskb ebx, ymm2
    vpcmpeqb ymm3, ymm0, ymmword ptr [CONST_QUOTE64]
    vpcmpeqb ymm4, ymm0, ymmword ptr [CONST_BSLASH64]
    vpor ymm3, ymm3, ymm4
    vpmovmskb r10d, ymm3
    test r10d, r10d
    setnz r10b
    or r15b, r10b
    test ebx, ebx
    jz if_avx2_next
if_avx2_bits:
    tzcnt r10d, ebx
    lea r11, [rsi + r10]
    cmp rax, r12
    jae if_avx2_skip_store
    mov dword ptr [r9 + rax*4], r11d
if_avx2_skip_store:
    inc rax
    blsr ebx, ebx
    jnz if_avx2_bits
if_avx2_next:
    add rsi, 32
    cmp rsi, rdi
    jbe if_avx2_loop
    vzeroupper
    jmp if_scalar

if_sse_check:
    test r14, (CAP_SSE42 OR CAP_SSE2)
    jz if_scalar
if_sse:
    cmp rdx, 16
    jb if_scalar
    movd xmm1, r8d
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    movdqa xmm5, xmmword ptr [CONST_LF64]
    mov rdi, rdx
    sub rdi, 16
if_sse_loop:
    movdqu xmm0, xmmword ptr [rcx + rsi]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmm5
    por xmm2, xmm3
    pmovmskb ebx, xmm2
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [CONST_QUOTE64]
    movdqa xmm4, xmm0
    pcmpeqb xmm4, xmmword ptr [CONST_BSLASH64]
    por xmm3, xmm4
    pmovmskb r10d, xmm3
    test r10d, r10d
    setnz r10b
    or r15b, r10b
    test ebx, ebx
    jz if_sse_next
if_sse_bits:
    bsf r10d, ebx
    lea r11, [rsi + r10]
    cmp rax, r12
    jae if_sse_skip_store
    mov dword ptr [r9 + rax*4], r11d
if_sse_skip_store:
    inc rax
    lea r11d, [ebx - 1]
    and ebx, r11d
    jnz if_sse_bits
if_sse_next:
    add rsi, 16
    cmp rsi, rdi
    jbe if_sse_loop

if_scalar:
    cmp rsi, rdx
    jae if_finish
if_scalar_loop:
    movzx ebx, byte ptr [rcx + rsi]
    cmp ebx, r8d
    je if_sc_hit
    cmp ebx, 0Ah
    jne if_sc_chk_spec
if_sc_hit:
    cmp rax, r12
    jae if_sc_skip_store
    mov dword ptr [r9 + rax*4], esi
if_sc_skip_store:
    inc rax
    jmp if_sc_next
if_sc_chk_spec:
    cmp ebx, 22h
    je if_sc_set_spec
    cmp ebx, 5Ch
    jne if_sc_next
if_sc_set_spec:
    mov r15d, 1
if_sc_next:
    inc rsi
    cmp rsi, rdx
    jb if_scalar_loop

if_finish:
    test r13, r13
    jz if_epilogue
    movzx r15d, r15b
    mov dword ptr [r13], r15d
if_epilogue:
    pop r15
    pop r14
    pop r13
    pop r12
    pop rdi
    pop rsi
    pop rbx
    ret
axon_asm_index_fields ENDP


; =============================================================================
; size_t axon_asm_zigzag_delta_encode_i32(
;     const int32_t* input, size_t count, uint8_t* out_buf, size_t out_cap)
; Matches AXON Binary v3 Int32ColumnCodec (sign-extended int64 delta + ZigZag64 + VarInt).
; Uses AVX2 8-wide fast path for small deltas (-64..+63) with exact 32-bit overflow check.
; =============================================================================
PUBLIC axon_asm_zigzag_delta_encode_i32
axon_asm_zigzag_delta_encode_i32 PROC
    push rbx
    push rsi
    push rdi
    push r12
    push r13

    xor rax, rax
    test rdx, rdx
    jz ze32_done
    test rcx, rcx
    jz ze32_done
    test r8, r8
    jz ze32_done

    xor r10, r10                       ; prev (int64) = 0
    xor rsi, rsi
    mov rdi, r8
    lea rbx, [r8 + r9]

    cmp rdx, 9
    jb ze32_row_loop
    cmp r9, 9
    jb ze32_row_loop
    test qword ptr [g_axon_hw_caps], CAP_AVX2
    jz ze32_row_loop

    ; Encode element 0 scalar so i >= 1 guarantees input[i-1] is in bounds
    movsxd r10, dword ptr [rcx]
    mov rax, r10
    mov r11, rax
    sar r11, 63
    shl rax, 1
    xor rax, r11
ze32_first_vloop:
    cmp rdi, rbx
    jae ze32_overflow
    cmp rax, 80h
    jb ze32_first_vlast
    mov r11b, al
    or r11b, 80h
    mov byte ptr [rdi], r11b
    inc rdi
    shr rax, 7
    jmp ze32_first_vloop
ze32_first_vlast:
    mov byte ptr [rdi], al
    inc rdi
    mov rsi, 1

    lea r12, [rdx - 8]                 ; limit_i = count - 8
    lea r13, [rbx - 8]                 ; limit_out = out_end - 8
    vmovdqa ymm4, ymmword ptr [CONST_NOT7BIT32]
    vmovdqa ymm5, ymmword ptr [CONST_PACK_D2B32]
    jmp ze32_avx2_check

ALIGN 16
ze32_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rcx + rsi*4]
    vmovdqu ymm1, ymmword ptr [rcx + rsi*4 - 4]
    vpsubd ymm2, ymm0, ymm1            ; delta = cur - prevVec
    vpxor ymm1, ymm0, ymm1             ; cur ^ prevVec
    vpxor ymm0, ymm0, ymm2             ; cur ^ delta
    vpand ymm0, ymm0, ymm1             ; overflow = (cur ^ prevVec) & (cur ^ delta)
    vpsrad ymm0, ymm0, 31              ; sign-bit smear (0 or -1)
    vpslld ymm1, ymm2, 1               ; delta << 1
    vpsrad ymm2, ymm2, 31              ; delta >>a 31
    vpxor ymm2, ymm1, ymm2             ; zz = (delta << 1) ^ (delta >>a 31)
    vpor ymm0, ymm0, ymm2              ; zz | overflow_mask
    vptest ymm0, ymm4                  ; all 8 lanes in [0..127] without 32-bit overflow?
    jnz ze32_avx2_scalar_one

    vpshufb ymm2, ymm2, ymm5
    vmovd dword ptr [rdi], xmm2
    vextracti128 xmm0, ymm2, 1
    vmovd dword ptr [rdi + 4], xmm0
    add rdi, 8
    add rsi, 8

ze32_avx2_check:
    cmp rsi, r12
    ja ze32_avx2_exit
    cmp rdi, r13
    jbe ze32_avx2_loop
    jmp ze32_avx2_exit

ze32_avx2_scalar_one:
    movsxd r10, dword ptr [rcx + rsi*4 - 4]
    movsxd r11, dword ptr [rcx + rsi*4]
    mov rax, r11
    sub rax, r10
    mov r10, r11
    mov r11, rax
    sar r11, 63
    shl rax, 1
    xor rax, r11
ze32_avx2_vloop:
    cmp rdi, rbx
    jae ze32_avx2_overflow
    cmp rax, 80h
    jb ze32_avx2_vlast
    mov r11b, al
    or r11b, 80h
    mov byte ptr [rdi], r11b
    inc rdi
    shr rax, 7
    jmp ze32_avx2_vloop
ze32_avx2_vlast:
    mov byte ptr [rdi], al
    inc rdi
    inc rsi
    jmp ze32_avx2_check

ze32_avx2_overflow:
    vzeroupper
    xor rax, rax
    jmp ze32_done

ze32_avx2_exit:
    movsxd r10, dword ptr [rcx + rsi*4 - 4]
    vzeroupper
    cmp rsi, rdx
    jae ze32_ret_len

ze32_row_loop:
    movsxd r11, dword ptr [rcx + rsi*4]
    mov rax, r11
    sub rax, r10
    mov r10, r11

    mov r11, rax
    sar r11, 63
    shl rax, 1
    xor rax, r11

ze32_varint_loop:
    cmp rdi, rbx
    jae ze32_overflow
    cmp rax, 80h
    jb ze32_varint_last
    mov r11b, al
    or r11b, 80h
    mov byte ptr [rdi], r11b
    inc rdi
    shr rax, 7
    jmp ze32_varint_loop

ze32_varint_last:
    mov byte ptr [rdi], al
    inc rdi

    inc rsi
    cmp rsi, rdx
    jb ze32_row_loop

ze32_ret_len:
    mov rax, rdi
    sub rax, r8
    jmp ze32_done

ze32_overflow:
    xor rax, rax

ze32_done:
    pop r13
    pop r12
    pop rdi
    pop rsi
    pop rbx
    ret
axon_asm_zigzag_delta_encode_i32 ENDP


; =============================================================================
; size_t axon_asm_zigzag_delta_decode_i32(
;     const uint8_t* in_buf, size_t in_len, int32_t* output, size_t count)
; Uses AVX2 8-wide ZigZag + SIMD prefix-sum fast path for 1-byte varints.
; =============================================================================
PUBLIC axon_asm_zigzag_delta_decode_i32
axon_asm_zigzag_delta_decode_i32 PROC
    push rbx
    push rsi
    push rdi
    push r12
    push r13
    push r14
    push r15

    xor rax, rax
    test r9, r9
    jz zd32_done
    test rcx, rcx
    jz zd32_done
    test r8, r8
    jz zd32_done

    mov r12, rcx
    mov rsi, rcx
    lea rdi, [rcx + rdx]
    xor r10, r10
    xor rbx, rbx

    cmp r9, 8
    jb zd32_row_loop
    cmp rdx, 8
    jb zd32_row_loop
    test qword ptr [g_axon_hw_caps], CAP_AVX2
    jz zd32_row_loop

    lea r13, [r9 - 8]                  ; limit_i = count - 8
    lea r14, [rdi - 8]                 ; limit_in = in_end - 8
    mov r15, 8080808080808080h
    vpxor ymm3, ymm3, ymm3             ; ymm3 = [prev..prev] = 0
    vmovdqa ymm4, ymmword ptr [CONST_DWORD_ONE32]
    vpxor ymm5, ymm5, ymm5             ; ymm5 = 0

ALIGN 16
zd32_avx2_loop:
    mov rax, qword ptr [rsi]
    test rax, r15
    jnz zd32_avx2_scalar_one
    lea rcx, [r10 + 7FFFFE00h]         ; prev - (INT32_MIN + 512)
    mov edx, 0FFFFFC07h                ; SafeRange = (INT32_MAX - 504) - (INT32_MIN + 512)
    cmp rcx, rdx
    ja zd32_avx2_scalar_one

    vmovq xmm0, rax
    vpmovzxbd ymm0, xmm0               ; 8x uint8 -> 8x int32 zz
    vpand ymm1, ymm0, ymm4             ; zz & 1
    vpsrld ymm0, ymm0, 1               ; zz >> 1
    vpsubd ymm1, ymm5, ymm1            ; -(zz & 1)
    vpxor ymm0, ymm0, ymm1             ; d = zigzag_decode(zz)

    vpslldq ymm1, ymm0, 4
    vpaddd ymm0, ymm0, ymm1
    vpslldq ymm1, ymm0, 8
    vpaddd ymm0, ymm0, ymm1

    vpshufd xmm1, xmm0, 0FFh           ; [s3, s3, s3, s3]
    vinserti128 ymm1, ymm5, xmm1, 1    ; [0,0,0,0 | s3,s3,s3,s3]
    vpaddd ymm0, ymm0, ymm1
    vpaddd ymm0, ymm0, ymm3
    vmovdqu ymmword ptr [r8 + rbx*4], ymm0

    vextracti128 xmm1, ymm0, 1
    vpshufd xmm1, xmm1, 0FFh           ; [r7, r7, r7, r7]
    vmovd eax, xmm1
    movsxd r10, eax
    vpbroadcastd ymm3, xmm1

    add rsi, 8
    add rbx, 8

zd32_avx2_check:
    cmp rbx, r13
    ja zd32_avx2_exit
    cmp rsi, r14
    jbe zd32_avx2_loop
    jmp zd32_avx2_exit

zd32_avx2_scalar_one:
    xor rax, rax
    xor ecx, ecx
zd32_avx2_vloop:
    cmp rsi, rdi
    jae zd32_avx2_truncated
    movzx r11d, byte ptr [rsi]
    inc rsi
    mov edx, r11d
    and edx, 7Fh
    shl rdx, cl
    or rax, rdx
    test r11b, 80h
    jz zd32_avx2_vdone
    add ecx, 7
    cmp ecx, 70
    jae zd32_avx2_truncated
    jmp zd32_avx2_vloop
zd32_avx2_vdone:
    mov r11, rax
    shr rax, 1
    and r11, 1
    neg r11
    xor rax, r11
    add r10, rax
    mov dword ptr [r8 + rbx*4], r10d
    inc rbx
    vmovd xmm3, r10d
    vpbroadcastd ymm3, xmm3
    jmp zd32_avx2_check

zd32_avx2_truncated:
    vzeroupper
    xor rax, rax
    jmp zd32_done

zd32_avx2_exit:
    vzeroupper
    cmp rbx, r9
    jae zd32_ret_len

zd32_row_loop:
    xor rax, rax
    xor ecx, ecx

zd32_varint_loop:
    cmp rsi, rdi
    jae zd32_truncated
    movzx r11d, byte ptr [rsi]
    inc rsi
    mov edx, r11d
    and edx, 7Fh
    shl rdx, cl
    or rax, rdx
    test r11b, 80h
    jz zd32_varint_done
    add ecx, 7
    cmp ecx, 70
    jae zd32_truncated
    jmp zd32_varint_loop

zd32_varint_done:
    mov r11, rax
    shr rax, 1
    and r11, 1
    neg r11
    xor rax, r11

    add r10, rax
    mov dword ptr [r8 + rbx*4], r10d

    inc rbx
    cmp rbx, r9
    jb zd32_row_loop

zd32_ret_len:
    mov rax, rsi
    sub rax, r12
    jmp zd32_done

zd32_truncated:
    xor rax, rax

zd32_done:
    pop r15
    pop r14
    pop r13
    pop r12
    pop rdi
    pop rsi
    pop rbx
    ret
axon_asm_zigzag_delta_decode_i32 ENDP


; =============================================================================
; size_t axon_asm_pack_bools(
;     const uint8_t* input, size_t count, uint8_t* out_bits, uint64_t isa_flags)
; RCX = input, RDX = count, R8 = out_bits, R9 = isa_flags
; =============================================================================
PUBLIC axon_asm_pack_bools
axon_asm_pack_bools PROC
    push rbx
    push rsi

    xor rax, rax
    test rdx, rdx
    jz pb_done
    test rcx, rcx
    jz pb_done
    test r8, r8
    jz pb_done

    and r9, qword ptr [g_axon_hw_caps]
    xor rsi, rsi                       ; input index
    xor r10, r10                       ; output byte index

    cmp rdx, 32
    jb pb_sse_check
    test r9, CAP_AVX2
    jz pb_sse_check

    vpxor ymm2, ymm2, ymm2
    cmp rdx, 64
    jb pb_avx2_32_check
    mov rbx, rdx
    sub rbx, 64
ALIGN 16
pb_avx2_64_loop:
    vmovdqu ymm0, ymmword ptr [rcx + rsi]
    vmovdqu ymm1, ymmword ptr [rcx + rsi + 32]
    vpcmpeqb ymm0, ymm0, ymm2
    vpcmpeqb ymm1, ymm1, ymm2
    vpmovmskb r11d, ymm0
    vpmovmskb eax, ymm1
    not r11d
    not eax
    mov dword ptr [r8 + r10], r11d
    mov dword ptr [r8 + r10 + 4], eax
    add rsi, 64
    add r10, 8
    cmp rsi, rbx
    jbe pb_avx2_64_loop

pb_avx2_32_check:
    mov rbx, rdx
    sub rbx, 32
    cmp rsi, rbx
    ja pb_avx2_done
pb_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rcx + rsi]
    vpcmpeqb ymm0, ymm0, ymm2
    vpmovmskb r11d, ymm0
    not r11d
    mov dword ptr [r8 + r10], r11d
    add rsi, 32
    add r10, 4
    cmp rsi, rbx
    jbe pb_avx2_loop
pb_avx2_done:
    vzeroupper
    jmp pb_scalar

pb_sse_check:
    cmp rdx, 16
    jb pb_scalar
    test r9, (CAP_SSE42 OR CAP_SSE2)
    jz pb_scalar

    pxor xmm1, xmm1
    mov rbx, rdx
    sub rbx, 16
pb_sse_loop:
    movdqu xmm0, xmmword ptr [rcx + rsi]
    pcmpeqb xmm0, xmm1
    pmovmskb r11d, xmm0
    not r11d
    mov word ptr [r8 + r10], r11w
    add rsi, 16
    add r10, 2
    cmp rsi, rbx
    jbe pb_sse_loop

pb_scalar:
    cmp rsi, rdx
    jae pb_ret_len
pb_byte_loop:
    xor r11d, r11d                     ; packed byte
    xor ebx, ebx                       ; bit index 0..7
pb_bit_loop:
    cmp rsi, rdx
    jae pb_store_byte
    cmp byte ptr [rcx + rsi], 0
    je pb_bit_zero
    bts r11d, ebx
pb_bit_zero:
    inc rsi
    inc ebx
    cmp ebx, 8
    jb pb_bit_loop
pb_store_byte:
    mov byte ptr [r8 + r10], r11b
    inc r10
    cmp rsi, rdx
    jb pb_byte_loop

pb_ret_len:
    mov rax, r10

pb_done:
    pop rsi
    pop rbx
    ret
axon_asm_pack_bools ENDP


; =============================================================================
; void axon_asm_unpack_bools(const uint8_t* in_bits, size_t count, uint8_t* output)
; RCX = in_bits, RDX = count, R8 = output
; Uses AVX2 2x-unrolled 64-bools/iter (vpbroadcastd + vpshufb + vpand + vpminub).
; =============================================================================
PUBLIC axon_asm_unpack_bools
axon_asm_unpack_bools PROC
    test rdx, rdx
    jz ub_done
    test rcx, rcx
    jz ub_done
    test r8, r8
    jz ub_done

    xor r9, r9                         ; out index

    cmp rdx, 32
    jb ub_check8
    test qword ptr [g_axon_hw_caps], CAP_AVX2
    jz ub_check8

    vmovdqa ymm3, ymmword ptr [CONST_UB_SHUF32]
    vmovdqa ymm4, ymmword ptr [CONST_UB_BITMASK32]
    vmovdqa ymm5, ymmword ptr [CONST_ONES32]

    mov r10, rdx
    and r10, -64
    cmp r9, r10
    jae ub_avx2_32

ALIGN 16
ub_avx2_64_loop:
    vpbroadcastd ymm0, dword ptr [rcx]
    vpbroadcastd ymm1, dword ptr [rcx + 4]
    vpshufb ymm0, ymm0, ymm3
    vpshufb ymm1, ymm1, ymm3
    vpand ymm0, ymm0, ymm4
    vpand ymm1, ymm1, ymm4
    vpminub ymm0, ymm0, ymm5
    vpminub ymm1, ymm1, ymm5
    vmovdqu ymmword ptr [r8 + r9], ymm0
    vmovdqu ymmword ptr [r8 + r9 + 32], ymm1
    add rcx, 8
    add r9, 64
    cmp r9, r10
    jb ub_avx2_64_loop

ub_avx2_32:
    mov r10, rdx
    and r10, -32
    cmp r9, r10
    jae ub_avx2_done

    vpbroadcastd ymm0, dword ptr [rcx]
    vpshufb ymm0, ymm0, ymm3
    vpand ymm0, ymm0, ymm4
    vpminub ymm0, ymm0, ymm5
    vmovdqu ymmword ptr [r8 + r9], ymm0
    add rcx, 4
    add r9, 32

ub_avx2_done:
    vzeroupper

ub_check8:
    mov r10, rdx
    and r10, -8                        ; count rounded down to multiple of 8
    cmp r9, r10
    jae ub_tail

ub_loop8:
    movzx eax, byte ptr [rcx]
    inc rcx
    mov r11d, eax
    and r11d, 1
    mov byte ptr [r8 + r9 + 0], r11b
    mov r11d, eax
    shr r11d, 1
    and r11d, 1
    mov byte ptr [r8 + r9 + 1], r11b
    mov r11d, eax
    shr r11d, 2
    and r11d, 1
    mov byte ptr [r8 + r9 + 2], r11b
    mov r11d, eax
    shr r11d, 3
    and r11d, 1
    mov byte ptr [r8 + r9 + 3], r11b
    mov r11d, eax
    shr r11d, 4
    and r11d, 1
    mov byte ptr [r8 + r9 + 4], r11b
    mov r11d, eax
    shr r11d, 5
    and r11d, 1
    mov byte ptr [r8 + r9 + 5], r11b
    mov r11d, eax
    shr r11d, 6
    and r11d, 1
    mov byte ptr [r8 + r9 + 6], r11b
    shr eax, 7
    mov byte ptr [r8 + r9 + 7], al
    add r9, 8
    cmp r9, r10
    jb ub_loop8

ub_tail:
    cmp r9, rdx
    jae ub_done
    movzx eax, byte ptr [rcx]
ub_tail_loop:
    mov r11d, eax
    and r11d, 1
    mov byte ptr [r8 + r9], r11b
    shr eax, 1
    inc r9
    cmp r9, rdx
    jb ub_tail_loop

ub_done:
    ret
axon_asm_unpack_bools ENDP

END

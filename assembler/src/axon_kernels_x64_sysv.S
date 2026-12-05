# =============================================================================
# AXON v2.0 High-Performance x86-64 SIMD Assembly Kernels (GAS / System V AMD64)
# =============================================================================
# Target: Linux / POSIX x86-64 System V AMD64 ABI (RDI, RSI, RDX, RCX, R8, R9, [RSP+8]...)
# Fully position-independent (-fPIC) for ELF shared libraries (libaxon_asm.so)
# and static archives (libaxon_asm_static.a) across Alpine (musl), Debian, Ubuntu.
#
# Runtime Intel & AMD CPUID + XGETBV capability detection with safe multi-tier
# dispatch (requested_flags & g_axon_hw_caps):
#   - Tier 0: Scalar x86-64
#   - Tier 1: SSE4.2 (16 bytes/iter XMM pcmpeqb + pmovmskb)
#   - Tier 2: AVX2 + BMI1 + POPCNT (32 bytes/iter YMM)
#   - Tier 3: AVX-512BW + VL (64 bytes/iter ZMM)
# =============================================================================

.intel_syntax noprefix

.equ CAP_SSE2,           0x00000001
.equ CAP_SSSE3,          0x00000002
.equ CAP_SSE41,          0x00000004
.equ CAP_SSE42,          0x00000008
.equ CAP_POPCNT,         0x00000010
.equ CAP_PCLMULQDQ,      0x00000020
.equ CAP_AVX,            0x00000040
.equ CAP_AVX2,           0x00000080
.equ CAP_BMI1,           0x00000100
.equ CAP_BMI2,           0x00000200
.equ CAP_FMA,            0x00000400
.equ CAP_AVX512F,        0x00000800
.equ CAP_AVX512BW,       0x00001000
.equ CAP_AVX512VL,       0x00002000
.equ CAP_AVX512VBMI,     0x00004000
.equ CAP_AVX_VNNI,       0x00008000
.equ CAP_AMD_LZCNT,      0x00010000
.equ CAP_AMD_SSE4A,      0x00020000
.equ CAP_AMD_PREFETCHW,  0x00040000
.equ CAP_INTEL_HYBRID,   0x00080000

.equ MASK_TIER_AVX512,   (CAP_AVX512F | CAP_AVX512BW | CAP_AVX512VL)
.equ MASK_TIER_AVX2,     (CAP_AVX2 | CAP_BMI1)

.extern g_axon_hw_caps

.section .rodata
.p2align 6
.LCONST_LF64:
    .fill 64, 1, 0x0A
.p2align 6
.LCONST_CR64:
    .fill 64, 1, 0x0D
.p2align 6
.LCONST_TAB64:
    .fill 64, 1, 0x09
.p2align 6
.LCONST_QUOTE64:
    .fill 64, 1, 0x22
.p2align 6
.LCONST_BSLASH64:
    .fill 64, 1, 0x5C

.p2align 4
.LDIGIT_PAIRS:
    .ascii "00010203040506070809"
    .ascii "10111213141516171819"
    .ascii "20212223242526272829"
    .ascii "30313233343536373839"
    .ascii "40414243444546474849"
    .ascii "50515253545556575859"
    .ascii "60616263646566676869"
    .ascii "70717273747576777879"
    .ascii "80818283848586878889"
    .ascii "90919293949596979899"

.p2align 6
.LESC_LUT:
    .fill 9, 1, 0
    .byte 1, 1, 0, 0, 1
    .fill 20, 1, 0
    .byte 1
    .fill 57, 1, 0
    .byte 1
    .fill 163, 1, 0

.p2align 5
.LCONST_UB_SHUF32:
    .fill 8, 1, 0
    .fill 8, 1, 1
    .fill 8, 1, 2
    .fill 8, 1, 3

.p2align 5
.LCONST_UB_BITMASK32:
    .byte 0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80
    .byte 0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80
    .byte 0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80
    .byte 0x01, 0x02, 0x04, 0x08, 0x10, 0x20, 0x40, 0x80

.p2align 5
.LCONST_ONES32:
    .fill 32, 1, 1

.p2align 5
.LCONST_NOT7BIT32:
    .long 0xFFFFFF80, 0xFFFFFF80, 0xFFFFFF80, 0xFFFFFF80
    .long 0xFFFFFF80, 0xFFFFFF80, 0xFFFFFF80, 0xFFFFFF80

.p2align 5
.LCONST_PACK_D2B32:
    .byte 0x00, 0x04, 0x08, 0x0C
    .fill 12, 1, 0x80
    .byte 0x00, 0x04, 0x08, 0x0C
    .fill 12, 1, 0x80

.p2align 5
.LCONST_DWORD_ONE32:
    .long 1, 1, 1, 1, 1, 1, 1, 1

.text

# =============================================================================
# void axon_asm_detect_cpu(AxonCpuInfo* out_info)
# RDI = out_info
# =============================================================================
.globl axon_asm_detect_cpu
.type axon_asm_detect_cpu, @function
.p2align 4
axon_asm_detect_cpu:
    push rbx
    push r12
    push r13

    test rdi, rdi
    jz .Ldetect_done

    # Zero-initialize 96 bytes (12 qwords)
    xor eax, eax
    mov rcx, 12
    mov rsi, rdi
    rep stosq
    mov rdi, rsi

    xor r12, r12
    xor r13d, r13d

    # CPUID Leaf 0
    xor eax, eax
    xor ecx, ecx
    cpuid
    mov r13d, eax
    mov dword ptr [rdi + 16], eax
    mov dword ptr [rdi + 32], ebx
    mov dword ptr [rdi + 36], edx
    mov dword ptr [rdi + 40], ecx
    mov byte  ptr [rdi + 44], 0

    # Intel: "GenuineIntel"
    cmp ebx, 0x756E6547
    jne .Lcheck_amd_vendor
    cmp edx, 0x49656E69
    jne .Lcheck_amd_vendor
    cmp ecx, 0x6C65746E
    jne .Lcheck_amd_vendor
    mov dword ptr [rdi + 0], 1
    jmp .Lleaf1_check

.Lcheck_amd_vendor:
    # AMD: "AuthenticAMD"
    cmp ebx, 0x68747541
    jne .Lleaf1_check
    cmp edx, 0x69746E65
    jne .Lleaf1_check
    cmp ecx, 0x444D4163
    jne .Lleaf1_check
    mov dword ptr [rdi + 0], 2

.Lleaf1_check:
    cmp r13d, 1
    jb .Lext_leaves

    mov eax, 1
    xor ecx, ecx
    cpuid
    mov dword ptr [rdi + 24], eax

    bt edx, 26
    jnc .Ll1_no_sse2
    or r12, CAP_SSE2
.Ll1_no_sse2:
    bt ecx, 1
    jnc .Ll1_no_pclmul
    or r12, CAP_PCLMULQDQ
.Ll1_no_pclmul:
    bt ecx, 9
    jnc .Ll1_no_ssse3
    or r12, CAP_SSSE3
.Ll1_no_ssse3:
    bt ecx, 19
    jnc .Ll1_no_sse41
    or r12, CAP_SSE41
.Ll1_no_sse41:
    bt ecx, 20
    jnc .Ll1_no_sse42
    or r12, CAP_SSE42
.Ll1_no_sse42:
    bt ecx, 23
    jnc .Ll1_no_popcnt
    or r12, CAP_POPCNT
.Ll1_no_popcnt:
    xor esi, esi
    mov r8d, ecx
    bt r8d, 27
    jnc .Lleaf7_check

    xor ecx, ecx
    xgetbv
    mov r9d, eax

    and eax, 0x06
    cmp eax, 0x06
    jne .Lleaf7_check
    or esi, 1

    bt r8d, 28
    jnc .Ll1_no_avx
    or r12, CAP_AVX
.Ll1_no_avx:
    bt r8d, 12
    jnc .Ll1_no_fma
    or r12, CAP_FMA
.Ll1_no_fma:
    mov eax, r9d
    and eax, 0xE6
    cmp eax, 0xE6
    jne .Lleaf7_check
    or esi, 2

.Lleaf7_check:
    cmp r13d, 7
    jb .Lext_leaves

    mov eax, 7
    xor ecx, ecx
    cpuid
    mov r10d, eax

    bt ebx, 3
    jnc .Ll7_no_bmi1
    or r12, CAP_BMI1
.Ll7_no_bmi1:
    bt ebx, 8
    jnc .Ll7_no_bmi2
    or r12, CAP_BMI2
.Ll7_no_bmi2:
    bt edx, 15
    jnc .Ll7_no_hybrid
    or r12, CAP_INTEL_HYBRID
.Ll7_no_hybrid:
    test esi, 1
    jz .Lleaf7_sub1
    bt ebx, 5
    jnc .Ll7_no_avx2
    or r12, CAP_AVX2
.Ll7_no_avx2:
    test esi, 2
    jz .Lleaf7_sub1
    bt ebx, 16
    jnc .Ll7_no_avx512f
    or r12, CAP_AVX512F
.Ll7_no_avx512f:
    bt ebx, 30
    jnc .Ll7_no_avx512bw
    or r12, CAP_AVX512BW
.Ll7_no_avx512bw:
    bt ebx, 31
    jnc .Ll7_no_avx512vl
    or r12, CAP_AVX512VL
.Ll7_no_avx512vl:
    bt ecx, 1
    jnc .Lleaf7_sub1
    or r12, CAP_AVX512VBMI

.Lleaf7_sub1:
    cmp r10d, 1
    jb .Lext_leaves
    test esi, 1
    jz .Lext_leaves
    mov eax, 7
    mov ecx, 1
    cpuid
    bt eax, 4
    jnc .Lext_leaves
    or r12, CAP_AVX_VNNI

.Lext_leaves:
    mov eax, 0x80000000
    xor ecx, ecx
    cpuid
    mov dword ptr [rdi + 20], eax
    mov r11d, eax

    cmp r11d, 0x80000001
    jb .Lbrand_string_done

    mov eax, 0x80000001
    xor ecx, ecx
    cpuid
    bt ecx, 5
    jnc .Lext_no_lzcnt
    or r12, CAP_AMD_LZCNT
.Lext_no_lzcnt:
    bt ecx, 6
    jnc .Lext_no_sse4a
    or r12, CAP_AMD_SSE4A
.Lext_no_sse4a:
    bt ecx, 8
    jnc .Lext_no_prefetchw
    or r12, CAP_AMD_PREFETCHW
.Lext_no_prefetchw:
    cmp r11d, 0x80000004
    jb .Lbrand_string_done

    mov eax, 0x80000002
    cpuid
    mov dword ptr [rdi + 48], eax
    mov dword ptr [rdi + 52], ebx
    mov dword ptr [rdi + 56], ecx
    mov dword ptr [rdi + 60], edx

    mov eax, 0x80000003
    cpuid
    mov dword ptr [rdi + 64], eax
    mov dword ptr [rdi + 68], ebx
    mov dword ptr [rdi + 72], ecx
    mov dword ptr [rdi + 76], edx

    mov eax, 0x80000004
    cpuid
    mov dword ptr [rdi + 80], eax
    mov dword ptr [rdi + 84], ebx
    mov dword ptr [rdi + 88], ecx
    mov dword ptr [rdi + 92], edx

.Lbrand_string_done:
    mov qword ptr [rdi + 8], r12

    xor eax, eax
    mov rcx, r12
    and rcx, MASK_TIER_AVX512
    cmp rcx, MASK_TIER_AVX512
    jne .Ltry_tier_avx2
    mov eax, 3
    jmp .Lstore_tier

.Ltry_tier_avx2:
    mov rcx, r12
    and rcx, MASK_TIER_AVX2
    cmp rcx, MASK_TIER_AVX2
    jne .Ltry_tier_sse42
    mov eax, 2
    jmp .Lstore_tier

.Ltry_tier_sse42:
    test r12, CAP_SSE42
    jz .Lstore_tier
    mov eax, 1

.Lstore_tier:
    mov dword ptr [rdi + 4], eax

.Ldetect_done:
    pop r13
    pop r12
    pop rbx
    ret
.size axon_asm_detect_cpu, .-axon_asm_detect_cpu


# =============================================================================
# size_t axon_asm_find_line_end(const uint8_t* ptr, size_t len, uint64_t isa_flags)
# RDI = ptr, RSI = len, RDX = isa_flags
# =============================================================================
.globl axon_asm_find_line_end
.type axon_asm_find_line_end, @function
.p2align 4
axon_asm_find_line_end:
    test rsi, rsi
    jz .Lfl_ret_zero
    test rdi, rdi
    jz .Lfl_ret_zero

    and rdx, qword ptr [rip + g_axon_hw_caps]
    xor rax, rax

    mov r9, rdx
    and r9, MASK_TIER_AVX512
    cmp r9, MASK_TIER_AVX512
    je .Lfl_avx512

    test rdx, CAP_AVX2
    jnz .Lfl_avx2

    test rdx, (CAP_SSE42 | CAP_SSE2)
    jnz .Lfl_sse

    jmp .Lfl_scalar

.Lfl_avx512:
    cmp rsi, 64
    jb .Lfl_avx2_check
    vmovdqa64 zmm1, zmmword ptr [rip + .LCONST_LF64]
    mov r10, rsi
    sub r10, 64
.Lfl_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rdi + rax]
    vpcmpeqb k1, zmm0, zmm1
    kmovq r11, k1
    test r11, r11
    jnz .Lfl_avx512_found
    add rax, 64
    cmp rax, r10
    jbe .Lfl_avx512_loop
    vzeroupper
    jmp .Lfl_scalar
.Lfl_avx512_found:
    tzcnt r11, r11
    add rax, r11
    vzeroupper
    ret

.Lfl_avx2_check:
    test rdx, CAP_AVX2
    jz .Lfl_sse_check_tail
.Lfl_avx2:
    cmp rsi, 32
    jb .Lfl_sse_check_tail
    vmovdqa ymm1, ymmword ptr [rip + .LCONST_LF64]
    mov r10, rsi
    sub r10, 32
.Lfl_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rdi + rax]
    vpcmpeqb ymm0, ymm0, ymm1
    vpmovmskb r11d, ymm0
    test r11d, r11d
    jnz .Lfl_avx2_found
    add rax, 32
    cmp rax, r10
    jbe .Lfl_avx2_loop
    vzeroupper
    jmp .Lfl_scalar
.Lfl_avx2_found:
    bsf r11d, r11d
    add rax, r11
    vzeroupper
    ret

.Lfl_sse_check_tail:
    test rdx, (CAP_SSE42 | CAP_SSE2)
    jz .Lfl_scalar
.Lfl_sse:
    cmp rsi, 16
    jb .Lfl_scalar
    movdqa xmm1, xmmword ptr [rip + .LCONST_LF64]
    mov r10, rsi
    sub r10, 16
.Lfl_sse_loop:
    movdqu xmm0, xmmword ptr [rdi + rax]
    pcmpeqb xmm0, xmm1
    pmovmskb r11d, xmm0
    test r11d, r11d
    jnz .Lfl_sse_found
    add rax, 16
    cmp rax, r10
    jbe .Lfl_sse_loop
    jmp .Lfl_scalar
.Lfl_sse_found:
    bsf r11d, r11d
    add rax, r11
    ret

.Lfl_scalar:
    cmp rax, rsi
    jae .Lfl_done
.Lfl_scalar_loop:
    cmp byte ptr [rdi + rax], 0x0A
    je .Lfl_done
    inc rax
    cmp rax, rsi
    jb .Lfl_scalar_loop
.Lfl_done:
    ret
.Lfl_ret_zero:
    xor rax, rax
    ret
.size axon_asm_find_line_end, .-axon_asm_find_line_end


# =============================================================================
# int32_t axon_asm_needs_escape(const uint8_t* ptr, size_t len, uint8_t delim, uint64_t isa_flags)
# RDI = ptr, RSI = len, DL = delim, RCX = isa_flags
# =============================================================================
.globl axon_asm_needs_escape
.type axon_asm_needs_escape, @function
.p2align 4
axon_asm_needs_escape:
    test rsi, rsi
    jz .Lne_ret_0
    test rdi, rdi
    jz .Lne_ret_0

    movzx edx, dl
    and rcx, qword ptr [rip + g_axon_hw_caps]
    xor rax, rax

    mov r10, rcx
    and r10, MASK_TIER_AVX512
    cmp r10, MASK_TIER_AVX512
    je .Lne_avx512

    test rcx, CAP_AVX2
    jnz .Lne_avx2

    test rcx, (CAP_SSE42 | CAP_SSE2)
    jnz .Lne_sse

    jmp .Lne_scalar

.Lne_avx512:
    cmp rsi, 64
    jb .Lne_avx2_check
    vpbroadcastb zmm1, edx
    mov r10, rsi
    sub r10, 64
.Lne_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rdi + rax]
    vpcmpeqb k1, zmm0, zmm1
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_QUOTE64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_BSLASH64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_LF64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_CR64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_TAB64]
    korq k1, k1, k2
    kmovq r11, k1
    test r11, r11
    jnz .Lne_avx_hit
    add rax, 64
    cmp rax, r10
    jbe .Lne_avx512_loop
    vzeroupper
    jmp .Lne_scalar

.Lne_avx2_check:
    test rcx, CAP_AVX2
    jz .Lne_sse_tail
.Lne_avx2:
    cmp rsi, 32
    jb .Lne_sse_tail
    vmovd xmm1, edx
    vpbroadcastb ymm1, xmm1
    mov r10, rsi
    sub r10, 32
.Lne_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rdi + rax]
    vpcmpeqb ymm2, ymm0, ymm1
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_QUOTE64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_BSLASH64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_LF64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_CR64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_TAB64]
    vpor ymm2, ymm2, ymm3
    vpmovmskb r11d, ymm2
    test r11d, r11d
    jnz .Lne_avx_hit
    add rax, 32
    cmp rax, r10
    jbe .Lne_avx2_loop
    vzeroupper
    jmp .Lne_scalar

.Lne_avx_hit:
    vzeroupper
    mov eax, 1
    ret

.Lne_sse_tail:
    test rcx, (CAP_SSE42 | CAP_SSE2)
    jz .Lne_scalar
.Lne_sse:
    cmp rsi, 16
    jb .Lne_scalar
    movd xmm1, edx
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    mov r10, rsi
    sub r10, 16
.Lne_sse_loop:
    movdqu xmm0, xmmword ptr [rdi + rax]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_QUOTE64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_BSLASH64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_LF64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_CR64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_TAB64]
    por xmm2, xmm3
    pmovmskb r11d, xmm2
    test r11d, r11d
    jnz .Lne_ret_1
    add rax, 16
    cmp rax, r10
    jbe .Lne_sse_loop

.Lne_scalar:
    cmp rax, rsi
    jae .Lne_ret_0
    lea r10, [rip + .LESC_LUT]
.Lne_scalar_loop:
    movzx r11d, byte ptr [rdi + rax]
    cmp r11d, edx
    je .Lne_ret_1
    cmp byte ptr [r10 + r11], 0
    jne .Lne_ret_1
    inc rax
    cmp rax, rsi
    jb .Lne_scalar_loop
.Lne_ret_0:
    xor eax, eax
    ret
.Lne_ret_1:
    mov eax, 1
    ret
.size axon_asm_needs_escape, .-axon_asm_needs_escape


# =============================================================================
# size_t axon_asm_find_delim_or_special(const uint8_t* ptr, size_t len, uint8_t delim, uint64_t isa_flags)
# RDI = ptr, RSI = len, DL = delim, RCX = isa_flags
# =============================================================================
.globl axon_asm_find_delim_or_special
.type axon_asm_find_delim_or_special, @function
.p2align 4
axon_asm_find_delim_or_special:
    test rsi, rsi
    jz .Lfd_ret_zero
    test rdi, rdi
    jz .Lfd_ret_zero

    movzx edx, dl
    and rcx, qword ptr [rip + g_axon_hw_caps]
    xor rax, rax

    mov r10, rcx
    and r10, MASK_TIER_AVX512
    cmp r10, MASK_TIER_AVX512
    je .Lfd_avx512

    test rcx, CAP_AVX2
    jnz .Lfd_avx2

    test rcx, (CAP_SSE42 | CAP_SSE2)
    jnz .Lfd_sse

    jmp .Lfd_scalar

.Lfd_avx512:
    cmp rsi, 64
    jb .Lfd_avx2_check
    vpbroadcastb zmm1, edx
    mov r10, rsi
    sub r10, 64
.Lfd_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rdi + rax]
    vpcmpeqb k1, zmm0, zmm1
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_QUOTE64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_BSLASH64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_LF64]
    korq k1, k1, k2
    kmovq r11, k1
    test r11, r11
    jnz .Lfd_avx512_found
    add rax, 64
    cmp rax, r10
    jbe .Lfd_avx512_loop
    vzeroupper
    jmp .Lfd_scalar
.Lfd_avx512_found:
    tzcnt r11, r11
    add rax, r11
    vzeroupper
    ret

.Lfd_avx2_check:
    test rcx, CAP_AVX2
    jz .Lfd_sse_tail
.Lfd_avx2:
    cmp rsi, 32
    jb .Lfd_sse_tail
    vmovd xmm1, edx
    vpbroadcastb ymm1, xmm1
    mov r10, rsi
    sub r10, 32
.Lfd_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rdi + rax]
    vpcmpeqb ymm2, ymm0, ymm1
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_QUOTE64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_BSLASH64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_LF64]
    vpor ymm2, ymm2, ymm3
    vpmovmskb r11d, ymm2
    test r11d, r11d
    jnz .Lfd_avx2_found
    add rax, 32
    cmp rax, r10
    jbe .Lfd_avx2_loop
    vzeroupper
    jmp .Lfd_scalar
.Lfd_avx2_found:
    bsf r11d, r11d
    add rax, r11
    vzeroupper
    ret

.Lfd_sse_tail:
    test rcx, (CAP_SSE42 | CAP_SSE2)
    jz .Lfd_scalar
.Lfd_sse:
    cmp rsi, 16
    jb .Lfd_scalar
    movd xmm1, edx
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    mov r10, rsi
    sub r10, 16
.Lfd_sse_loop:
    movdqu xmm0, xmmword ptr [rdi + rax]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_QUOTE64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_BSLASH64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_LF64]
    por xmm2, xmm3
    pmovmskb r11d, xmm2
    test r11d, r11d
    jnz .Lfd_sse_found
    add rax, 16
    cmp rax, r10
    jbe .Lfd_sse_loop
    jmp .Lfd_scalar
.Lfd_sse_found:
    bsf r11d, r11d
    add rax, r11
    ret

.Lfd_scalar:
    cmp rax, rsi
    jae .Lfd_done
.Lfd_scalar_loop:
    movzx r11d, byte ptr [rdi + rax]
    cmp r11d, edx
    je .Lfd_done
    cmp r11d, 0x22
    je .Lfd_done
    cmp r11d, 0x5C
    je .Lfd_done
    cmp r11d, 0x0A
    je .Lfd_done
    inc rax
    cmp rax, rsi
    jb .Lfd_scalar_loop
.Lfd_done:
    ret
.Lfd_ret_zero:
    xor rax, rax
    ret
.size axon_asm_find_delim_or_special, .-axon_asm_find_delim_or_special


# =============================================================================
# size_t axon_asm_index_row_delims(
#     const uint8_t* ptr, size_t len, uint8_t delim, uint32_t* out_offsets,
#     size_t max_offsets, int32_t* out_has_special, uint64_t isa_flags)
# RDI = ptr, RSI = len, DL = delim, RCX = out_offsets, R8 = max_offsets,
# R9 = out_has_special, [RSP+8] before pushes = isa_flags ([RSP+48] after 5 pushes)
# =============================================================================
.globl axon_asm_index_row_delims
.type axon_asm_index_row_delims, @function
.p2align 4
axon_asm_index_row_delims:
    push rbx
    push r12
    push r13
    push r14
    push r15

    mov r14, qword ptr [rsp + 48]      # isa_flags (7th arg)

    xor r15d, r15d                     # has_special = 0
    xor rax, rax                       # delim_count = 0

    test rsi, rsi
    jz .Lidx_finish
    test rdi, rdi
    jz .Lidx_finish

    movzx edx, dl
    and r14, qword ptr [rip + g_axon_hw_caps]
    xor r12, r12                       # pos = 0

    mov r10, r14
    and r10, MASK_TIER_AVX512
    cmp r10, MASK_TIER_AVX512
    je .Lidx_avx512

    mov r10, r14
    and r10, MASK_TIER_AVX2
    cmp r10, MASK_TIER_AVX2
    je .Lidx_avx2

    test r14, (CAP_SSE42 | CAP_SSE2)
    jnz .Lidx_sse

    jmp .Lidx_scalar

.Lidx_avx512:
    cmp rsi, 64
    jb .Lidx_avx2_check
    vpbroadcastb zmm1, edx
    mov r13, rsi
    sub r13, 64
.Lidx_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rdi + r12]
    vpcmpeqb k1, zmm0, zmm1
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_QUOTE64]
    kmovq rbx, k2
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_BSLASH64]
    kmovq r10, k2
    or rbx, r10
    setnz r10b
    or r15b, r10b
    kmovq rbx, k1
    test rbx, rbx
    jz .Lidx_avx512_next
.Lidx_avx512_bits:
    tzcnt r10, rbx
    add r10, r12
    cmp rax, r8
    jae .Lidx_avx512_skip_store
    mov dword ptr [rcx + rax*4], r10d
.Lidx_avx512_skip_store:
    inc rax
    blsr rbx, rbx
    jnz .Lidx_avx512_bits
.Lidx_avx512_next:
    add r12, 64
    cmp r12, r13
    jbe .Lidx_avx512_loop
    vzeroupper
    jmp .Lidx_scalar

.Lidx_avx2_check:
    mov r10, r14
    and r10, MASK_TIER_AVX2
    cmp r10, MASK_TIER_AVX2
    jne .Lidx_sse_check
.Lidx_avx2:
    cmp rsi, 32
    jb .Lidx_sse_check
    vmovd xmm1, edx
    vpbroadcastb ymm1, xmm1
    mov r13, rsi
    sub r13, 32
.Lidx_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rdi + r12]
    vpcmpeqb ymm2, ymm0, ymm1
    vpmovmskb ebx, ymm2
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_QUOTE64]
    vpcmpeqb ymm4, ymm0, ymmword ptr [rip + .LCONST_BSLASH64]
    vpor ymm3, ymm3, ymm4
    vpmovmskb r10d, ymm3
    test r10d, r10d
    setnz r10b
    or r15b, r10b
    test ebx, ebx
    jz .Lidx_avx2_next
.Lidx_avx2_bits:
    tzcnt r10d, ebx
    lea r11, [r12 + r10]
    cmp rax, r8
    jae .Lidx_avx2_skip_store
    mov dword ptr [rcx + rax*4], r11d
.Lidx_avx2_skip_store:
    inc rax
    blsr ebx, ebx
    jnz .Lidx_avx2_bits
.Lidx_avx2_next:
    add r12, 32
    cmp r12, r13
    jbe .Lidx_avx2_loop
    vzeroupper
    jmp .Lidx_scalar

.Lidx_sse_check:
    test r14, (CAP_SSE42 | CAP_SSE2)
    jz .Lidx_scalar
.Lidx_sse:
    cmp rsi, 16
    jb .Lidx_scalar
    movd xmm1, edx
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    mov r13, rsi
    sub r13, 16
.Lidx_sse_loop:
    movdqu xmm0, xmmword ptr [rdi + r12]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    pmovmskb ebx, xmm2
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_QUOTE64]
    movdqa xmm4, xmm0
    pcmpeqb xmm4, xmmword ptr [rip + .LCONST_BSLASH64]
    por xmm3, xmm4
    pmovmskb r10d, xmm3
    test r10d, r10d
    setnz r10b
    or r15b, r10b
    test ebx, ebx
    jz .Lidx_sse_next
.Lidx_sse_bits:
    bsf r10d, ebx
    lea r11, [r12 + r10]
    cmp rax, r8
    jae .Lidx_sse_skip_store
    mov dword ptr [rcx + rax*4], r11d
.Lidx_sse_skip_store:
    inc rax
    lea r11d, [ebx - 1]
    and ebx, r11d
    jnz .Lidx_sse_bits
.Lidx_sse_next:
    add r12, 16
    cmp r12, r13
    jbe .Lidx_sse_loop

.Lidx_scalar:
    cmp r12, rsi
    jae .Lidx_finish
.Lidx_scalar_loop:
    movzx ebx, byte ptr [rdi + r12]
    cmp ebx, edx
    jne .Lidx_sc_chk_spec
    cmp rax, r8
    jae .Lidx_sc_skip_store
    mov dword ptr [rcx + rax*4], r12d
.Lidx_sc_skip_store:
    inc rax
    jmp .Lidx_sc_next
.Lidx_sc_chk_spec:
    cmp ebx, 0x22
    je .Lidx_sc_set_spec
    cmp ebx, 0x5C
    jne .Lidx_sc_next
.Lidx_sc_set_spec:
    mov r15d, 1
.Lidx_sc_next:
    inc r12
    cmp r12, rsi
    jb .Lidx_scalar_loop

.Lidx_finish:
    test r9, r9
    jz .Lidx_epilogue
    movzx r15d, r15b
    mov dword ptr [r9], r15d
.Lidx_epilogue:
    pop r15
    pop r14
    pop r13
    pop r12
    pop rbx
    ret
.size axon_asm_index_row_delims, .-axon_asm_index_row_delims


# =============================================================================
# size_t axon_asm_count_rows(const uint8_t* ptr, size_t len, uint64_t isa_flags)
# RDI = ptr, RSI = len, RDX = isa_flags
# =============================================================================
.globl axon_asm_count_rows
.type axon_asm_count_rows, @function
.p2align 4
axon_asm_count_rows:
    xor rax, rax
    test rsi, rsi
    jz .Lcr_done
    test rdi, rdi
    jz .Lcr_done

    and rdx, qword ptr [rip + g_axon_hw_caps]
    xor r9, r9

    mov r10, rdx
    and r10, (MASK_TIER_AVX512 | CAP_POPCNT)
    cmp r10, (MASK_TIER_AVX512 | CAP_POPCNT)
    je .Lcr_avx512

    mov r10, rdx
    and r10, (CAP_AVX2 | CAP_POPCNT)
    cmp r10, (CAP_AVX2 | CAP_POPCNT)
    je .Lcr_avx2

    mov r10, rdx
    and r10, (CAP_SSE42 | CAP_POPCNT)
    cmp r10, (CAP_SSE42 | CAP_POPCNT)
    je .Lcr_sse

    jmp .Lcr_scalar

.Lcr_avx512:
    cmp rsi, 64
    jb .Lcr_avx2_check
    vmovdqa64 zmm1, zmmword ptr [rip + .LCONST_LF64]
    mov r10, rsi
    sub r10, 64
.Lcr_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rdi + r9]
    vpcmpeqb k1, zmm0, zmm1
    kmovq r11, k1
    popcnt r11, r11
    add rax, r11
    add r9, 64
    cmp r9, r10
    jbe .Lcr_avx512_loop
    vzeroupper
    jmp .Lcr_scalar

.Lcr_avx2_check:
    mov r10, rdx
    and r10, (CAP_AVX2 | CAP_POPCNT)
    cmp r10, (CAP_AVX2 | CAP_POPCNT)
    jne .Lcr_sse_tail
.Lcr_avx2:
    cmp rsi, 32
    jb .Lcr_sse_tail
    vmovdqa ymm1, ymmword ptr [rip + .LCONST_LF64]
    mov r10, rsi
    sub r10, 32
.Lcr_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rdi + r9]
    vpcmpeqb ymm0, ymm0, ymm1
    vpmovmskb r11d, ymm0
    popcnt r11d, r11d
    add rax, r11
    add r9, 32
    cmp r9, r10
    jbe .Lcr_avx2_loop
    vzeroupper
    jmp .Lcr_scalar

.Lcr_sse_tail:
    mov r10, rdx
    and r10, (CAP_SSE42 | CAP_POPCNT)
    cmp r10, (CAP_SSE42 | CAP_POPCNT)
    jne .Lcr_scalar
.Lcr_sse:
    cmp rsi, 16
    jb .Lcr_scalar
    movdqa xmm1, xmmword ptr [rip + .LCONST_LF64]
    mov r10, rsi
    sub r10, 16
.Lcr_sse_loop:
    movdqu xmm0, xmmword ptr [rdi + r9]
    pcmpeqb xmm0, xmm1
    pmovmskb r11d, xmm0
    popcnt r11d, r11d
    add rax, r11
    add r9, 16
    cmp r9, r10
    jbe .Lcr_sse_loop

.Lcr_scalar:
    cmp r9, rsi
    jae .Lcr_done
.Lcr_scalar_loop:
    xor r11d, r11d
    cmp byte ptr [rdi + r9], 0x0A
    sete r11b
    add rax, r11
    inc r9
    cmp r9, rsi
    jb .Lcr_scalar_loop
.Lcr_done:
    ret
.size axon_asm_count_rows, .-axon_asm_count_rows


# =============================================================================
# int32_t axon_asm_parse_i64(const uint8_t* ptr, size_t len, int64_t* out_value)
# RDI = ptr, RSI = len, RDX = out_value
# =============================================================================
.globl axon_asm_parse_i64
.type axon_asm_parse_i64, @function
.p2align 4
axon_asm_parse_i64:
    push rbx

    test rdi, rdi
    jz .Lpi_fail
    test rsi, rsi
    jz .Lpi_fail
    test rdx, rdx
    jz .Lpi_fail

    lea rsi, [rdi + rsi]               # rsi = end pointer
    xor r9d, r9d                       # r9d = is_negative
    movzx eax, byte ptr [rdi]
    cmp al, 0x2D                       # '-'
    jne .Lpi_chk_plus
    mov r9d, 1
    inc rdi
    jmp .Lpi_after_sign
.Lpi_chk_plus:
    cmp al, 0x2B                       # '+'
    jne .Lpi_after_sign
    inc rdi
.Lpi_after_sign:
    cmp rdi, rsi
    jae .Lpi_fail

    xor r10, r10                       # unsigned accumulator
    mov r11, 0x0CCCCCCCCCCCCCCC        # floor(2^63 / 10) = 922337203685477580
    lea ebx, [r9d + 7]                 # max last digit when r10 == r11 (7 pos, 8 neg)

.Lpi_loop:
    movzx eax, byte ptr [rdi]
    sub eax, 0x30
    cmp eax, 9
    ja .Lpi_fail

    cmp r10, r11
    jae .Lpi_check_ovf
.Lpi_accum:
    lea r10, [r10 + r10*4]
    lea r10, [rax + r10*2]
    inc rdi
    cmp rdi, rsi
    jb .Lpi_loop

    test r9d, r9d
    jz .Lpi_store
    neg r10
.Lpi_store:
    mov qword ptr [rdx], r10
    mov eax, 1
    pop rbx
    ret

.Lpi_check_ovf:
    ja .Lpi_fail
    cmp eax, ebx
    ja .Lpi_fail
    jmp .Lpi_accum

.Lpi_fail:
    xor eax, eax
    pop rbx
    ret
.size axon_asm_parse_i64, .-axon_asm_parse_i64


# =============================================================================
# size_t axon_asm_format_i64(int64_t value, uint8_t* out_buf)
# RDI = value, RSI = out_buf (caller guarantees >= 24 bytes)
# =============================================================================
.globl axon_asm_format_i64
.type axon_asm_format_i64, @function
.p2align 4
axon_asm_format_i64:
    # Ultra-fast leaf path for common non-negative integers 0..99 (zero pushes / stack)
    cmp rdi, 100
    jae .Lfi_general
    cmp rdi, 10
    jb .Lfi_fast_1d
    lea r11, [rip + .LDIGIT_PAIRS]
    movzx eax, word ptr [r11 + rdi*2]
    mov word ptr [rsi], ax
    mov eax, 2
    ret
.Lfi_fast_1d:
    add dil, 0x30
    mov byte ptr [rsi], dil
    mov eax, 1
    ret

.Lfi_general:
    push rbx
    sub rsp, 48                        # [rsp..rsp+32] digits, [rsp+32..rsp+48] safe over-read pad

    mov rbx, rsi                       # rbx = original out_buf
    mov rcx, rsi                       # rcx = write cursor

    test rdi, rdi
    jns .Lfi_nonneg
    mov byte ptr [rcx], 0x2D           # '-'
    inc rcx
    neg rdi                            # safe even for INT64_MIN (2^63 unsigned)

.Lfi_nonneg:
    mov r8, rdi                        # r8 = unsigned magnitude
    mov rdi, rcx                       # rdi = write cursor after optional '-'
    lea rsi, [rsp + 32]                # rsi = temp buf end (grows backwards)
    lea r11, [rip + .LDIGIT_PAIRS]
    mov r10, 0x28F5C28F5C28F5C3        # exact magic multiplier for / 100

    cmp r8, 100
    jb .Lfi_final

.Lfi_loop:
    mov rax, r8
    shr rax, 2
    mul r10                            # rdx = floor((r8 >> 2) * M / 2^64)
    shr rdx, 2                         # rdx = q = floor(r8 / 100)
    imul r9, rdx, 100
    sub r8, r9                         # r8 = rem (0..99)
    movzx eax, word ptr [r11 + r8*2]
    sub rsi, 2
    mov word ptr [rsi], ax
    mov r8, rdx
    cmp r8, 100
    jae .Lfi_loop

.Lfi_final:
    cmp r8, 10
    jb .Lfi_one_digit
    movzx eax, word ptr [r11 + r8*2]
    sub rsi, 2
    mov word ptr [rsi], ax
    jmp .Lfi_copy

.Lfi_one_digit:
    add r8b, 0x30
    dec rsi
    mov byte ptr [rsi], r8b

.Lfi_copy:
    lea rcx, [rsp + 32]
    sub rcx, rsi                       # rcx = digit byte count (1..20)
    # Bounds-safe 16B+4B vector copy (out_buf >= 24 B, stack >= 48 B)
    movdqu xmm0, xmmword ptr [rsi]
    movdqu xmmword ptr [rdi], xmm0
    cmp rcx, 16
    jbe .Lfi_copy_done
    mov eax, dword ptr [rsi + 16]
    mov dword ptr [rdi + 16], eax
.Lfi_copy_done:
    add rdi, rcx
    mov rax, rdi
    sub rax, rbx                       # total bytes written (including optional '-')

    add rsp, 48
    pop rbx
    ret
.size axon_asm_format_i64, .-axon_asm_format_i64


# =============================================================================
# size_t axon_asm_zigzag_delta_encode_i64(
#     const int64_t* input, size_t count, uint8_t* out_buf, size_t out_cap)
# RDI = input, RSI = count, RDX = out_buf, RCX = out_cap
# =============================================================================
.globl axon_asm_zigzag_delta_encode_i64
.type axon_asm_zigzag_delta_encode_i64, @function
.p2align 4
axon_asm_zigzag_delta_encode_i64:
    push rbx

    xor rax, rax
    test rsi, rsi
    jz .Lze_done
    test rdi, rdi
    jz .Lze_done
    test rdx, rdx
    jz .Lze_done

    mov r8, rdi                        # r8 = input
    mov r9, rdx                        # r9 = out_buf start
    mov rdi, rdx                       # rdi = out cursor
    lea rbx, [rdx + rcx]               # rbx = out end
    xor r10, r10                       # prev = 0
    xor rcx, rcx                       # index = 0

.Lze_row_loop:
    mov r11, qword ptr [r8 + rcx*8]    # val = input[i]
    mov rax, r11
    sub rax, r10                       # delta = val - prev
    mov r10, r11                       # prev = val

    # ZigZag64: (delta << 1) ^ (delta >> 63)
    mov r11, rax
    sar r11, 63
    shl rax, 1
    xor rax, r11

.Lze_varint_loop:
    cmp rdi, rbx
    jae .Lze_overflow
    cmp rax, 0x80
    jb .Lze_varint_last
    mov r11b, al
    or r11b, 0x80
    mov byte ptr [rdi], r11b
    inc rdi
    shr rax, 7
    jmp .Lze_varint_loop

.Lze_varint_last:
    mov byte ptr [rdi], al
    inc rdi

    inc rcx
    cmp rcx, rsi
    jb .Lze_row_loop

    mov rax, rdi
    sub rax, r9
    jmp .Lze_done

.Lze_overflow:
    xor rax, rax

.Lze_done:
    pop rbx
    ret
.size axon_asm_zigzag_delta_encode_i64, .-axon_asm_zigzag_delta_encode_i64


# =============================================================================
# size_t axon_asm_zigzag_delta_decode_i64(
#     const uint8_t* in_buf, size_t in_len, int64_t* output, size_t count)
# RDI = in_buf, RSI = in_len, RDX = output, RCX = count
# =============================================================================
.globl axon_asm_zigzag_delta_decode_i64
.type axon_asm_zigzag_delta_decode_i64, @function
.p2align 4
axon_asm_zigzag_delta_decode_i64:
    push rbx
    push r12

    xor rax, rax
    test rcx, rcx
    jz .Lzd_done
    test rdi, rdi
    jz .Lzd_done
    test rdx, rdx
    jz .Lzd_done

    mov r8, rdi                        # r8 = in_buf start
    mov r9, rcx                        # r9 = count
    mov r12, rdx                       # r12 = output
    lea rdi, [rdi + rsi]               # rdi = in end
    mov rsi, r8                        # rsi = in cursor
    xor r10, r10                       # prev = 0
    xor rbx, rbx                       # row index = 0

.Lzd_row_loop:
    xor rax, rax                       # decoded uint64
    xor ecx, ecx                       # shift = 0

.Lzd_varint_loop:
    cmp rsi, rdi
    jae .Lzd_truncated
    movzx r11d, byte ptr [rsi]
    inc rsi
    mov edx, r11d
    and edx, 0x7F
    shl rdx, cl
    or rax, rdx
    test r11b, 0x80
    jz .Lzd_varint_done
    add ecx, 7
    cmp ecx, 70
    jae .Lzd_truncated
    jmp .Lzd_varint_loop

.Lzd_varint_done:
    # ZigZag64 decode: (u >> 1) ^ -(u & 1)
    mov r11, rax
    shr rax, 1
    and r11, 1
    neg r11
    xor rax, r11

    add r10, rax
    mov qword ptr [r12 + rbx*8], r10

    inc rbx
    cmp rbx, r9
    jb .Lzd_row_loop

    mov rax, rsi
    sub rax, r8                        # bytes consumed
    jmp .Lzd_done

.Lzd_truncated:
    xor rax, rax

.Lzd_done:
    pop r12
    pop rbx
    ret
.size axon_asm_zigzag_delta_decode_i64, .-axon_asm_zigzag_delta_decode_i64


# =============================================================================
# size_t axon_asm_copy_if_clean(
#     const uint8_t* src, size_t len, uint8_t delim, uint8_t* dst, uint64_t isa_flags)
# RDI = src, RSI = len, DL = delim, RCX = dst, R8 = isa_flags (pure leaf, zero pushes)
# =============================================================================
.globl axon_asm_copy_if_clean
.type axon_asm_copy_if_clean, @function
.p2align 4
axon_asm_copy_if_clean:
    xor rax, rax
    test rsi, rsi
    jz .Lcic_done
    test rdi, rdi
    jz .Lcic_dirty
    test rcx, rcx
    jz .Lcic_dirty

    movzx edx, dl
    and r8, qword ptr [rip + g_axon_hw_caps]

    cmp rsi, 32
    jb .Lcic_sse_check
    test r8, CAP_AVX2
    jz .Lcic_sse_check

    vmovd xmm1, edx
    vpbroadcastb ymm1, xmm1
    mov r10, rsi
    sub r10, 32
.Lcic_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rdi + rax]
    vpcmpeqb ymm2, ymm0, ymm1
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_QUOTE64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_BSLASH64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_LF64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_CR64]
    vpor ymm2, ymm2, ymm3
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_TAB64]
    vpor ymm2, ymm2, ymm3
    vpmovmskb r11d, ymm2
    test r11d, r11d
    jnz .Lcic_dirty_avx
    vmovdqu ymmword ptr [rcx + rax], ymm0
    add rax, 32
    cmp rax, r10
    jbe .Lcic_avx2_loop
    vzeroupper
    jmp .Lcic_scalar

.Lcic_dirty_avx:
    vzeroupper
    jmp .Lcic_dirty

.Lcic_sse_check:
    cmp rsi, 16
    jb .Lcic_scalar
    test r8, (CAP_SSE42 | CAP_SSE2)
    jz .Lcic_scalar

    movd xmm1, edx
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    mov r10, rsi
    sub r10, 16
.Lcic_sse_loop:
    movdqu xmm0, xmmword ptr [rdi + rax]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_QUOTE64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_BSLASH64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_LF64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_CR64]
    por xmm2, xmm3
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_TAB64]
    por xmm2, xmm3
    pmovmskb r11d, xmm2
    test r11d, r11d
    jnz .Lcic_dirty
    movdqu xmmword ptr [rcx + rax], xmm0
    add rax, 16
    cmp rax, r10
    jbe .Lcic_sse_loop

.Lcic_scalar:
    cmp rax, rsi
    jae .Lcic_done
    lea r9, [rip + .LESC_LUT]
.Lcic_scalar_loop:
    movzx r11d, byte ptr [rdi + rax]
    mov byte ptr [rcx + rax], r11b
    cmp r11d, edx
    je .Lcic_dirty
    cmp byte ptr [r9 + r11], 0
    jne .Lcic_dirty
    inc rax
    cmp rax, rsi
    jb .Lcic_scalar_loop

.Lcic_done:
    ret

.Lcic_dirty:
    mov rax, -1
    ret
.size axon_asm_copy_if_clean, .-axon_asm_copy_if_clean


# =============================================================================
# size_t axon_asm_index_fields(
#     const uint8_t* ptr, size_t len, uint8_t delim, uint32_t* out_offsets,
#     size_t max_offsets, int32_t* out_has_special, uint64_t isa_flags)
# RDI = ptr, RSI = len, DL = delim, RCX = out_offsets, R8 = max_offsets,
# R9 = out_has_special, [RSP+48] after 5 pushes = isa_flags
# =============================================================================
.globl axon_asm_index_fields
.type axon_asm_index_fields, @function
.p2align 4
axon_asm_index_fields:
    push rbx
    push r12
    push r13
    push r14
    push r15

    mov r14, qword ptr [rsp + 48]

    xor r15d, r15d
    xor rax, rax

    test rsi, rsi
    jz .Lif_finish
    test rdi, rdi
    jz .Lif_finish

    movzx edx, dl
    and r14, qword ptr [rip + g_axon_hw_caps]
    xor r12, r12

    mov r10, r14
    and r10, MASK_TIER_AVX512
    cmp r10, MASK_TIER_AVX512
    je .Lif_avx512

    mov r10, r14
    and r10, MASK_TIER_AVX2
    cmp r10, MASK_TIER_AVX2
    je .Lif_avx2

    test r14, (CAP_SSE42 | CAP_SSE2)
    jnz .Lif_sse

    jmp .Lif_scalar

.Lif_avx512:
    cmp rsi, 64
    jb .Lif_avx2_check
    vpbroadcastb zmm1, edx
    mov r13, rsi
    sub r13, 64
.Lif_avx512_loop:
    vmovdqu8 zmm0, zmmword ptr [rdi + r12]
    vpcmpeqb k1, zmm0, zmm1
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_LF64]
    korq k1, k1, k2
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_QUOTE64]
    kmovq rbx, k2
    vpcmpeqb k2, zmm0, zmmword ptr [rip + .LCONST_BSLASH64]
    kmovq r10, k2
    or rbx, r10
    setnz r10b
    or r15b, r10b
    kmovq rbx, k1
    test rbx, rbx
    jz .Lif_avx512_next
.Lif_avx512_bits:
    tzcnt r10, rbx
    add r10, r12
    cmp rax, r8
    jae .Lif_avx512_skip_store
    mov dword ptr [rcx + rax*4], r10d
.Lif_avx512_skip_store:
    inc rax
    blsr rbx, rbx
    jnz .Lif_avx512_bits
.Lif_avx512_next:
    add r12, 64
    cmp r12, r13
    jbe .Lif_avx512_loop
    vzeroupper
    jmp .Lif_scalar

.Lif_avx2_check:
    mov r10, r14
    and r10, MASK_TIER_AVX2
    cmp r10, MASK_TIER_AVX2
    jne .Lif_sse_check
.Lif_avx2:
    cmp rsi, 32
    jb .Lif_sse_check
    vmovd xmm1, edx
    vpbroadcastb ymm1, xmm1
    vmovdqa ymm5, ymmword ptr [rip + .LCONST_LF64]
    mov r13, rsi
    sub r13, 32
.Lif_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rdi + r12]
    vpcmpeqb ymm2, ymm0, ymm1
    vpcmpeqb ymm3, ymm0, ymm5
    vpor ymm2, ymm2, ymm3
    vpmovmskb ebx, ymm2
    vpcmpeqb ymm3, ymm0, ymmword ptr [rip + .LCONST_QUOTE64]
    vpcmpeqb ymm4, ymm0, ymmword ptr [rip + .LCONST_BSLASH64]
    vpor ymm3, ymm3, ymm4
    vpmovmskb r10d, ymm3
    test r10d, r10d
    setnz r10b
    or r15b, r10b
    test ebx, ebx
    jz .Lif_avx2_next
.Lif_avx2_bits:
    tzcnt r10d, ebx
    lea r11, [r12 + r10]
    cmp rax, r8
    jae .Lif_avx2_skip_store
    mov dword ptr [rcx + rax*4], r11d
.Lif_avx2_skip_store:
    inc rax
    blsr ebx, ebx
    jnz .Lif_avx2_bits
.Lif_avx2_next:
    add r12, 32
    cmp r12, r13
    jbe .Lif_avx2_loop
    vzeroupper
    jmp .Lif_scalar

.Lif_sse_check:
    test r14, (CAP_SSE42 | CAP_SSE2)
    jz .Lif_scalar
.Lif_sse:
    cmp rsi, 16
    jb .Lif_scalar
    movd xmm1, edx
    punpcklbw xmm1, xmm1
    punpcklwd xmm1, xmm1
    pshufd xmm1, xmm1, 0
    movdqa xmm5, xmmword ptr [rip + .LCONST_LF64]
    mov r13, rsi
    sub r13, 16
.Lif_sse_loop:
    movdqu xmm0, xmmword ptr [rdi + r12]
    movdqa xmm2, xmm0
    pcmpeqb xmm2, xmm1
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmm5
    por xmm2, xmm3
    pmovmskb ebx, xmm2
    movdqa xmm3, xmm0
    pcmpeqb xmm3, xmmword ptr [rip + .LCONST_QUOTE64]
    movdqa xmm4, xmm0
    pcmpeqb xmm4, xmmword ptr [rip + .LCONST_BSLASH64]
    por xmm3, xmm4
    pmovmskb r10d, xmm3
    test r10d, r10d
    setnz r10b
    or r15b, r10b
    test ebx, ebx
    jz .Lif_sse_next
.Lif_sse_bits:
    bsf r10d, ebx
    lea r11, [r12 + r10]
    cmp rax, r8
    jae .Lif_sse_skip_store
    mov dword ptr [rcx + rax*4], r11d
.Lif_sse_skip_store:
    inc rax
    lea r11d, [ebx - 1]
    and ebx, r11d
    jnz .Lif_sse_bits
.Lif_sse_next:
    add r12, 16
    cmp r12, r13
    jbe .Lif_sse_loop

.Lif_scalar:
    cmp r12, rsi
    jae .Lif_finish
.Lif_scalar_loop:
    movzx ebx, byte ptr [rdi + r12]
    cmp ebx, edx
    je .Lif_sc_hit
    cmp ebx, 0x0A
    jne .Lif_sc_chk_spec
.Lif_sc_hit:
    cmp rax, r8
    jae .Lif_sc_skip_store
    mov dword ptr [rcx + rax*4], r12d
.Lif_sc_skip_store:
    inc rax
    jmp .Lif_sc_next
.Lif_sc_chk_spec:
    cmp ebx, 0x22
    je .Lif_sc_set_spec
    cmp ebx, 0x5C
    jne .Lif_sc_next
.Lif_sc_set_spec:
    mov r15d, 1
.Lif_sc_next:
    inc r12
    cmp r12, rsi
    jb .Lif_scalar_loop

.Lif_finish:
    test r9, r9
    jz .Lif_epilogue
    movzx r15d, r15b
    mov dword ptr [r9], r15d
.Lif_epilogue:
    pop r15
    pop r14
    pop r13
    pop r12
    pop rbx
    ret
.size axon_asm_index_fields, .-axon_asm_index_fields


# =============================================================================
# size_t axon_asm_zigzag_delta_encode_i32(
#     const int32_t* input, size_t count, uint8_t* out_buf, size_t out_cap)
# RDI = input, RSI = count, RDX = out_buf, RCX = out_cap
# Uses AVX2 8-wide fast path for small deltas (-64..+63) with exact 32-bit overflow check.
# =============================================================================
.globl axon_asm_zigzag_delta_encode_i32
.type axon_asm_zigzag_delta_encode_i32, @function
.p2align 4
axon_asm_zigzag_delta_encode_i32:
    push rbx
    push r12
    push r13

    xor rax, rax
    test rsi, rsi
    jz .Lze32_done
    test rdi, rdi
    jz .Lze32_done
    test rdx, rdx
    jz .Lze32_done

    mov r8, rdi
    mov r9, rdx
    mov rdi, rdx
    lea rbx, [rdx + rcx]
    xor r10, r10

    cmp rsi, 9
    jb .Lze32_scalar_start
    cmp rcx, 9
    jb .Lze32_scalar_start
    test qword ptr [rip + g_axon_hw_caps], CAP_AVX2
    jz .Lze32_scalar_start

    # Encode element 0 scalar so i >= 1 guarantees input[i-1] is in bounds
    movsxd r10, dword ptr [r8]
    mov rax, r10
    mov r11, rax
    sar r11, 63
    shl rax, 1
    xor rax, r11
.Lze32_first_vloop:
    cmp rdi, rbx
    jae .Lze32_overflow
    cmp rax, 0x80
    jb .Lze32_first_vlast
    mov r11b, al
    or r11b, 0x80
    mov byte ptr [rdi], r11b
    inc rdi
    shr rax, 7
    jmp .Lze32_first_vloop
.Lze32_first_vlast:
    mov byte ptr [rdi], al
    inc rdi
    mov rcx, 1

    lea r12, [rsi - 8]                 # limit_i = count - 8
    lea r13, [rbx - 8]                 # limit_out = out_end - 8
    vmovdqa ymm4, ymmword ptr [rip + .LCONST_NOT7BIT32]
    vmovdqa ymm5, ymmword ptr [rip + .LCONST_PACK_D2B32]
    jmp .Lze32_avx2_check

.p2align 4
.Lze32_avx2_loop:
    vmovdqu ymm0, ymmword ptr [r8 + rcx*4]
    vmovdqu ymm1, ymmword ptr [r8 + rcx*4 - 4]
    vpsubd ymm2, ymm0, ymm1            # delta = cur - prevVec
    vpxor ymm1, ymm0, ymm1             # cur ^ prevVec
    vpxor ymm0, ymm0, ymm2             # cur ^ delta
    vpand ymm0, ymm0, ymm1             # overflow = (cur ^ prevVec) & (cur ^ delta)
    vpsrad ymm0, ymm0, 31              # sign-bit smear (0 or -1)
    vpslld ymm1, ymm2, 1               # delta << 1
    vpsrad ymm2, ymm2, 31              # delta >>a 31
    vpxor ymm2, ymm1, ymm2             # zz = (delta << 1) ^ (delta >>a 31)
    vpor ymm0, ymm0, ymm2              # zz | overflow_mask
    vptest ymm0, ymm4                  # all 8 lanes in [0..127] without 32-bit overflow?
    jnz .Lze32_avx2_scalar_one

    vpshufb ymm2, ymm2, ymm5
    vmovd dword ptr [rdi], xmm2
    vextracti128 xmm0, ymm2, 1
    vmovd dword ptr [rdi + 4], xmm0
    add rdi, 8
    add rcx, 8

.Lze32_avx2_check:
    cmp rcx, r12
    ja .Lze32_avx2_exit
    cmp rdi, r13
    jbe .Lze32_avx2_loop
    jmp .Lze32_avx2_exit

.Lze32_avx2_scalar_one:
    movsxd r10, dword ptr [r8 + rcx*4 - 4]
    movsxd r11, dword ptr [r8 + rcx*4]
    mov rax, r11
    sub rax, r10
    mov r10, r11
    mov r11, rax
    sar r11, 63
    shl rax, 1
    xor rax, r11
.Lze32_avx2_vloop:
    cmp rdi, rbx
    jae .Lze32_avx2_overflow
    cmp rax, 0x80
    jb .Lze32_avx2_vlast
    mov r11b, al
    or r11b, 0x80
    mov byte ptr [rdi], r11b
    inc rdi
    shr rax, 7
    jmp .Lze32_avx2_vloop
.Lze32_avx2_vlast:
    mov byte ptr [rdi], al
    inc rdi
    inc rcx
    jmp .Lze32_avx2_check

.Lze32_avx2_overflow:
    vzeroupper
    xor rax, rax
    jmp .Lze32_done

.Lze32_avx2_exit:
    movsxd r10, dword ptr [r8 + rcx*4 - 4]
    vzeroupper
    cmp rcx, rsi
    jae .Lze32_ret_len
    jmp .Lze32_row_loop

.Lze32_scalar_start:
    xor rcx, rcx

.Lze32_row_loop:
    movsxd r11, dword ptr [r8 + rcx*4]
    mov rax, r11
    sub rax, r10
    mov r10, r11

    mov r11, rax
    sar r11, 63
    shl rax, 1
    xor rax, r11

.Lze32_varint_loop:
    cmp rdi, rbx
    jae .Lze32_overflow
    cmp rax, 0x80
    jb .Lze32_varint_last
    mov r11b, al
    or r11b, 0x80
    mov byte ptr [rdi], r11b
    inc rdi
    shr rax, 7
    jmp .Lze32_varint_loop

.Lze32_varint_last:
    mov byte ptr [rdi], al
    inc rdi

    inc rcx
    cmp rcx, rsi
    jb .Lze32_row_loop

.Lze32_ret_len:
    mov rax, rdi
    sub rax, r9
    jmp .Lze32_done

.Lze32_overflow:
    xor rax, rax

.Lze32_done:
    pop r13
    pop r12
    pop rbx
    ret
.size axon_asm_zigzag_delta_encode_i32, .-axon_asm_zigzag_delta_encode_i32


# =============================================================================
# size_t axon_asm_zigzag_delta_decode_i32(
#     const uint8_t* in_buf, size_t in_len, int32_t* output, size_t count)
# RDI = in_buf, RSI = in_len, RDX = output, RCX = count
# Uses AVX2 8-wide ZigZag + SIMD prefix-sum fast path for 1-byte varints.
# =============================================================================
.globl axon_asm_zigzag_delta_decode_i32
.type axon_asm_zigzag_delta_decode_i32, @function
.p2align 4
axon_asm_zigzag_delta_decode_i32:
    push rbx
    push r12
    push r13
    push r14
    push r15

    xor rax, rax
    test rcx, rcx
    jz .Lzd32_done
    test rdi, rdi
    jz .Lzd32_done
    test rdx, rdx
    jz .Lzd32_done

    mov r8, rdi
    mov r9, rcx
    mov r12, rdx
    lea rdi, [rdi + rsi]
    mov rax, rsi                       # preserve in_len before overwriting rsi
    mov rsi, r8
    xor r10, r10
    xor rbx, rbx

    cmp r9, 8
    jb .Lzd32_row_loop
    cmp rax, 8
    jb .Lzd32_row_loop
    test qword ptr [rip + g_axon_hw_caps], CAP_AVX2
    jz .Lzd32_row_loop

    lea r13, [r9 - 8]                  # limit_i = count - 8
    lea r14, [rdi - 8]                 # limit_in = in_end - 8
    mov r15, 0x8080808080808080
    vpxor ymm3, ymm3, ymm3             # ymm3 = [prev..prev] = 0
    vmovdqa ymm4, ymmword ptr [rip + .LCONST_DWORD_ONE32]
    vpxor ymm5, ymm5, ymm5             # ymm5 = 0

.p2align 4
.Lzd32_avx2_loop:
    mov rax, qword ptr [rsi]
    test rax, r15
    jnz .Lzd32_avx2_scalar_one
    lea rcx, [r10 + 0x7FFFFE00]        # prev - (INT32_MIN + 512)
    mov edx, 0xFFFFFC07                # SafeRange = (INT32_MAX - 504) - (INT32_MIN + 512)
    cmp rcx, rdx
    ja .Lzd32_avx2_scalar_one

    vmovq xmm0, rax
    vpmovzxbd ymm0, xmm0               # 8x uint8 -> 8x int32 zz
    vpand ymm1, ymm0, ymm4             # zz & 1
    vpsrld ymm0, ymm0, 1               # zz >> 1
    vpsubd ymm1, ymm5, ymm1            # -(zz & 1)
    vpxor ymm0, ymm0, ymm1             # d = zigzag_decode(zz)

    vpslldq ymm1, ymm0, 4
    vpaddd ymm0, ymm0, ymm1
    vpslldq ymm1, ymm0, 8
    vpaddd ymm0, ymm0, ymm1

    vpshufd xmm1, xmm0, 0xFF           # [s3, s3, s3, s3]
    vinserti128 ymm1, ymm5, xmm1, 1    # [0,0,0,0 | s3,s3,s3,s3]
    vpaddd ymm0, ymm0, ymm1
    vpaddd ymm0, ymm0, ymm3
    vmovdqu ymmword ptr [r12 + rbx*4], ymm0

    vextracti128 xmm1, ymm0, 1
    vpshufd xmm1, xmm1, 0xFF           # [r7, r7, r7, r7]
    vmovd eax, xmm1
    movsxd r10, eax
    vpbroadcastd ymm3, xmm1

    add rsi, 8
    add rbx, 8

.Lzd32_avx2_check:
    cmp rbx, r13
    ja .Lzd32_avx2_exit
    cmp rsi, r14
    jbe .Lzd32_avx2_loop
    jmp .Lzd32_avx2_exit

.Lzd32_avx2_scalar_one:
    xor rax, rax
    xor ecx, ecx
.Lzd32_avx2_vloop:
    cmp rsi, rdi
    jae .Lzd32_avx2_truncated
    movzx r11d, byte ptr [rsi]
    inc rsi
    mov edx, r11d
    and edx, 0x7F
    shl rdx, cl
    or rax, rdx
    test r11b, 0x80
    jz .Lzd32_avx2_vdone
    add ecx, 7
    cmp ecx, 70
    jae .Lzd32_avx2_truncated
    jmp .Lzd32_avx2_vloop
.Lzd32_avx2_vdone:
    mov r11, rax
    shr rax, 1
    and r11, 1
    neg r11
    xor rax, r11
    add r10, rax
    mov dword ptr [r12 + rbx*4], r10d
    inc rbx
    vmovd xmm3, r10d
    vpbroadcastd ymm3, xmm3
    jmp .Lzd32_avx2_check

.Lzd32_avx2_truncated:
    vzeroupper
    xor rax, rax
    jmp .Lzd32_done

.Lzd32_avx2_exit:
    vzeroupper
    cmp rbx, r9
    jae .Lzd32_ret_len

.Lzd32_row_loop:
    xor rax, rax
    xor ecx, ecx

.Lzd32_varint_loop:
    cmp rsi, rdi
    jae .Lzd32_truncated
    movzx r11d, byte ptr [rsi]
    inc rsi
    mov edx, r11d
    and edx, 0x7F
    shl rdx, cl
    or rax, rdx
    test r11b, 0x80
    jz .Lzd32_varint_done
    add ecx, 7
    cmp ecx, 70
    jae .Lzd32_truncated
    jmp .Lzd32_varint_loop

.Lzd32_varint_done:
    mov r11, rax
    shr rax, 1
    and r11, 1
    neg r11
    xor rax, r11

    add r10, rax
    mov dword ptr [r12 + rbx*4], r10d

    inc rbx
    cmp rbx, r9
    jb .Lzd32_row_loop

.Lzd32_ret_len:
    mov rax, rsi
    sub rax, r8
    jmp .Lzd32_done

.Lzd32_truncated:
    xor rax, rax

.Lzd32_done:
    pop r15
    pop r14
    pop r13
    pop r12
    pop rbx
    ret
.size axon_asm_zigzag_delta_decode_i32, .-axon_asm_zigzag_delta_decode_i32


# =============================================================================
# size_t axon_asm_pack_bools(
#     const uint8_t* input, size_t count, uint8_t* out_bits, uint64_t isa_flags)
# RDI = input, RSI = count, RDX = out_bits, RCX = isa_flags
# =============================================================================
.globl axon_asm_pack_bools
.type axon_asm_pack_bools, @function
.p2align 4
axon_asm_pack_bools:
    xor rax, rax
    test rsi, rsi
    jz .Lpb_done
    test rdi, rdi
    jz .Lpb_done
    test rdx, rdx
    jz .Lpb_done

    and rcx, qword ptr [rip + g_axon_hw_caps]
    xor r8, r8                         # input index
    xor r10, r10                       # output byte index

    cmp rsi, 32
    jb .Lpb_sse_check
    test rcx, CAP_AVX2
    jz .Lpb_sse_check

    vpxor ymm2, ymm2, ymm2
    cmp rsi, 64
    jb .Lpb_avx2_32_check
    mov r9, rsi
    sub r9, 64
.p2align 4
.Lpb_avx2_64_loop:
    vmovdqu ymm0, ymmword ptr [rdi + r8]
    vmovdqu ymm1, ymmword ptr [rdi + r8 + 32]
    vpcmpeqb ymm0, ymm0, ymm2
    vpcmpeqb ymm1, ymm1, ymm2
    vpmovmskb r11d, ymm0
    vpmovmskb eax, ymm1
    not r11d
    not eax
    mov dword ptr [rdx + r10], r11d
    mov dword ptr [rdx + r10 + 4], eax
    add r8, 64
    add r10, 8
    cmp r8, r9
    jbe .Lpb_avx2_64_loop

.Lpb_avx2_32_check:
    mov r9, rsi
    sub r9, 32
    cmp r8, r9
    ja .Lpb_avx2_done
.Lpb_avx2_loop:
    vmovdqu ymm0, ymmword ptr [rdi + r8]
    vpcmpeqb ymm0, ymm0, ymm2
    vpmovmskb r11d, ymm0
    not r11d
    mov dword ptr [rdx + r10], r11d
    add r8, 32
    add r10, 4
    cmp r8, r9
    jbe .Lpb_avx2_loop
.Lpb_avx2_done:
    vzeroupper
    jmp .Lpb_scalar

.Lpb_sse_check:
    cmp rsi, 16
    jb .Lpb_scalar
    test rcx, (CAP_SSE42 | CAP_SSE2)
    jz .Lpb_scalar

    pxor xmm1, xmm1
    mov r9, rsi
    sub r9, 16
.Lpb_sse_loop:
    movdqu xmm0, xmmword ptr [rdi + r8]
    pcmpeqb xmm0, xmm1
    pmovmskb r11d, xmm0
    not r11d
    mov word ptr [rdx + r10], r11w
    add r8, 16
    add r10, 2
    cmp r8, r9
    jbe .Lpb_sse_loop

.Lpb_scalar:
    cmp r8, rsi
    jae .Lpb_ret_len
.Lpb_byte_loop:
    xor r11d, r11d
    xor r9d, r9d
.Lpb_bit_loop:
    cmp r8, rsi
    jae .Lpb_store_byte
    cmp byte ptr [rdi + r8], 0
    je .Lpb_bit_zero
    bts r11d, r9d
.Lpb_bit_zero:
    inc r8
    inc r9d
    cmp r9d, 8
    jb .Lpb_bit_loop
.Lpb_store_byte:
    mov byte ptr [rdx + r10], r11b
    inc r10
    cmp r8, rsi
    jb .Lpb_byte_loop

.Lpb_ret_len:
    mov rax, r10

.Lpb_done:
    ret
.size axon_asm_pack_bools, .-axon_asm_pack_bools


# =============================================================================
# void axon_asm_unpack_bools(const uint8_t* in_bits, size_t count, uint8_t* output)
# RDI = in_bits, RSI = count, RDX = output
# Uses AVX2 2x-unrolled 64-bools/iter (vpbroadcastd + vpshufb + vpand + vpminub).
# =============================================================================
.globl axon_asm_unpack_bools
.type axon_asm_unpack_bools, @function
.p2align 4
axon_asm_unpack_bools:
    test rsi, rsi
    jz .Lub_done
    test rdi, rdi
    jz .Lub_done
    test rdx, rdx
    jz .Lub_done

    xor r9, r9

    cmp rsi, 32
    jb .Lub_check8
    test qword ptr [rip + g_axon_hw_caps], CAP_AVX2
    jz .Lub_check8

    vmovdqa ymm3, ymmword ptr [rip + .LCONST_UB_SHUF32]
    vmovdqa ymm4, ymmword ptr [rip + .LCONST_UB_BITMASK32]
    vmovdqa ymm5, ymmword ptr [rip + .LCONST_ONES32]

    mov r10, rsi
    and r10, -64
    cmp r9, r10
    jae .Lub_avx2_32

.p2align 4
.Lub_avx2_64_loop:
    vpbroadcastd ymm0, dword ptr [rdi]
    vpbroadcastd ymm1, dword ptr [rdi + 4]
    vpshufb ymm0, ymm0, ymm3
    vpshufb ymm1, ymm1, ymm3
    vpand ymm0, ymm0, ymm4
    vpand ymm1, ymm1, ymm4
    vpminub ymm0, ymm0, ymm5
    vpminub ymm1, ymm1, ymm5
    vmovdqu ymmword ptr [rdx + r9], ymm0
    vmovdqu ymmword ptr [rdx + r9 + 32], ymm1
    add rdi, 8
    add r9, 64
    cmp r9, r10
    jb .Lub_avx2_64_loop

.Lub_avx2_32:
    mov r10, rsi
    and r10, -32
    cmp r9, r10
    jae .Lub_avx2_done

    vpbroadcastd ymm0, dword ptr [rdi]
    vpshufb ymm0, ymm0, ymm3
    vpand ymm0, ymm0, ymm4
    vpminub ymm0, ymm0, ymm5
    vmovdqu ymmword ptr [rdx + r9], ymm0
    add rdi, 4
    add r9, 32

.Lub_avx2_done:
    vzeroupper

.Lub_check8:
    mov r10, rsi
    and r10, -8
    cmp r9, r10
    jae .Lub_tail

.Lub_loop8:
    movzx eax, byte ptr [rdi]
    inc rdi
    mov r11d, eax
    and r11d, 1
    mov byte ptr [rdx + r9 + 0], r11b
    mov r11d, eax
    shr r11d, 1
    and r11d, 1
    mov byte ptr [rdx + r9 + 1], r11b
    mov r11d, eax
    shr r11d, 2
    and r11d, 1
    mov byte ptr [rdx + r9 + 2], r11b
    mov r11d, eax
    shr r11d, 3
    and r11d, 1
    mov byte ptr [rdx + r9 + 3], r11b
    mov r11d, eax
    shr r11d, 4
    and r11d, 1
    mov byte ptr [rdx + r9 + 4], r11b
    mov r11d, eax
    shr r11d, 5
    and r11d, 1
    mov byte ptr [rdx + r9 + 5], r11b
    mov r11d, eax
    shr r11d, 6
    and r11d, 1
    mov byte ptr [rdx + r9 + 6], r11b
    shr eax, 7
    mov byte ptr [rdx + r9 + 7], al
    add r9, 8
    cmp r9, r10
    jb .Lub_loop8

.Lub_tail:
    cmp r9, rsi
    jae .Lub_done
    movzx eax, byte ptr [rdi]
.Lub_tail_loop:
    mov r11d, eax
    and r11d, 1
    mov byte ptr [rdx + r9], r11b
    shr eax, 1
    inc r9
    cmp r9, rsi
    jb .Lub_tail_loop

.Lub_done:
    ret
.size axon_asm_unpack_bools, .-axon_asm_unpack_bools

.section .note.GNU-stack,"",@progbits

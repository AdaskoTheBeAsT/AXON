cmake_minimum_required(VERSION 3.20)
project(axon_asm VERSION 2.0.0 LANGUAGES C)

if(WIN32)
    enable_language(ASM_MASM)
    set(AXON_ASM_SRC src/axon_kernels_x64.asm)
    set(AXON_ASM_SHARED_EXTRA src/axon_asm.def)
else()
    enable_language(ASM)
    set(AXON_ASM_SRC src/axon_kernels_x64_sysv.S)
    set(AXON_ASM_SHARED_EXTRA "")
endif()

add_library(axon_asm SHARED
    ${AXON_ASM_SRC}
    src/axon_asm_dll.c
    ${AXON_ASM_SHARED_EXTRA}
)
target_compile_definitions(axon_asm PRIVATE AXON_ASM_BUILD_DLL)
target_include_directories(axon_asm PUBLIC include)

add_library(axon_asm_static STATIC
    ${AXON_ASM_SRC}
    src/axon_asm_dll.c
)
target_compile_definitions(axon_asm_static PUBLIC AXON_ASM_STATIC)
target_include_directories(axon_asm_static PUBLIC include)

if(MSVC)
    set_property(TARGET axon_asm PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
    set_property(TARGET axon_asm_static PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
else()
    set_target_properties(axon_asm PROPERTIES POSITION_INDEPENDENT_CODE ON)
    set_target_properties(axon_asm_static PROPERTIES POSITION_INDEPENDENT_CODE ON)
    target_compile_options(axon_asm PRIVATE $<$<COMPILE_LANGUAGE:C>:-O3 -Wall -Wextra -fvisibility=hidden>)
    target_compile_options(axon_asm_static PRIVATE $<$<COMPILE_LANGUAGE:C>:-O3 -Wall -Wextra -fvisibility=hidden>)
endif()

add_executable(test_asm test/test_asm.c)
target_link_libraries(test_asm PRIVATE axon_asm_static)
if(MSVC)
    set_property(TARGET test_asm PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
else()
    target_compile_options(test_asm PRIVATE -O3 -Wall -Wextra)
endif()

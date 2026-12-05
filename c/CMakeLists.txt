cmake_minimum_required(VERSION 3.20)
project(axon_c VERSION 2.0.0 LANGUAGES C)

set(CMAKE_C_STANDARD 11)
set(CMAKE_C_STANDARD_REQUIRED ON)
set(CMAKE_C_EXTENSIONS OFF)

add_library(axon STATIC src/axon.c)
target_include_directories(axon PUBLIC
    $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>
    $<INSTALL_INTERFACE:include>
)

add_executable(test_axon test/test_axon.c)
target_link_libraries(test_axon PRIVATE axon)
if(NOT WIN32)
    target_link_libraries(test_axon PRIVATE m)
endif()

if(MSVC)
    target_compile_options(axon PRIVATE /W4)
    target_compile_options(test_axon PRIVATE /W4)
else()
    target_compile_options(axon PRIVATE -Wall -Wextra -Wpedantic)
    target_compile_options(test_axon PRIVATE -Wall -Wextra -Wpedantic)
endif()

enable_testing()
add_test(NAME axon_c_tests COMMAND test_axon)

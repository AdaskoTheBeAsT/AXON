cmake_minimum_required(VERSION 3.20)
project(axon_parser VERSION 2.0.0 LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

# Library
add_library(axon_parser
    src/axon_parser.cpp
    src/axon_binary.cpp
)

target_include_directories(axon_parser
    PUBLIC
        $<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>
        $<INSTALL_INTERFACE:include>
)

# Example
add_executable(example
    example/main.cpp
)
target_link_libraries(example PRIVATE axon_parser)

# Tests & Benchmark
add_executable(test_axon
    test/test_axon.cpp
)
target_link_libraries(test_axon PRIVATE axon_parser)

# Compiler warnings
if(MSVC)
    target_compile_options(axon_parser PRIVATE /W4 /EHsc)
    target_compile_options(example PRIVATE /W4 /EHsc)
    target_compile_options(test_axon PRIVATE /W4 /EHsc)
else()
    target_compile_options(axon_parser PRIVATE -Wall -Wextra -Wpedantic)
    target_compile_options(example PRIVATE -Wall -Wextra -Wpedantic)
    target_compile_options(test_axon PRIVATE -Wall -Wextra -Wpedantic)
endif()

enable_testing()
add_test(NAME axon_tests COMMAND test_axon)

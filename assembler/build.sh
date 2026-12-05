#!/bin/sh
set -eu

SCRIPT_DIR="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
OUT_DIR="${1:-$SCRIPT_DIR/build-linux}"
CC_BIN="${CC:-gcc}"

mkdir -p "$OUT_DIR"

ASM_SRC="$SCRIPT_DIR/src/axon_kernels_x64_sysv.S"
DLL_SRC="$SCRIPT_DIR/src/axon_asm_dll.c"
TEST_SRC="$SCRIPT_DIR/test/test_asm.c"
INC_DIR="$SCRIPT_DIR/include"

"$CC_BIN" -fPIC -c "$ASM_SRC" -o "$OUT_DIR/axon_kernels_x64_sysv.o"
"$CC_BIN" -O3 -fPIC -Wall -Wextra -fvisibility=hidden -I"$INC_DIR" -DAXON_ASM_BUILD_DLL -c "$DLL_SRC" -o "$OUT_DIR/axon_asm_dll.o"
"$CC_BIN" -shared -Wl,--no-undefined -Wl,-z,noexecstack "$OUT_DIR/axon_kernels_x64_sysv.o" "$OUT_DIR/axon_asm_dll.o" -o "$OUT_DIR/libaxon_asm.so"
ar rcs "$OUT_DIR/libaxon_asm_static.a" "$OUT_DIR/axon_kernels_x64_sysv.o" "$OUT_DIR/axon_asm_dll.o"
"$CC_BIN" -O3 -Wall -Wextra -I"$INC_DIR" -DAXON_ASM_STATIC "$TEST_SRC" "$OUT_DIR/libaxon_asm_static.a" -o "$OUT_DIR/test_asm"

echo "Built: $OUT_DIR/libaxon_asm.so and $OUT_DIR/test_asm ($("$CC_BIN" --version | head -n 1))"

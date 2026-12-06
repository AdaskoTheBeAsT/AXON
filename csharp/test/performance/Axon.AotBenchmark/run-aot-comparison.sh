#!/usr/bin/env sh
set -eu

SCRIPT_DIR="$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)"
RID="${1:-linux-x64}"
COLD_LAUNCHES="${COLD_LAUNCHES:-10}"

CSPROJ="$SCRIPT_DIR/Axon.AotBenchmark.csproj"
OUT_ROOT="$SCRIPT_DIR/out"
OBJ_DIR="$SCRIPT_DIR/obj"

JIT_OUT="$OUT_ROOT/jit"
AOT_DEFAULT_OUT="$OUT_ROOT/aot-default"
AOT_NATIVE_OUT="$OUT_ROOT/aot-native"

rm -rf "$JIT_OUT" "$AOT_DEFAULT_OUT" "$AOT_NATIVE_OUT"

echo "Publishing .NET 11.0 JIT (CoreCLR)..."
dotnet publish "$CSPROJ" -c Release -r "$RID" --self-contained false -o "$JIT_OUT" >/dev/null

echo "Publishing NativeAOT 11.0 (default portable ISA)..."
rm -rf "$OBJ_DIR"
dotnet publish "$CSPROJ" -c Release -r "$RID" -p:UseAot=true -o "$AOT_DEFAULT_OUT" >/dev/null

echo "Publishing NativeAOT 11.0 (IlcInstructionSet=native + OptimizationPreference=Speed)..."
rm -rf "$OBJ_DIR"
dotnet publish "$CSPROJ" -c Release -r "$RID" -p:UseAot=true -p:AotIsa=native -p:AotOpt=Speed -o "$AOT_NATIVE_OUT" >/dev/null

echo ""
echo "=== STEADY-STATE + FIRST-CALL: .NET 11.0 JIT (CoreCLR, TieredPGO) ==="
"$JIT_OUT/Axon.AotBenchmark"

echo ""
echo "=== STEADY-STATE + FIRST-CALL: NativeAOT 11.0 (DEFAULT: portable ISA) ==="
"$AOT_DEFAULT_OUT/Axon.AotBenchmark"

echo ""
echo "=== STEADY-STATE + FIRST-CALL: NativeAOT 11.0 (IlcInstructionSet=native + OptimizationPreference=Speed) ==="
"$AOT_NATIVE_OUT/Axon.AotBenchmark"

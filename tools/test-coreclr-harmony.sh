#!/usr/bin/env bash
# Linux CoreCLR host, using the launcher's Harmony and the matching MonoMod build.
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd -P)"
REFERENCE_DIR="${HARMONY_REFERENCE_DIR:-$ROOT/../android/assets/dotnet_bcl}"
DOTNET="${DOTNET_BIN:-dotnet}"
for assembly in 0Harmony MonoMod.Core MonoMod.Utils MonoMod.Backports MonoMod.ILHelpers MonoMod.Iced Mono.Cecil; do
  [[ -f "$REFERENCE_DIR/$assembly.dll" ]] || { echo "Missing $REFERENCE_DIR/$assembly.dll" >&2; exit 1; }
done
REFERENCE_DIR="$(cd "$REFERENCE_DIR" && pwd -P)"
OUT="$(mktemp -d)"
trap 'rm -rf "$OUT"' EXIT
"$DOTNET" build "$ROOT/tests/CoreClrHarmony.Tests/CoreClrHarmony.Tests.csproj" -c Release -v:q \
  -p:HarmonyReferenceDir="$REFERENCE_DIR" --artifacts-path "$OUT/build" -o "$OUT/bin"
export LD_PRELOAD="${LD_PRELOAD:+$LD_PRELOAD:}libgcc_s.so.1"
"$DOTNET" "$OUT/bin/CoreClrHarmony.Tests.dll" --android-detection
"$DOTNET" "$OUT/bin/CoreClrHarmony.Tests.dll"

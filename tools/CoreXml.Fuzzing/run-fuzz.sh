#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
PROJECT="$SCRIPT_DIR/CoreXml.Fuzzing.csproj"
CORPORA_ROOT="$SCRIPT_DIR/corpora"
OUT_ROOT="$REPO_ROOT/artifacts/fuzzing"
TFM="${STX_FUZZ_TFM:-net11.0}"

MODE="${1:-help}"
TARGET="${2:-reader}"
DURATION_SECONDS="${3:-30}"

corpus_for_target() {
  case "$1" in
    reader|pipe|c14n|xsw) echo "$CORPORA_ROOT/corpus_xml" ;;
    zstd)                 echo "$CORPORA_ROOT/corpus_zstd" ;;
    soap)                 echo "$CORPORA_ROOT/corpus_soap" ;;
    json)                 echo "$CORPORA_ROOT/corpus_json" ;;
    serializer)           echo "$CORPORA_ROOT/corpus_serializer" ;;
    schema)               echo "$CORPORA_ROOT/corpus_schema" ;;
    container)            echo "$CORPORA_ROOT/corpus_container" ;;
    encoding)             echo "$CORPORA_ROOT/corpus_encoding" ;;
    *) echo "Unknown target: $1" >&2; exit 2 ;;
  esac
}

ensure_build() {
  dotnet build "$PROJECT" -c Release -f "$TFM" --nologo >/dev/null
}

DLL="$SCRIPT_DIR/bin/Release/$TFM/CoreXml.Fuzzing.dll"

case "$MODE" in
  seeds)
    ensure_build
    dotnet "$DLL" --generate-seeds "$CORPORA_ROOT"
    ;;

  replay)
    ensure_build
    ARTIFACT="${3:-$(corpus_for_target "$TARGET")}"
    dotnet "$DLL" --replay "$TARGET" "$ARTIFACT"
    ;;

  inproc)
    ensure_build
    CORPUS="$(corpus_for_target "$TARGET")"
    CRASHES="$OUT_ROOT/crashes-$TARGET"
    mkdir -p "$CRASHES"
    dotnet "$DLL" --inproc "$TARGET" "$CORPUS" "$DURATION_SECONDS" "$CRASHES"
    ;;

  smoke)
    ensure_build
    SECS="${2:-5}"
    FAILED=0
    for t in reader pipe c14n xsw zstd soap json serializer schema container encoding; do
      CORPUS="$(corpus_for_target "$t")"
      CRASHES="$OUT_ROOT/crashes-$t"
      mkdir -p "$CRASHES"
      if ! dotnet "$DLL" --inproc "$t" "$CORPUS" "$SECS" "$CRASHES"; then
        FAILED=1
      fi
    done
    exit "$FAILED"
    ;;

  sharpfuzz)
    if ! command -v sharpfuzz >/dev/null 2>&1; then
      echo "sharpfuzz CLI not found. Install with: dotnet tool install --global SharpFuzz.CommandLine" >&2
      exit 2
    fi
    if ! command -v libfuzzer-dotnet >/dev/null 2>&1; then
      echo "libfuzzer-dotnet not found on PATH. Build from https://github.com/Metalnem/libfuzzer-dotnet with clang -fsanitize=fuzzer." >&2
      exit 2
    fi

    PUB_DIR="$OUT_ROOT/publish-$TFM"
    rm -rf "$PUB_DIR"
    dotnet publish "$PROJECT" -c Release -f "$TFM" -o "$PUB_DIR" --nologo

    # Instrument only target CoreXml* shipping assemblies (leave BCL/runtime uninstrumented).
    for asm in \
      CoreXml.dll \
      CoreXml.Cryptography.dll \
      CoreXml.Compression.dll \
      CoreXml.CoreWCF.dll \
      CoreXml.CoreWCF.Security.dll \
      CoreXml.Json.dll \
      CoreXml.Json.AspNetCore.dll; do
      if [ -f "$PUB_DIR/$asm" ]; then
        sharpfuzz "$PUB_DIR/$asm"
      fi
    done

    CORPUS="$(corpus_for_target "$TARGET")"
    CRASHES="$OUT_ROOT/crashes-$TARGET"
    mkdir -p "$CRASHES"
    FUZZ_TARGET="$TARGET" libfuzzer-dotnet \
      --dotnetexec="$(command -v dotnet)" \
      --target_path="$PUB_DIR/CoreXml.Fuzzing.dll" \
      -max_total_time="$DURATION_SECONDS" \
      -rss_limit_mb=2048 \
      -timeout=10 \
      -max_len=65536 \
      -artifact_prefix="$CRASHES/" \
      "$CORPUS"
    ;;

  *)
    cat <<EOF
Usage: $(basename "$0") <mode> [target] [seconds|artifact]

Modes:
  seeds                        Generate seed corpora under $CORPORA_ROOT
  replay <target> [path]       Deterministically replay artifact or corpus
  inproc <target> [seconds]    Run bounded in-process mutation fuzzer
  smoke [seconds_per_target]   Run quick in-process smoke across all 11 targets
  sharpfuzz <target> [seconds] Instrument CoreXml* DLLs and run libfuzzer-dotnet

Targets: reader | pipe | c14n | xsw | zstd | soap | json | serializer | schema | container | encoding
EOF
    ;;
esac

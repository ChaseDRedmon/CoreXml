#!/usr/bin/env bash
set -euo pipefail

# Process-isolated SIMD width-forcing and scalar-fallback test matrix (P25.8 / #809).
# Builds the test assemblies once and runs the SIMD/scan/guard-page test suites in
# separate JIT-compiled child processes under each ISA mode so RyuJIT compiles the
# exact target width or scalar fallback path.

CONFIGURATION="Release"
INCLUDE_AVX512_DISABLE="auto"
ROOT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"

while [[ $# -gt 0 ]]; do
  case "$1" in
    -c|--configuration)
      CONFIGURATION="${2:?missing configuration value}"
      shift 2
      ;;
    --include-avx512-disable)
      INCLUDE_AVX512_DISABLE="yes"
      shift
      ;;
    -h|--help)
      cat <<'USAGE'
Usage: bash tools/stx-workflow/run-simd-matrix.sh [options]

Options:
  -c, --configuration <Debug|Release>   Build configuration (default: Release)
  --include-avx512-disable              Always include a DOTNET_EnableAVX512=0 run (x86_64)
  -h, --help                            Show this help
USAGE
      exit 0
      ;;
    *)
      echo "Unknown option: $1" >&2
      exit 2
      ;;
  esac
done

cd "$ROOT_DIR"
CORE_TESTS="tests/CoreXml.Tests/CoreXml.Tests.csproj"
SOURCEGEN_TESTS="tests/CoreXml.SourceGeneration.Tests/CoreXml.SourceGeneration.Tests.csproj"
CRYPTO_TESTS="tests/CoreXml.Cryptography.Tests/CoreXml.Cryptography.Tests.csproj"
CORE_FILTER="FullyQualifiedName~SimdGuardPageTests|FullyQualifiedName~ScanTests|FullyQualifiedName~P22CoreSimdTests|FullyQualifiedName~XmlLiteralRunTests|FullyQualifiedName~XmlUtf8TranscoderTests|FullyQualifiedName~AsyncStream|FullyQualifiedName~P23TextScalarEncodingTests|FullyQualifiedName~XmlSingleByteDecoderTests|FullyQualifiedName~XmlEncoding|FullyQualifiedName~XmlName|FullyQualifiedName~XmlWhitespace"
SOURCEGEN_FILTER="FullyQualifiedName~FastPathMilestoneS1Tests"
CRYPTO_FILTER="FullyQualifiedName~XmlPreflightSimdAndBase64Tests"

echo "==> Building SIMD test projects ($CONFIGURATION)..."
dotnet build "$CORE_TESTS" -c "$CONFIGURATION" --nologo -v minimal
dotnet build "$SOURCEGEN_TESTS" -c "$CONFIGURATION" --nologo -v minimal
dotnet build "$CRYPTO_TESTS" -c "$CONFIGURATION" --nologo -v minimal

run_mode() {
  local label="$1"
  shift
  echo ""
  echo "================================================================"
  echo "==> SIMD Matrix Mode: $label"
  echo "================================================================"
  env "$@" dotnet test --project "$CORE_TESTS" -c "$CONFIGURATION" --no-build --filter "$CORE_FILTER"
  env "$@" dotnet test --project "$SOURCEGEN_TESTS" -c "$CONFIGURATION" --no-build --filter "$SOURCEGEN_FILTER"
  env "$@" dotnet test --project "$CRYPTO_TESTS" -c "$CONFIGURATION" --no-build --filter "$CRYPTO_FILTER"
}

run_mode "Default host ISA"

HOST_ARCH="$(uname -m)"
if [[ "$HOST_ARCH" == "arm64" || "$HOST_ARCH" == "aarch64" ]]; then
  echo ""
  echo "==> Note: AdvSimd (NEON) is baseline on ARM64 in .NET and cannot be individually disabled;"
  echo "    running Default host ISA + DOTNET_EnableHWIntrinsic=0 (scalar fallback)."
else
  if [[ "$INCLUDE_AVX512_DISABLE" == "yes" ]] || { [[ -r /proc/cpuinfo ]] && grep -qw avx512f /proc/cpuinfo; }; then
    run_mode "DOTNET_EnableAVX512=0 (AVX2 / Vector256 forced on AVX-512 host)" DOTNET_EnableAVX512=0
  fi

  run_mode "DOTNET_EnableAVX2=0 (Vector128 forced)" DOTNET_EnableAVX2=0
fi

run_mode "DOTNET_EnableHWIntrinsic=0 (Scalar fallback forced)" DOTNET_EnableHWIntrinsic=0

echo ""
echo "==> All SIMD width-forcing matrix modes passed."

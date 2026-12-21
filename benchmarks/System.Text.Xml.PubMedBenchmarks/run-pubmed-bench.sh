#!/usr/bin/env bash
set -euo pipefail

# Cross-Language PubMed XML Benchmark Suite Runner
# Pinned authentic ~195 MB uncompressed NIH PubMed/MEDLINE 2026 baseline file:
#   Filename: pubmed26n0653.xml (from pubmed26n0653.xml.gz)
#   URL:      https://ftp.ncbi.nlm.nih.gov/pubmed/baseline/pubmed26n0653.xml.gz
#   Bytes:    198794071 (198.79 MB / 189.59 MiB)
#   SHA-256:  9b51e60e471073bf268f8636a00bb6e161fbb249a77d40d346b4b3c42802b091

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"

PUBMED_FILENAME="pubmed26n0653.xml"
PUBMED_GZ_FILENAME="pubmed26n0653.xml.gz"
PUBMED_URL="https://ftp.ncbi.nlm.nih.gov/pubmed/baseline/${PUBMED_GZ_FILENAME}"
PUBMED_GZ_MD5="cadfaff83189a98770cf21b3804796e3"
PUBMED_XML_SHA256="9b51e60e471073bf268f8636a00bb6e161fbb249a77d40d346b4b3c42802b091"

ATTR_FILENAME="attr-heavy-10mb.xml"
ATTR_XML_SHA256="cf7382b32bbdf60828342488613a4b2278a5adbea0034cb2e7f3bd6745cffa9e"

STAGE="all"
SKIP_BUILD=0
WARMUP=3
ITERS=20

usage() {
    cat <<EOF
Usage: $(basename "$0") [options]

Options:
  --stage <all|build|corpora|verify|tier1|tier2|tier3|attr-heavy|report>
                    Stage to execute (default: all)
  --skip-build      Skip building .NET/Rust/C++ engines
  --warmup <N>      Warmup iterations for timed runs (default: 3)
  --iters <N>       Timed iterations per workload (default: 20)
  -h, --help        Show this help text
EOF
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --stage)
            STAGE="${2:?--stage requires a value}"
            shift 2
            ;;
        --skip-build)
            SKIP_BUILD=1
            shift
            ;;
        --warmup)
            WARMUP="${2:?--warmup requires a value}"
            shift 2
            ;;
        --iters)
            ITERS="${2:?--iters requires a value}"
            shift 2
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "Unknown argument: $1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

log() {
    printf '[%s] %s\n' "$(date -u +%H:%M:%SZ)" "$*"
}

build_all_engines() {
    log "Building all engines in Release mode (native AVX2 host tuning)..."
    log "  [1/5] dotnet build net10.0"
    dotnet build "${SCRIPT_DIR}/dotnet/PubMedBench.csproj" -c Release -f net10.0

    log "  [2/5] dotnet build net11.0"
    dotnet build "${SCRIPT_DIR}/dotnet/PubMedBench.csproj" -c Release -f net11.0

    log "  [3/5] dotnet publish net11.0 NativeAOT (linux-x64, OptimizationPreference=Speed)"
    dotnet publish "${SCRIPT_DIR}/dotnet/PubMedBench.csproj" \
        -c Release \
        -f net11.0 \
        -r linux-x64 \
        -p:PublishAot=true \
        -p:OptimizationPreference=Speed \
        -o "${SCRIPT_DIR}/dotnet/publish/net11.0-aot"

    log "  [4/5] Rust cargo build --release (RUSTFLAGS='-C target-cpu=native')"
    RUSTFLAGS="-C target-cpu=native" cargo build --release --manifest-path "${SCRIPT_DIR}/rust/Cargo.toml"

    log "  [5/5] C/C++ CMake Release build (-O3 -march=native)"
    cmake -S "${SCRIPT_DIR}/cpp" -B "${SCRIPT_DIR}/cpp/build" -DCMAKE_BUILD_TYPE=Release
    cmake --build "${SCRIPT_DIR}/cpp/build" -j

    log "All 5 engine targets built cleanly."
}

ensure_corpora_shell() {
    local data_dir="${SCRIPT_DIR}/data"
    mkdir -p "${data_dir}"
    local pubmed_xml="${data_dir}/${PUBMED_FILENAME}"
    local pubmed_gz="${data_dir}/${PUBMED_GZ_FILENAME}"

    if [[ ! -f "${pubmed_xml}" ]]; then
        if [[ ! -f "${pubmed_gz}" ]]; then
            log "Downloading ${PUBMED_URL} -> ${pubmed_gz}"
            curl -fSL --retry 3 -o "${pubmed_gz}" "${PUBMED_URL}"
        fi
        local actual_md5
        actual_md5="$(md5sum "${pubmed_gz}" | awk '{print $1}')"
        if [[ "${actual_md5}" != "${PUBMED_GZ_MD5}" ]]; then
            echo "ERROR: MD5 mismatch for ${pubmed_gz}: got ${actual_md5}, expected ${PUBMED_GZ_MD5}" >&2
            exit 1
        fi
        log "Decompressing ${pubmed_gz} -> ${pubmed_xml}"
        gunzip -c "${pubmed_gz}" > "${pubmed_xml}.tmp"
        mv "${pubmed_xml}.tmp" "${pubmed_xml}"
    fi

    local actual_sha
    actual_sha="$(sha256sum "${pubmed_xml}" | awk '{print $1}')"
    if [[ "${actual_sha}" != "${PUBMED_XML_SHA256}" ]]; then
        echo "ERROR: SHA-256 mismatch for ${pubmed_xml}: got ${actual_sha}, expected ${PUBMED_XML_SHA256}" >&2
        exit 1
    fi
    printf '%s  %s\n' "${actual_sha}" "${PUBMED_FILENAME}" > "${data_dir}/${PUBMED_FILENAME}.sha256"

    local attr_xml="${data_dir}/${ATTR_FILENAME}"
    if [[ ! -f "${attr_xml}" ]]; then
        log "Generating deterministic 10 MB attribute-dense corpus -> ${attr_xml}"
        if [[ -x "${SCRIPT_DIR}/dotnet/publish/net11.0-aot/PubMedBench" ]]; then
            "${SCRIPT_DIR}/dotnet/publish/net11.0-aot/PubMedBench" --generate-attr-heavy "${attr_xml}" --target-mb 10
        else
            dotnet "${SCRIPT_DIR}/dotnet/bin/Release/net11.0/PubMedBench.dll" --generate-attr-heavy "${attr_xml}" --target-mb 10
        fi
    fi

    local actual_attr_sha
    actual_attr_sha="$(sha256sum "${attr_xml}" | awk '{print $1}')"
    if [[ "${actual_attr_sha}" != "${ATTR_XML_SHA256}" ]]; then
        echo "ERROR: SHA-256 mismatch for ${attr_xml}: got ${actual_attr_sha}, expected ${ATTR_XML_SHA256}" >&2
        exit 1
    fi
    printf '%s  %s\n' "${actual_attr_sha}" "${ATTR_FILENAME}" > "${data_dir}/${ATTR_FILENAME}.sha256"
    log "Corpora verified: ${PUBMED_FILENAME} and ${ATTR_FILENAME}."
}

print_cpu_policy() {
    local drv gov epp
    drv="$(cat /sys/devices/system/cpu/cpu0/cpufreq/scaling_driver 2>/dev/null || echo 'N/A')"
    gov="$(cat /sys/devices/system/cpu/cpu0/cpufreq/scaling_governor 2>/dev/null || echo 'N/A')"
    epp="$(cat /sys/devices/system/cpu/cpu0/cpufreq/energy_performance_preference 2>/dev/null || echo 'N/A')"
    log "Observed CPU scaling policy (unprivileged): driver=${drv}, governor=${gov}, epp=${epp}"
}

cd "${REPO_ROOT}"
print_cpu_policy

if [[ "${STAGE}" == "build" ]]; then
    build_all_engines
    exit 0
fi

if [[ "${SKIP_BUILD}" -eq 0 && ( "${STAGE}" == "all" || "${STAGE}" == "verify" ) ]]; then
    build_all_engines
fi

if [[ "${STAGE}" == "corpora" ]]; then
    ensure_corpora_shell
    python3 -I -B "${SCRIPT_DIR}/bench_runner.py" --stage corpora
    exit 0
fi

if [[ "${STAGE}" == "all" || "${STAGE}" == "verify" ]]; then
    ensure_corpora_shell
fi

python3 -I -B "${SCRIPT_DIR}/bench_runner.py" \
    --stage "${STAGE}" \
    --warmup "${WARMUP}" \
    --iters "${ITERS}"

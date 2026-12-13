#!/usr/bin/env bash
# Run a single checked-in healthcare driver in an empty result directory.
set -euo pipefail
repo=$(cd "${1:?Supply the combined checkout}" && pwd)
product=${2:?Provide the commit from micro/product.txt}
scope=${3:?Select the workload}
case "$scope" in
    deferred) study=p14/deferred ;;
    xcpd|xua|metadata) study=p15/$scope ;;
    *) exit 2 ;;
esac

mkdir "${4:?Supply a new output path}"
out=$(cd "$4" && pwd)
cd "$repo"
test "$(git rev-parse HEAD)" = "$product"
test -z "$(git status --porcelain)"
test "$(cat /sys/devices/system/cpu/cpu4/cpufreq/scaling_governor)" = performance
test "$(dotnet --version)" = 11.0.101
unset EnableNet11Benchmarks UseRuntimeAsync CustomBeforeMicrosoftCommonProps
export DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
here=docs/evidence/$study
git rev-parse HEAD HEAD^{tree} >"$out/product"
(cd "$here" && sha256sum --check --quiet probe.sha256)
date -u +%FT%TZ >"$out/interval"
bash "$here/measure.sh" "$repo" "$out/data" 4-7
date -u +%FT%TZ >>"$out/interval"
(cd "$out/data"; sha256sum --check --quiet samples.sha256 assemblies.sha256)
cmp "$out/product" <(head -2 "$out/data/identity.txt")
python3 -I -B "$here/summary.py" "$out/data" >"$out/summary.txt"
test "$(git rev-parse HEAD)" = "$product"
test -z "$(git status --porcelain)"
(cd "$out" && sha256sum product interval data/samples.sha256 summary.txt >receipt.sha256)
wc -l "$out/summary.txt"

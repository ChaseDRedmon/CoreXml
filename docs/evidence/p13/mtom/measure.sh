#!/usr/bin/env bash
# From a Linux checkout with the required SDK, runtimes and dotnet-trace installed.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
mkdir "${1:?Supply a new output directory outside the checkout}"
out=$(cd "$1" && pwd)
measure_cpus=${2:-2-5}
trace_cpus=${3:-6-9}
cd "$here/../../../.."
app=benchmarks/System.Text.Xml.DocumentBenchmarks
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
git rev-parse HEAD 'HEAD^{tree}' > "$out/revision"
dotnet build "$app" -c Release -m:3
for v in net11.0 net10.0; do
    sha256sum "$app/bin/Release/$v/"*.dll >> "$out/assemblies.sha256"
    timeout 280 dotnet "$app/bin/Release/$v/System.Text.Xml.DocumentBenchmarks.dll" --verify "$out/wire-$v" > "$out/verify-$v.log"
done

export DOTNET_gcServer=0 DOTNET_PROCESSOR_COUNT=4
for trial in 1 2 3; do
    order=(net11.0 net10.0)
    if [[ $trial == 2 ]]; then order=(net10.0 net11.0); fi
    for v in "${order[@]}"; do
        dll=$app/bin/Release/$v/System.Text.Xml.DocumentBenchmarks.dll
        timeout 540 taskset -c "$measure_cpus" dotnet "$dll" --measure "$trial" > "$out/trial-$trial-$v.csv"
    done
done
awk -F, 'NF!=16 {exit 1} FNR==1 && NR>1 {next} {print}' "$out"/trial-*.csv > "$out/observations.csv"
sha256sum -c --quiet "$out/assemblies.sha256"

# Run tracing in separate processes, after all timing.
cp -R "$here/Trace" "$out/Trace"
dotnet build "$out/Trace/Trace.csproj" -c Release
trace=$out/Trace/bin/Release/net11.0/Trace.dll
dotnet-trace --version > "$out/trace-version.txt"
for v in net11.0 net10.0; do
    dll=$PWD/$app/bin/Release/$v/System.Text.Xml.DocumentBenchmarks.dll
    for n in 1048576 65536; do
        for op in iti41 iti43; do
            for encoding in mtom text; do
                for mode in stock reflection generated; do
                    id=$v-$n-$op-$encoding-$mode
                    taskset -c "$trace_cpus" timeout 125 dotnet-trace collect --profile gc-verbose \
                        --output "$out/$id.nettrace" --show-child-io -- \
                        dotnet "$dll" --case "$mode" "$encoding" "$op" "$n" > "$out/$id.log"
                    grep -q "^0,.*,$mode,$encoding,$op,$n," "$out/$id.log"
                    dotnet "$trace" "$out/$id.nettrace" > "$out/$id.ndjson" 2> "$out/$id.counts"
                done
            done
        done
    done
done
sha256sum -c --quiet "$out/assemblies.sha256"
python3 -I -B "$here/report.py" "$out" "$out" "$out/summary"

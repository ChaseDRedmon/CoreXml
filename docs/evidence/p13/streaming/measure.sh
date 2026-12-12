#!/usr/bin/env bash
set -euo pipefail
ulimit -c 0
here=$(cd "$(dirname "$0")" && pwd)
mkdir "${1:?Supply a new external output directory}"
out=$(cd "$1" && pwd)
cpus=${2:-2-5}
cd "$here/../../../.."
app=tools/DocumentStreaming
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
git rev-parse HEAD 'HEAD^{tree}' > "$out/revision"
dotnet build "$app" -c Release -m:3
sha256sum "$app/bin/Release/net11.0/"*.dll > "$out/assemblies.sha256"
export DOTNET_gcServer=0 DOTNET_PROCESSOR_COUNT=4

run_cases() {
    local folder=$1
    shift
    timeout 1800 unshare --user --map-root-user --net bash -ec 'ip link set lo up;exec "$@"' bash \
        taskset -c "$cpus" python3 -I -B "$app/run.py" "$out/$folder" "$@" > "$out/$folder.log"
    sha256sum --check --quiet "$out/assemblies.sha256"
}
modes=(stock reflection generated)
shapes=(text mtom document)
for size in 1 64; do
    run_cases "wire-$size" --sizes "$size" --shapes document mtom text --modes "${modes[@]}" --tests wire
done
run_cases controls --sizes 1 64 --modes "${modes[@]}" --tests prefix quota cancel
run_cases flow-1 --sizes 1 64 --shapes "${shapes[@]}" --modes "${modes[@]}" --tests flow
run_cases flow-2 --sizes 1 64 --shapes "${shapes[@]}" --modes reflection generated stock --tests flow
run_cases flow-3 --sizes 1 64 --shapes "${shapes[@]}" --modes generated stock reflection --tests flow
run_cases pause --sizes 1 64 --shapes "${shapes[@]}" --modes "${modes[@]}" --tests pause

cp -R "$here/../mtom/Trace" "$out/Trace"
dotnet build "$out/Trace" -c Release
run_cases stacks --sizes 64 --shapes "${shapes[@]}" --modes "${modes[@]}" --tests flow --trace
mkdir "$out/trace-data"
for path in "$out"/stacks/*/*.nettrace; do
    key=$(basename "$(dirname "$path")")-$(basename "$path" .nettrace)
    dotnet "$out/Trace/bin/Release/net11.0/Trace.dll" "$path" > "$out/trace-data/$key.ndjson" 2> "$out/trace-data/$key.counts"
done
python3 -I -B "$here/report.py" "$out/report" --source "$out"

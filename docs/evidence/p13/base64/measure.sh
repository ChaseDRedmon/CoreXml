#!/usr/bin/env bash
set -euo pipefail
ulimit -c 0
here=$(cd "$(dirname "$0")" && pwd)
before=$(cd "${1:?Clean path to the baseline checkout}" && pwd)
after=$(cd "${2:?Clean path to the candidate checkout}" && pwd)
mkdir "${3:?New output directory}"
out=$(cd "$3" && pwd)
cpus=${4:-2-5}
app=tools/DocumentStreaming
export DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1 DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1

for phase in before after; do
    tree=${!phase}
    cd "$tree"
    test -z "$(git status --porcelain)"
    mkdir "$out/$phase"
    git rev-parse HEAD 'HEAD^{tree}' >"$out/$phase/revision"
    dotnet build "$app" -c Release -m:3 >"$out/$phase/build.log"
    sha256sum "$app/bin/Release/net11.0/"*.dll > "$out/$phase/assemblies.sha256"
done
diff -qr --exclude=bin --exclude=obj "$before/$app" "$after/$app"
cp -R "$after/docs/evidence/p13/mtom/Trace" "$out/Trace"
dotnet build "$out/Trace" -c Release >"$out/trace-build.log"
export DOTNET_gcServer=0 DOTNET_PROCESSOR_COUNT=4
run_pair() {
    local test=$1 folder=$2
    shift 2
    for phase in "${phases[@]}"; do
        cd "${!phase}"
        local dst="$out/$phase"
        sha256sum --check --quiet "$dst/assemblies.sha256"
        timeout 1200 unshare --user --map-root-user --net bash -ec 'ip link set lo up; exec "$@"' bash \
            taskset -c "$cpus" python3 -I -B "$app/run.py" "$dst/$folder" --shapes document \
            --sizes 1 64 --modes "${modes[@]}" --tests "$test" "$@" >"$dst/$folder.log"
        sha256sum --check --quiet "$dst/assemblies.sha256"
        echo "$phase $folder passed"
    done
}

modes=(stock reflection generated)
phases=(before after)
run_pair wire wire
run_pair flow flow-1
modes=(reflection generated stock)
phases=(after before)
run_pair flow flow-2
modes=(generated stock reflection)
phases=(before after)
run_pair flow flow-3
modes=(stock reflection generated)
phases=(after before)
run_pair pause pause
run_pair flow stacks --trace

for phase in before after; do
    dst="$out/$phase"
    mkdir "$dst/trace-data"
    for file in "$dst"/stacks/*/*.nettrace; do
        key=$(basename "$(dirname "$file")")-$(basename "$file" .nettrace)
        dotnet "$out/Trace/bin/Release/net11.0/Trace.dll" "$file" > "$dst/trace-data/$key.ndjson" 2>"$dst/trace-data/$key.counts"
    done
done
python3 -I -B "$here/report.py" --source "$out" --output "$out/data"

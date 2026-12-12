#!/usr/bin/env bash
# Pass two clean worktrees, a new external output directory, and optionally a CPU ID.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
base=$(cd "${1:?Supply baseline checkout}" && pwd)
candidate=$(cd "${2:?Supply candidate checkout}" && pwd)
mkdir "${3:?Supply new output path}"
out=$(cd "$3" && pwd)
cpu=${4:-6}
export DOTNET_PROCESSOR_COUNT=2 DOTNET_gcServer=0 DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
cd "$out"
cp -R "$here/Probe" .
dotnet --version > identity.txt
for stage in base candidate; do
    if [[ $stage == base ]]; then source=$base; include=false; else source=$candidate; include=true; fi
    test -z "$(git -C "$source" status --porcelain)"
    git -C "$source" rev-parse HEAD HEAD^{tree} >> identity.txt
    dotnet build Probe/Probe.csproj -c Release -m:3 -p:Source="$source" -p:IncludeNodes="$include" \
        --artifacts-path "$out/$stage" >"$stage-build.log"
    for tfm in net10.0 net11.0; do
        folder="$stage/bin/Probe/release_${tfm}"
        cmp "$folder/System.Text.Xml.dll" "$stage/bin/System.Text.Xml/release_$tfm/System.Text.Xml.dll"
        sha256sum "$folder"/*.dll >> assemblies.sha256
    done
    test -z "$(git -C "$source" status --porcelain)"
done
for trial in 1 2 3 4 5 6; do
    stages=(base candidate)
    if (( trial % 2 == 0 )); then stages=(candidate base); fi
    for tfm in net10.0 net11.0; do
        for stage in "${stages[@]}"; do
            taskset -c "$cpu" dotnet "$stage/bin/Probe/release_$tfm/Probe.dll" > "$stage-$tfm-$trial.csv"
        done
    done
done
sha256sum --check --quiet assemblies.sha256
sha256sum *.csv identity.txt assemblies.sha256 > samples.sha256

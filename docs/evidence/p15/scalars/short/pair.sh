#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
before=$(cd "${1:?Baseline checkout after Release builds of both TFMs}" && pwd)
after=$(cd "${2:?Candidate checkout after Release builds of both TFMs}" && pwd)
mkdir "${3:?New external output directory}"
out=$(cd "$3" && pwd)
cpu=${4:-2}
(cd "$here" && sha256sum --check --quiet probe.sha256)
cp -R "$here/Probe" "$out/"
cd "$out"
export DOTNET_gcServer=0 DOTNET_TieredPGO=1 DOTNET_TieredCompilation=1 DOTNET_PROCESSOR_COUNT=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for phase in base candidate; do
    if [[ $phase == base ]]; then source=$before; else source=$after; fi
    mkdir "$phase"
    test -z "$(git -C "$source" status --porcelain)"
    git -C "$source" rev-parse HEAD HEAD^{tree} > "$phase/identity.txt"
    dotnet --version >> "$phase/identity.txt"
    echo "$cpu" >> "$phase/identity.txt"
    input="$source/src/System.Text.Xml/bin/Release"
    dotnet build Probe -c Release --artifacts-path "$out/$phase/build" -p:Input="$input" > "$phase/build.log" ||
        { tail -20 "$phase/build.log"; exit 1; }
    (
        cd "$phase"
        for n in 10 11; do
            path=build/bin/Wide/release_net$n.0
            cmp "$path/System.Text.Xml.dll" "$input/net$n.0/System.Text.Xml.dll"
            sha256sum "$path"/*.dll >> assemblies.sha256
        done
        echo 'runtime,count,mode,wire_bytes,sample,ops,us_op,managed_B_op,gen0,gen1,gen2' > runs.csv
    )
done
order=(base candidate)
for n in 10 11; do
    for count in 24 64 256 1024 4096; do
        for mode in single resume; do
            for phase in "${order[@]}"; do
                echo "$phase net$n.0 $count $mode" >> commands
                timeout 180 taskset -c "$cpu" dotnet "$phase/build/bin/Wide/release_net$n.0/Wide.dll" "$count" "$mode" \
                    >> "$phase/runs.csv" 2>> "$phase/runs.log" ||
                    { tail -1 commands; tail -15 "$phase/runs.log"; exit 1; }
            done
            order=("${order[1]}" "${order[0]}")
        done
    done
done
for phase in base candidate; do
    (cd "$phase" && sha256sum --check --quiet assemblies.sha256 &&
        sha256sum runs.csv runs.log identity.txt assemblies.sha256 > samples.sha256)
done

#!/usr/bin/env bash
# Longer .NET 11 match probe with two clean checkouts with the same targeted profile and a new external output path.
set -euo pipefail
base=$(cd "${1:?Baseline checkout}" && pwd)
candidate=$(cd "${2:?Candidate checkout}" && pwd)
mkdir "${3:?Fresh results directory}"
out=$(cd "$3" && pwd)
cpu=${4:-4-7}
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0 DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
for phase in base candidate; do
    if [[ $phase == base ]]; then source=$base; else source=$candidate; fi
    cd "$source"
    test -z "$(git status --porcelain)"
    (cd docs/evidence/p15/xcpd && sha256sum --check --quiet probe.sha256)
    cmp docs/evidence/p15/xcpd/probe.sha256 "$base/docs/evidence/p15/xcpd/probe.sha256"
    target="$out/$phase"
    mkdir "$target"
    git rev-parse HEAD HEAD^{tree} > "$target/identity.txt"
    dotnet --version >> "$target/identity.txt"
    cp -R docs/evidence/p15/xcpd/Pipeline "$target/"
    program="$target/Pipeline/Program.cs"
    sed -i -e 's/warm = 512, iterations = 1024/warm = 8192, iterations = 8192/' \
        -e 's/foreach (int seed in new\[\] { 1, 2, 3, 4 })/foreach (int seed in new[] { 1 })/' "$program"
    grep -qF 'warm = 8192, iterations = 8192' "$program"
    grep -qF 'foreach (int seed in new[] { 1 })' "$program"
    dotnet build "$target/Pipeline/Pipeline.csproj" -c Release -f net11.0 -m:3 -p:Source="$source" \
        --artifacts-path "$target/build" > "$target/build.log"
    cd "$target"
    for tfm in net11.0; do
        path="build/bin/Pipeline/release_$tfm"
        for project in System.Text.Xml System.Text.Xml.CoreWCF; do
            cmp "$path/$project.dll" "build/bin/$project/release_$tfm/$project.dll"
        done
        project=System.Text.Xml.Healthcare.Contracts
        mapfile -t outputs < <(find "build/bin/$project" -name "$project.dll")
        test "${#outputs[@]}" -eq 1
        cmp "$path/$project.dll" "${outputs[0]}"
        sha256sum "$path"/*.dll >> assemblies.sha256
    done
done
cd "$out"
modes=(stock reflection generated)
order=(base candidate)
for trial in 1 2 3 4 5 6; do
    for tfm in net11.0; do
        for mode in "${modes[@]}"; do
            for phase in "${order[@]}"; do
                taskset -c "$cpu" dotnet "$phase/build/bin/Pipeline/release_$tfm/Pipeline.dll" "$mode" \
                    > "$phase/$tfm-$mode-$trial.csv"
            done
            order=("${order[1]}" "${order[0]}")
        done
    done
    modes=("${modes[1]}" "${modes[2]}" "${modes[0]}")
done
for phase in base candidate; do
    (cd "$phase" && sha256sum --check --quiet assemblies.sha256 && sha256sum *.csv identity.txt assemblies.sha256 > samples.sha256)
done
for source in "$base" "$candidate"; do test -z "$(git -C "$source" status --porcelain)"; done

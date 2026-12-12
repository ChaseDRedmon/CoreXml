#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
base=$(cd "${1:?Baseline checkout}" && pwd)
candidate=$(cd "${2:?Candidate checkout}" && pwd)
mkdir "${3:?New output directory}"
out=$(cd "$3" && pwd)
cpu=${4:-4-7}
export DOTNET_PROCESSOR_COUNT=4 DOTNET_gcServer=0 DOTNET_TieredCompilation=1 DOTNET_TieredPGO=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
(cd "$here" && sha256sum --quiet --check probe.sha256)
git -C "$base" diff --exit-code "$(git -C "$base" rev-parse HEAD)" "$(git -C "$candidate" rev-parse HEAD)" -- src/System.Text.Xml
(cd "$base"; dotnet build src/System.Text.Xml/System.Text.Xml.csproj -c Release -m:3 \
    --artifacts-path "$out/core" >"$out/core.log")
for phase in base candidate; do
    source=$base
    if [[ $phase == candidate ]]; then source=$candidate; fi
    test -z "$(git -C "$source" status --porcelain)"
    mkdir "$out/$phase"
    cd "$out/$phase"
    git -C "$source" rev-parse HEAD HEAD^{tree} > identity.txt
    dotnet --version >> identity.txt
    echo "$cpu" >> identity.txt
    cp -R "$here/Probe" .
    dotnet build Probe -c Release -m:3 -p:Source="$source" -p:Core="$out/core/bin/System.Text.Xml" --artifacts-path "$PWD/build" > build.log
    sha256sum build/bin/System.Text.Xml.SourceGeneration/release*/System.Text.Xml.SourceGeneration.dll > assemblies.sha256
    for n in 10 11; do
        path=build/bin/Localized/release_net$n.0
        cmp "$path/System.Text.Xml.dll" "$out/core/bin/System.Text.Xml/release_net$n.0/System.Text.Xml.dll"
        sha256sum "$path"/{Localized,System.Text.Xml}.dll >>assemblies.sha256
    done
    find build/obj/Localized -name '*.g.cs' -path '*XmlSerializerGenerator*' -print0 |
        sort -z | xargs -r -0 sha256sum > generated.sha256
    test -s generated.sha256
done

cd "$out"
for n in 10 11; do
    cmp "base/build/bin/Localized/release_net$n.0/System.Text.Xml.dll" "candidate/build/bin/Localized/release_net$n.0/System.Text.Xml.dll"
    for size in 1 250; do
        phases=(base candidate)
        for trial in 1 2 3 4; do
            for phase in "${phases[@]}"; do
                tag="$phase/$n-$size-$trial"
                echo "$tag" >>order.txt
                taskset -c "$cpu" timeout 300 dotnet "$phase/build/bin/Localized/release_net$n.0/Localized.dll" "$phase" "$size" \
                    >"$tag.csv" 2>"$tag.log" || { tail -15 "$tag.log"; exit 1; }
            done
            phases=("${phases[1]}" "${phases[0]}")
        done
    done
done
for phase in base candidate; do
    (cd "$phase"
     sha256sum --quiet --check assemblies.sha256
     sha256sum --quiet --check generated.sha256
     sha256sum *.csv 1*-*.log identity.txt assemblies.sha256 generated.sha256 >samples.sha256)
done
sha256sum order.txt {base,candidate}/samples.sha256 > roots.sha256
for source in "$base" "$candidate"; do test -z "$(git -C "$source" status --porcelain)"; done

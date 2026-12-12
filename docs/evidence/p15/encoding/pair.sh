#!/usr/bin/env bash
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
kind=${1:?core, read or write}
case "$kind" in core|read|write) ;; *) exit 2 ;; esac
base=$(cd "${2:?Baseline checkout}" && pwd)
candidate=$(cd "${3:?Candidate checkout}" && pwd)
mkdir "${4:?New external output path}"
out=$(cd "$4" && pwd)
cpu=${5:-2}
export DOTNET_PROCESSOR_COUNT=1 DOTNET_gcServer=0 DOTNET_TieredPGO=1 DOTNET_TieredCompilation=1
export DOTNET_TC_QuickJit=1 DOTNET_TC_QuickJitForLoops=0 DOTNET_ReadyToRun=1
(cd "$here" && sha256sum --check --quiet probe.sha256)
cp -R "$here/Probe" "$out/"
cd "$out"
for phase in base candidate; do
    if [[ $phase == base ]]; then source=$base; else source=$candidate; fi
    test -z "$(git -C "$source" status --porcelain)"
    mkdir "$phase"
    git -C "$source" rev-parse HEAD HEAD^{tree} > "$phase/identity.txt"
    dotnet --version >> "$phase/identity.txt"
    echo "$kind $cpu" >> "$phase/identity.txt"
    dotnet build Probe -c Release --artifacts-path "$out/$phase/build" -m:3 -p:Source="$source" > "$phase/build.log" ||
        { tail -20 "$phase/build.log"; exit 1; }
    (
        cd "$phase"
        for tfm in net10.0 net11.0; do
            path=build/bin/EncodingProbe/release_$tfm
            for project in System.Text.Xml System.Net.Http.Xml; do
                cmp "$path/$project.dll" "build/bin/$project/release_$tfm/$project.dll"
            done
            project=System.Text.Xml.Healthcare.Contracts
            mapfile -t outputs < <(find "build/bin/$project" -name "$project.dll")
            test "${#outputs[@]}" -eq 1
            cmp "$path/$project.dll" "${outputs[0]}"
            sha256sum "$path"/*.dll >> assemblies.sha256
        done
    )
    echo 'runtime,operation,mode,size,charset,wire_bytes,sample,ops,managed_B_op,us_op,first_us,bytes_at_first,gen0,gen1,gen2,peak_kib' > "$phase/runs.csv"
done
printf '%s READY\n' "$(date -Is)" | tee status
order=(base candidate)
measure_pair() {
    local op=$1 mode=$2 phase
    for phase in "${order[@]}"; do
        if [[ $phase == base && ( $op == decoder || ( $kind == core && $charset =~ ^(iso-8859-1|windows-1252)$ ) ) ]]; then
            continue
        fi
        printf '%s %s %s %s %s %s %s\n' "$(date -Is)" "$phase" "$tfm" "$op" "$charset" "$mode" "$size" >> commands
        timeout 240 taskset -c "$cpu" dotnet "$phase/build/bin/EncodingProbe/release_$tfm/EncodingProbe.dll" \
            "$op" "$charset" "$mode" "$size" >> "$phase/runs.csv" 2>> "$phase/runs.log" ||
            { tail -1 commands; tail -15 "$phase/runs.log"; exit 1; }
    done
    order=("${order[1]}" "${order[0]}")
}
for tfm in net10.0 net11.0; do
    for charset in utf-8 utf-16le utf-16be iso-8859-1 windows-1252 us-ascii utf-16; do
        if [[ $kind == core && ( $charset == us-ascii || $charset == utf-16 ) ]]; then continue; fi
        for size in 4096 1048576; do
            case "$kind" in
                core)
                    for mode in reflection generated; do
                        measure_pair core-stream "$mode"
                        measure_pair core-pipe "$mode"
                    done ;;
                read)
                    measure_pair decoder raw
                    for mode in reflection generated; do
                        measure_pair read-chunked "$mode"
                        measure_pair read-known "$mode"
                        measure_pair bounded-chunked "$mode"
                    done
                    measure_pair enumerate-chunked scalar
                    measure_pair enumerate-known scalar ;;
                write)
                    for mode in reflection generated; do
                        measure_pair write-sync "$mode"
                        measure_pair write-async "$mode"
                    done ;;
            esac
        done
        if [[ $kind == write ]]; then
            for size in 50 500; do
                for mode in directory-generated directory-reflection; do
                    measure_pair write-sync "$mode"
                    measure_pair write-async "$mode"
                done
            done
        fi
        printf '%s %s %s %s\n' "$(date -Is)" "$kind" "$tfm" "$charset" | tee -a status
    done
done
for phase in base candidate; do
    (cd "$phase" && sha256sum --check --quiet assemblies.sha256 &&
        sha256sum runs.csv runs.log identity.txt assemblies.sha256 > samples.sha256)
done
for source in "$base" "$candidate"; do test -z "$(git -C "$source" status --porcelain)"; done
printf '%s PASS %s\n' "$(date -Is)" "$kind" | tee -a status
